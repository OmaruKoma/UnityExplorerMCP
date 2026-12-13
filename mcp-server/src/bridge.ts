/**
 * Bridge target management: HTTP transport, discovery files written by the
 * in-game bridge, optional port scan fallback, and target selection when
 * several games run at once.
 */
import axios, { AxiosInstance } from "axios";
import { promises as fs } from "node:fs";
import os from "node:os";
import path from "node:path";

export interface BridgeInfo {
  pid?: number;
  port: number;
  url: string;
  backend?: string;
  loader?: string;
  unity_version?: string;
  session_id?: string;
  bridge_id?: string;
  bridge_version?: string;
  started_at?: string;
  alive: boolean;
  current: boolean;
}

export class MultiBridgeError extends Error {
  readonly bridges: BridgeInfo[];
  constructor(bridges: BridgeInfo[]) {
    super(
      `Multiple game bridges are running (${bridges
        .map((b) => `pid ${b.pid ?? "?"} port ${b.port}`)
        .join(", ")}). Call unity_select_bridge with pid or port.`
    );
    this.bridges = bridges;
  }
}

const EXPLICIT_URL = process.env.UNITY_BRIDGE_URL?.trim() || "";
const EXPLICIT_PID = process.env.UNITY_BRIDGE_PID?.trim() || "";

const DEFAULT_PORT = 12345;
const PORT_SCAN_SPAN = 21;
const BRIDGE_TIMEOUT = positiveInt(process.env.UNITY_BRIDGE_TIMEOUT, 120_000);
const PING_TIMEOUT = Math.min(BRIDGE_TIMEOUT, 5_000);
const PROBE_TIMEOUT = Math.min(PING_TIMEOUT, 1_500);
const DISCOVERY_TTL_MS = 2_000;

export const DISCOVERY_DIR =
  process.env.UNITY_DISCOVERY_DIR ||
  path.join(
    process.env.LOCALAPPDATA || path.join(os.homedir(), "AppData", "Local"),
    "UnityExplorerMCP",
    "bridges"
  );

function positiveInt(raw: string | undefined, fallback: number): number {
  const value = Number.parseInt(raw ?? "", 10);
  return Number.isFinite(value) && value > 0 ? value : fallback;
}

function urlForPort(port: number): string {
  return `http://127.0.0.1:${port}`;
}

function bridgeFromRecord(record: any): BridgeInfo | null {
  const port = Number(record?.port ?? record?.Port);
  if (!Number.isInteger(port) || port <= 0 || port > 65535) return null;
  return {
    pid: Number(record?.pid ?? record?.Pid) || undefined,
    port,
    url: urlForPort(port),
    backend: record?.backend ?? record?.Backend,
    loader: record?.loader ?? record?.Loader,
    unity_version: record?.unity_version ?? record?.UnityVersion,
    session_id: record?.session_id ?? record?.SessionId,
    bridge_version: record?.bridge_version ?? record?.BridgeVersion,
    started_at: record?.started_at ?? record?.StartedAt,
    alive: false,
    current: false,
  };
}

export class BridgeManager {
  private clients = new Map<string, AxiosInstance>();
  private targets = new Map<string, BridgeInfo>();
  private selectedUrl: string | null = null;
  private selectedId?: string;
  private revision = 0;
  get selectionRevision(): number { return this.revision; }
  private selectedPid?: number;
  private connected = new Map<string, boolean>();
  private discoveryAt = 0;
  private discovering: Promise<BridgeInfo[]> | null = null;

  get selected(): string | null {
    return this.selectedUrl;
  }

  private client(url: string): AxiosInstance {
    let client = this.clients.get(url);
    if (!client) {
      client = axios.create({
        baseURL: url,
        timeout: BRIDGE_TIMEOUT,
        maxRedirects: 0,
        headers: { "Content-Type": "application/json" },
        maxContentLength: Infinity,
        maxBodyLength: Infinity,
      });
      this.clients.set(url, client);
    }
    return client;
  }

