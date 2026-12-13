import { setTimeout as delay } from "node:timers/promises";
import { performance } from "node:perf_hooks";
import type { BridgeManager } from "./bridge.js";

export function resolveBatchHandle(results: any[], index: number): string | undefined {
  if (!Number.isInteger(index) || index < 0 || index >= results.length) return;
  const entry = results[index];
  if (!entry?.ok) return;
  const data = entry.result;
  const rows = Array.isArray(data) ? data : data?.items;
  if (rows && (!Array.isArray(rows) || rows.length !== 1 || (data.total ?? 1) !== 1 || data.next_cursor != null)) return;
  const item = rows ? rows[0] : data;
  const handle = item?.Handle ?? item?.handle;
  return typeof handle === "string" && /^.*#.+:-?\d+$/.test(handle) ? handle : undefined;
}

const failure = (code: string, message: string, detail = {}) =>
  ({ Success: false, Error: message, Data: { code, ...detail } });
const nonempty = (v: unknown) => typeof v === "string" && !!v.trim();
const scalar = (v: unknown) => v === null || typeof v === "boolean" ||
  typeof v === "string" || (typeof v === "number" && Number.isFinite(v));

// One outstanding read at a time. No background job survives the MCP call.
export async function observe(bridge: Pick<BridgeManager, "request" | "selectionRevision">,
  name: string, args: any, signal: AbortSignal) {
  const watch = name === "unity_watch";
  const { interval_ms: interval = 500, timeout_ms: timeout = 5000 } = args;
  const scene = args.scene !== undefined;
  const object = args.name_contains !== undefined;
  const member = args.member !== undefined || args.handle !== undefined || args.equals !== undefined;
  if (![interval, timeout].every(Number.isInteger) || interval < 250 || interval > 5000 ||
      timeout < 250 || timeout > 30000 || [scene, object, member].filter(Boolean).length !== 1 ||
      (watch && !member) || (scene && !nonempty(args.scene)) || (object && !nonempty(args.name_contains)) ||
      (member && (!nonempty(args.member) || typeof args.handle !== "string" ||
        !/^.*#.+:-?\d+$/.test(args.handle) || (watch ? args.equals !== undefined : !scalar(args.equals)))))
    return failure("INVALID_PARAMS", "Specify one valid condition, interval_ms 250..5000 and timeout_ms 250..30000.");

  const method = scene ? "scene_info" : object ? "find_gameobjects" : "get_field";
  const params = scene ? {} : object ? { name_contains: args.name_contains, include_inactive: false, limit: 1 }
    : { handle: args.handle, field: args.member };
  const selection = bridge.selectionRevision;
  const start = performance.now();
  const elapsed = () => Math.ceil(performance.now() - start);
  const changes: { at_ms: number; before: unknown; after: unknown }[] = [];
  let samples = 0, initial: unknown, last: unknown;
  try {
    while (elapsed() < timeout) {
      if (signal.aborted) return failure("CANCELLED", "Observation cancelled.");
      if (selection !== bridge.selectionRevision)
        return failure("TARGET_CHANGED", "Bridge selection changed during observation.");
      const response = await bridge.request(method, params, Math.max(1, timeout - elapsed()), signal);
      if (signal.aborted) return failure("CANCELLED", "Observation cancelled.");
      if (selection !== bridge.selectionRevision)
        return failure("TARGET_CHANGED", "Bridge selection changed during observation.");
      if (!(response?.Success ?? response?.success)) {
        if (elapsed() >= timeout) break;
        return failure(response?.Data?.code ?? "READ_FAILED", response?.Error ?? "Observation failed.");
      }
      const data = response.Data ?? response.data;
      const value = scene ? data?.ActiveScene?.Name : object ? data?.items?.[0]?.Handle ?? null :
        data?.detail !== undefined ? data.detail : data?.value === "null" ? null : undefined;
      if (!scalar(value) || (typeof value === "string" && value.length > 1024))
        return failure("UNSUPPORTED_VALUE", "Expected one scalar value or a string up to 1024 characters.");
      if (samples++ === 0) initial = value;
      else if (watch && value !== last) changes.push({ at_ms: elapsed(), before: last, after: value });
      last = value;
      if (!watch && (scene ? value === args.scene : object ? !!value : value === args.equals))
        return { Success: true, Data: { matched: true, samples, elapsed_ms: elapsed(), value, ...(object ? { handle: value } : {}) } };
      if (changes.length >= 50) break;
      const remaining = timeout - elapsed();
      if (remaining <= 0) break;
      await delay(Math.min(interval, remaining), undefined, { signal });
    }
  } catch (e) {
    if (signal.aborted) return failure("CANCELLED", "Observation cancelled.");
    throw e;
  }
  if (selection !== bridge.selectionRevision)
    return failure("TARGET_CHANGED", "Bridge selection changed during observation.");
  const summary = { samples, elapsed_ms: elapsed(), initial, last };
  if (watch && samples) return { Success: true, Data: { ...summary, changes, truncated: changes.length >= 50 } };
  return failure("WAIT_TIMEOUT", "No matching sample in the observation window.", summary);
}
