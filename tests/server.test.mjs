import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { createInterface } from 'node:readline';
import { readFile } from 'node:fs/promises';
import { TOOL_DEFS, TOOL_NAMES, BATCH_ALLOWED } from '../mcp-server/dist/tools.js';
import { observe, resolveBatchHandle } from '../mcp-server/dist/observation.js';

process.env.UNITY_BRIDGE_URL = '';
process.env.UNITY_BRIDGE_PID = '101';
process.env.UNITY_DISCOVERY_DIR = 'tests/no-records';
const { BridgeManager } = await import('../mcp-server/dist/bridge.js');
const handle = 'Menu#0-x:-22';

test('catalog, routes and bridge handlers agree', async () => {
  const server = await readFile('mcp-server/src/server.ts', 'utf8');
  const bridge = await readFile('src/MCPBridge/MCPBridge.cs', 'utf8');
  const dispatch = [...bridge.split('switch (method)')[1].split('default:')[0].matchAll(/case "([a-z_]+)":/g)].map(m => m[1]);
  const advertised = [...bridge.split('string[] EnabledTools')[1].split('};')[0].matchAll(/"([a-z_]+)"/g)].map(m => m[1]);
  const routes = [...server.split('const BRIDGE_ROUTES')[1].split('\n};')[0].matchAll(/^  (unity_\w+):/gm)].map(m => m[1]);
  const local = ['unity_batch', 'unity_tail_log', 'unity_watch', 'unity_wait_for', 'unity_list_bridges', 'unity_select_bridge'];
  assert.deepEqual(advertised.sort(), dispatch.sort());
  assert.deepEqual(routes.sort(), dispatch.map(m => 'unity_' + m).sort());
  assert.deepEqual([...TOOL_NAMES].sort(), [...local, ...routes].sort());
  assert.equal(TOOL_NAMES.size, TOOL_DEFS.length);
  for (const path of ['docs/index.html', 'docs/zh-CN/index.html']) {
    const page = await readFile(path, 'utf8');
    const table = page.split('<section id="tools">')[1].split('<tbody>')[1].split('</tbody>')[0];
    const names = [...table.matchAll(/<code>(unity_\w+)<\/code>/g)].map(m => m[1]);
    assert.deepEqual(names.sort(), [...TOOL_NAMES].sort(), path);
  }
  for (const name of ['unity_invoke_method', 'unity_invoke_static', 'unity_frame_camera',
    'unity_restore_camera', 'unity_wait_for', 'unity_watch', 'unity_start_watch', 'unity_stop_watch', 'unity_execute_csharp'])
    assert.equal(BATCH_ALLOWED.has(name), false, name);
});

test('watch control is stateful and only result reads can be batched', () => {
  const def = name => TOOL_DEFS.find(t => t.name === 'unity_' + name);
  for (const action of ['start_watch', 'stop_watch']) {
    assert.equal(def(action).annotations.readOnlyHint, false);
    assert.equal(def(action).annotations.destructiveHint, false);
    assert.equal(def(action).annotations.idempotentHint, action === 'stop_watch');
  }
  assert.ok(BATCH_ALLOWED.has('unity_get_watch'));
  assert.deepEqual(def('start_watch').inputSchema.required, ['handle', 'member']);
  assert.deepEqual(def('get_watch').inputSchema.required, ['watch_id']);
  assert.deepEqual(def('get_watch').inputSchema, def('stop_watch').inputSchema);
});

test('no default port pin, PID enforced on fallback and empty selection rejected', async () => {
  const b = new BridgeManager();
  let pid = 202;
  b.pingUrl = async url => ({ alive: url.endsWith(':12347'), data: { Pid: pid, BridgeId: 'one' } });
  await assert.rejects(b.ensureTarget(), /101/);
  assert.equal(b.selected, null);
  await assert.rejects(b.select(), /Specify/);
  pid = 101;
  assert.equal(await b.ensureTarget(), 'http://127.0.0.1:12347');
  b.pingUrl = async () => ({ alive: true, data: { Pid: pid, BridgeId: 'two' } });
  await assert.rejects(b.ping(), /changed/);
});

test('ambiguous discovery never silently chooses a player', async () => {
  const b = new BridgeManager();
  b.discover = async () => [12345, 12346].map(port => ({
    port, pid: 101, alive: true, url: 'http://127.0.0.1:' + port
  }));
  await assert.rejects(b.ensureTarget(), /Multiple game bridges/);
  await assert.rejects(b.select(101), /Multiple game bridges/);
  assert.equal(b.selected, null);
  assert.equal((await b.select(101, 12346)).port, 12346);
});

test('batch handle reference requires one unambiguous previous success', () => {
  const result = { ok: true, result: { items: [{ Handle: handle }], total: 1 } };
  assert.equal(resolveBatchHandle([result], 0), handle);
  assert.equal(resolveBatchHandle([result], 1), undefined);
  result.result.total = 2;
  assert.equal(resolveBatchHandle([result], 0), undefined);
  assert.equal(resolveBatchHandle([{ ok: false, result: { handle } }], 0), undefined);
});