  async pingUrl(
    url: string,
    timeout: number = PING_TIMEOUT
  ): Promise<{ alive: boolean; data?: any }> {
    try {
      const response = await this.client(url).post(
        "/",
        { method: "ping", params: {} },
        { timeout, headers: { "X-Unity-Timeout-Ms": String(Math.max(1, timeout - 50)) } }
      );
      const data = response.data;
      const info = data?.Data ?? data?.data;
      const alive = Boolean(data?.Success ?? data?.success);
      this.connected.set(url, alive && (this.selectedUrl !== url || this.matchesSelection(info)));
      return { alive, data: info };
    } catch {
      this.connected.set(url, false);
      return { alive: false };
    }
  }

  private matchesSelection(data: any): boolean {
    return Number(data?.Pid ?? data?.pid) === this.selectedPid &&
      (!this.selectedId || (data?.BridgeId ?? data?.bridge_id) === this.selectedId);
  }

  /** Discover live bridges: discovery files first, port scan as fallback. */
  async discover(force = false): Promise<BridgeInfo[]> {
    const now = Date.now();
    if (!force && now - this.discoveryAt < DISCOVERY_TTL_MS) {
      return [...this.targets.values()];
    }
    if (this.discovering) return this.discovering;

    this.discovering = (async () => {
      const records = new Map<number, BridgeInfo>();

      if (EXPLICIT_URL) {
        let port = 0;
        try { port = Number(new URL(EXPLICIT_URL).port) || 0; } catch {}
        records.set(port || -1, {
          port,
          url: EXPLICIT_URL,
          alive: false,
          current: false,
        });
      }

      if (!EXPLICIT_URL) {
        try {
          for (const file of await fs.readdir(DISCOVERY_DIR)) {
            if (!file.endsWith(".json")) continue;
            try {
              const raw = await fs.readFile(path.join(DISCOVERY_DIR, file), "utf8");
              const info = bridgeFromRecord(JSON.parse(raw));
              if (info) records.set(info.port, info);
            } catch { /* incomplete record */ }
          }
        } catch { /* no records yet */ }
      }

      // A crashed game's discovery file can point to a different live process.
      const check = async (info: BridgeInfo): Promise<BridgeInfo> => {
        const { alive, data } = await this.pingUrl(info.url, PROBE_TIMEOUT);
        if (!alive) return { ...info, alive: false };
        const pid = Number(data?.Pid ?? data?.pid) || undefined;
        return {
          url: info.url, port: info.port, pid, current: false,
          alive: !!pid && (!EXPLICIT_PID || String(pid) === EXPLICIT_PID),
          backend: data?.Backend ?? data?.backend,
          loader: data?.Loader ?? data?.loader,
          unity_version: data?.UnityVersion ?? data?.unity_version,
          session_id: data?.SessionId ?? data?.session_id,
          bridge_id: data?.BridgeId ?? data?.bridge_id,
          bridge_version: data?.BridgeVersion ?? data?.bridge_version,
          started_at: pid === info.pid ? info.started_at : undefined,
        };
      };
      const checked = await Promise.all([...records.values()].map(check));
      if (!EXPLICIT_URL && !checked.some((info) => info.alive)) {
        const probes = [];
        for (let offset = 0; offset < PORT_SCAN_SPAN; offset++) {
          const port = DEFAULT_PORT + offset;
          if (!records.has(port)) {
            probes.push(check({ port, url: urlForPort(port), alive: false, current: false }));
          }
        }
        checked.push(...(await Promise.all(probes)).filter((b) => b.alive));
      }

      this.targets = new Map(
        checked.map((info) => [info.url, info])
      );
      this.discoveryAt = Date.now();
      return checked;
    })();

    try {
      return await this.discovering;
    } finally {
      this.discovering = null;
    }
  }

  async list(): Promise<BridgeInfo[]> {
    const bridges = await this.discover(true);
    return bridges.map((b) => ({
      ...b,
      current: b.alive && b.url === this.selectedUrl && this.matchesSelection(b),
    }));
  }

  async select(pid?: number, port?: number): Promise<BridgeInfo> {
    if (pid === undefined && port === undefined)
      throw new Error("Specify a pid or port.");
    const bridges = await this.discover(true);
    const matches = bridges.filter(
      (b) =>
        b.alive &&
        (pid === undefined || b.pid === pid) &&
        (port === undefined || b.port === port)
    );
    if (matches.length > 1) throw new MultiBridgeError(matches);
    const match = matches[0];
    if (!match) {
      throw new Error(
        `No live bridge matched ${pid !== undefined ? `pid ${pid}` : ""}${
          pid !== undefined && port !== undefined ? " / " : ""
        }${port !== undefined ? `port ${port}` : ""}.`
      );
    }
    this.pin(match);
    return { ...match, current: true };
  }

  private pin(target: BridgeInfo): string {
    this.revision++;
    this.selectedUrl = target.url;
    this.selectedId = target.bridge_id;
    this.selectedPid = target.pid;
    this.connected.set(target.url, true);
    return target.url;
  }

  async ensureTarget(): Promise<string> {
    if (this.selectedUrl) return this.selectedUrl;
    const alive = (await this.discover()).filter((b) => b.alive);
    if (this.selectedUrl) return this.selectedUrl;
    if (alive.length === 1) return this.pin(alive[0]);
    if (alive.length > 1) throw new MultiBridgeError(alive);
    // Never pin an unverified default port. Retry discovery on the next call.
    this.discoveryAt = 0;
    throw new Error((EXPLICIT_PID
      ? "No live Unity bridge for PID " + EXPLICIT_PID
      : "No live Unity bridge. Start the game and retry.") +
      " If the game pauses when unfocused, bring it to the foreground and check unity_diagnostics.");
  }

  isConnected(): boolean {
    return this.selectedUrl
      ? this.connected.get(this.selectedUrl) === true
      : false;
  }

  async ping(): Promise<boolean> {
    if (!this.selectedUrl) {
      // Discovery already confirmed the PID and bridge ID with a live ping.
      await this.ensureTarget();
      return this.isConnected();
    }
    const url = this.selectedUrl;
    const result = await this.pingUrl(url);
    const same = result.alive && this.matchesSelection(result.data);
    this.connected.set(url, same);
    if (result.alive && !same) throw new Error("Bridge changed. Call unity_select_bridge again.");
    return same;
  }

  /** Never throws: transport failures are folded into the bridge envelope. */
  async request(method: string, params: any = {}, timeoutMs = BRIDGE_TIMEOUT, signal?: AbortSignal): Promise<any> {
    let url: string;
    try {
      url = this.selectedUrl ?? await this.ensureTarget();
    } catch (error: any) {
      return {
        Success: false,
        Data: {
          code: error instanceof MultiBridgeError ? "MULTIPLE_BRIDGES" : "NO_BRIDGE",
          bridges: (error as MultiBridgeError).bridges?.map((b) => ({
            pid: b.pid,
            port: b.port,
            backend: b.backend,
            session_id: b.session_id,
          })),
        },
        Error: error?.message ?? String(error),
      };
    }

    try {
      const timeout = Math.min(BRIDGE_TIMEOUT, timeoutMs);
      const response = await this.client(url).post("/", {
        method, params, ExpectedBridgeId: this.selectedId, ExpectedPid: this.selectedPid,
      }, { timeout, signal, headers: { "X-Unity-Timeout-Ms": String(Math.max(1, timeout - 50)) } });
      const data = response.data;
      if (!data || typeof data !== "object") {
        return {
          Success: false,
          Data: { code: "OUTCOME_UNKNOWN" },
          Error: `bridge ${method} returned non-object response (${typeof data})`,
        };
      }
      this.connected.set(url, data?.Data?.code !== "TARGET_CHANGED");
      return data;
    } catch (error: any) {
      this.connected.set(url, false);
      if (error?.response?.data) return error.response.data;
      const detail =
        error?.code === "ECONNABORTED"
          ? `timed out after ${Math.min(BRIDGE_TIMEOUT, timeoutMs)}ms`
          : error?.message ?? String(error);
      return {
        Success: false,
        Data: { code: "OUTCOME_UNKNOWN" },
        Error: `bridge ${method} failed: ${detail} (url ${url})`,
      };
    }
  }
}