const fake = request => ({ request, selectionRevision: 1 });
const signal = new AbortController().signal;
test('watch tracks changes and stops on cancellation or selection change', async () => {
  let n = 0;
  const b = fake(async () => ({ Success: true, Data: { detail: ++n } }));
  const opts = { handle, member: 'count', interval_ms: 250, timeout_ms: 650 };
  const result = await observe(b, 'unity_watch', opts, signal);
  assert.equal(result.Data.initial, 1);
  assert.equal(result.Data.changes[0].after, 2);
  const controller = new AbortController();
  const pending = observe(b, 'unity_watch', opts, controller.signal);
  setTimeout(() => controller.abort(), 30);
  assert.equal((await pending).Data.code, 'CANCELLED');
  assert.equal((await observe(b, 'unity_watch', opts, controller.signal)).Data.code, 'CANCELLED');
  b.request = async () => { b.selectionRevision++; };
  assert.equal((await observe(b, 'unity_watch', opts, signal)).Data.code, 'TARGET_CHANGED');
});

test('wait conditions are exclusive, typed and bounded', async () => {
  const b = fake(async () => ({ Success: true, Data: { detail: false } }));
  const wait = args => observe(b, 'unity_wait_for', { ...args, timeout_ms: 250 }, signal);
  assert.equal((await wait({ handle, member: 'ready', equals: false })).Data.matched, true);
  assert.equal((await wait({ handle, member: 'ready', equals: 'false' })).Data.code, 'WAIT_TIMEOUT');
  assert.equal((await wait({ scene: 'Menu', name_contains: 'x' })).Data.code, 'INVALID_PARAMS');
  assert.equal((await wait({ handle: '22', member: 'x', equals: 0 })).Data.code, 'INVALID_PARAMS');
  b.request = async () => ({ Success: true, Data: { ActiveScene: { Name: 'Menu' } } });
  assert.equal((await wait({ scene: 'Menu' })).Data.matched, true);
  b.request = async () => ({ Success: true, Data: { items: [{ Handle: handle }] } });
  assert.equal((await wait({ name_contains: 'Menu' })).Data.handle, handle);
});

test('stdio with local stub pins identity, chains queries and rejects invokes', { timeout: 15000 }, async t => {
  const calls = [];
  const http = createServer(async (req, res) => {
    let raw = '';
    for await (const chunk of req) raw += chunk;
    const request = JSON.parse(raw);
    calls.push(request);
    const data = request.method === 'ping' ? { Pid: 101, BridgeId: 'pinned' }
      : request.method === 'query' ? { items: [{ Handle: handle }], total: 1 } : { value: 'ok' };
    res.setHeader('Content-Type', 'application/json');
    res.end(JSON.stringify({ Success: true, Data: data }));
  });
  http.listen(0, '127.0.0.1');
  await once(http, 'listening');
  t.after(() => http.close());
  const proc = spawn(process.execPath, ['mcp-server/dist/server.js'], {
    env: { ...process.env, NO_PROXY: '127.0.0.1', UNITY_BRIDGE_URL: 'http://127.0.0.1:' + http.address().port }
  });
  t.after(() => proc.kill());
  const lines = createInterface({ input: proc.stdout });
  const reply = once(lines, 'line');
  proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/call',
    params: { name: 'unity_batch', arguments: { calls: [
      { tool: 'unity_query', arguments: { name_contains: 'Menu' } },
      { tool: 'unity_get_components', handle_from: 0 },
      { tool: 'unity_invoke_method', arguments: { method: 'GetSomething' } }
    ] } } }) + '\n');
  const response = JSON.parse((await reply)[0]);
  assert.match(response.result.content[0].text, /BATCH_TOOL_NOT_ALLOWED/);
  assert.equal(calls.filter(c => c.method === 'ping').length, 1);
  assert.deepEqual(calls.filter(c => c.method !== 'ping').map(c => c.method), ['query', 'get_components']);
  assert.equal(calls.at(-1).params.handle, handle);
  assert.equal(calls.at(-1).ExpectedBridgeId, 'pinned');
  assert.equal(calls.at(-1).ExpectedPid, 101);

  const framed = once(lines, 'line');
  proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/call',
    params: { name: 'unity_frame_camera', arguments: { target_handle: handle, lock_camera: false } }
  }) + '\n');
  await framed;
  assert.equal(calls.at(-1).method, 'frame_camera');
  assert.equal(calls.at(-1).params.lock_camera, false);
  assert.equal(TOOL_DEFS.find(t => t.name === 'unity_frame_camera').inputSchema.properties.lock_camera.default, true);

  let id = 2;
  for (const [method, args] of [
    ['start_watch', { handle, member: 'text', interval_ms: 100, timeout_ms: 10000 }],
    ['get_watch', { watch_id: 'test', cursor: 1, limit: 4 }],
    ['stop_watch', { watch_id: 'test', cursor: 0, limit: 1 }]
  ]) {
    const result = once(lines, 'line');
    proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: ++id, method: 'tools/call',
      params: { name: 'unity_' + method, arguments: args }
    }) + '\n');
    assert.equal(JSON.parse((await result)[0]).id, id);
    assert.equal(calls.at(-1).method, method);
    assert.deepEqual(calls.at(-1).params, args);
    assert.equal(calls.at(-1).ExpectedBridgeId, 'pinned');
    assert.equal(calls.at(-1).ExpectedPid, 101);
  }
});
