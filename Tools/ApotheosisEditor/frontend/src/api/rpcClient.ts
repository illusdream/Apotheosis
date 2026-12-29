import { inferAssetKind, type AssetKind, type AssetTemplate, type AssetTreeNode, type ContentRefCatalog, type SkeletonData, type TimelineSchemaSnapshot, type WorkspaceInfo } from '../types/assets';
import {
  normalizeConnectionState, type LiveLinkPreviewState, type LiveLinkReadPropsResult,
  type LiveLinkStateSnapshot, type LiveLinkWriteResult, type PreviewAnimParams,
  type PreviewTimelineParams, type SetPreviewTimeParams,
} from '../types/livelink';

interface PendingCall { resolve: (v: unknown) => void; reject: (err: Error) => void; timer: number; }
type EventHandler = (data: unknown) => void;
type ConnHandler = (connected: boolean) => void;

function resolveRpcUrl(): string {
  const param = new URLSearchParams(window.location.search).get('rpc');
  if (param && param.trim()) return param.trim();
  return `${window.location.protocol === 'https:' ? 'wss:' : 'ws:'}//${window.location.host}/rpc`;
}

class JsonRpcClient {
  private ws: WebSocket | null = null;
  private nextId = 1;
  private pending = new Map<number, PendingCall>();
  private eventHandlers = new Map<string, Set<EventHandler>>();
  private connHandlers = new Set<ConnHandler>();
  private reconnectDelay = 500;
  private reconnectTimer: number | null = null;
  private started = false;

  start(): void {
    if (this.started) return;
    this.started = true;
    this.connect();
  }

  private connect(): void {
    if (this.ws && (this.ws.readyState === WebSocket.OPEN || this.ws.readyState === WebSocket.CONNECTING)) return;
    try {
      const ws = new WebSocket(resolveRpcUrl());
      this.ws = ws;
      ws.onopen = () => { this.reconnectDelay = 500; this.connHandlers.forEach((fn) => fn(true)); };
      ws.onmessage = (ev) => {
        if (typeof ev.data !== 'string') return;
        let msg: Record<string, unknown>;
        try { msg = JSON.parse(ev.data) as Record<string, unknown>; } catch { return; }
        if (typeof msg.event === 'string') { this.eventHandlers.get(msg.event)?.forEach((fn) => fn(msg.data)); return; }
        if (typeof msg.id === 'number') {
          const entry = this.pending.get(msg.id);
          if (!entry) return;
          window.clearTimeout(entry.timer);
          this.pending.delete(msg.id);
          if (msg.ok) entry.resolve(msg.result);
          else entry.reject(new Error(typeof msg.error === 'string' ? msg.error : 'RPC request failed'));
        }
      };
      ws.onclose = () => {
        if (this.ws === ws) this.ws = null;
        this.pending.forEach((p) => { window.clearTimeout(p.timer); p.reject(new Error('RPC connection closed')); });
        this.pending.clear();
        this.connHandlers.forEach((fn) => fn(false));
        this.scheduleReconnect();
      };
      ws.onerror = () => ws.close();
    } catch { this.scheduleReconnect(); }
  }

  private scheduleReconnect(): void {
    if (this.reconnectTimer !== null) return;
    this.reconnectTimer = window.setTimeout(() => {
      this.reconnectTimer = null;
      this.reconnectDelay = Math.min(this.reconnectDelay * 1.6, 4000);
      this.connect();
    }, this.reconnectDelay);
  }

  onConnectionChange(handler: ConnHandler): () => void {
    this.connHandlers.add(handler);
    return () => this.connHandlers.delete(handler);
  }

  onEvent(eventName: string, handler: EventHandler): () => void {
    let set = this.eventHandlers.get(eventName);
    if (!set) { set = new Set(); this.eventHandlers.set(eventName, set); }
    set.add(handler);
    return () => set.delete(handler);
  }

  call<T = unknown>(method: string, params?: Record<string, unknown>, timeoutMs = 10_000): Promise<T> {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN) return Promise.reject(new Error(`RPC not connected (${method})`));
    const id = this.nextId++;
    return new Promise<T>((resolve, reject) => {
      const timer = window.setTimeout(() => { this.pending.delete(id); reject(new Error(`RPC timeout (${method})`)); }, timeoutMs);
      this.pending.set(id, { resolve: resolve as (v: unknown) => void, reject, timer });
      this.ws!.send(JSON.stringify(params ? { id, method, params } : { id, method }));
    });
  }
}

export const rpcClient = new JsonRpcClient();

function normalizeTreeNode(raw: unknown): AssetTreeNode {
  const o = (raw ?? {}) as Record<string, unknown>;
  const path = String(o.path ?? o.relativePath ?? o.name ?? '');
  const name = String(o.name ?? path.split(/[\\/]/).pop() ?? '');
  const isDir = Boolean(o.isDir ?? o.isDirectory ?? (o.kind === 'dir' || o.type === 'dir' || o.type === 'directory' || Array.isArray(o.children)));
  const children = Array.isArray(o.children) ? o.children.map(normalizeTreeNode) : undefined;
  return { name, path, isDir, kind: isDir ? null : (o.kind as AssetKind | null | undefined) ?? inferAssetKind(path), children };
}

function normalizeSnapshot(raw: unknown): LiveLinkStateSnapshot {
  const o = (raw ?? {}) as Record<string, unknown>;
  return {
    state: normalizeConnectionState(o.state),
    hello: (o.hello as LiveLinkStateSnapshot['hello']) ?? null,
    schemas: Array.isArray(o.schemas) ? o.schemas : [],
    targets: Array.isArray(o.targets) ? o.targets : [],
    lastError: typeof o.lastError === 'string' && o.lastError.length > 0 ? o.lastError : null,
    preview: 'preview' in o ? ((o.preview as LiveLinkPreviewState | null) ?? null) : undefined,
  };
}

export interface BuiltinSkeletonEntry {
  id: string;
  name: string;
  label: string;
  readOnly: boolean;
  data: SkeletonData;
}

export const assetsApi = {
  getWorkspaceInfo: async (): Promise<WorkspaceInfo> => {
    const raw = await rpcClient.call<Record<string, unknown>>('assets.getWorkspaceInfo');
    const rootPath = String(raw?.projectRoot ?? raw?.rootPath ?? '');
    const assetsRoot = typeof raw?.assetsRoot === 'string' ? raw.assetsRoot : undefined;
    return { rootPath, assetsRoot, name: typeof raw?.name === 'string' ? raw.name : undefined };
  },
  listTree: async (): Promise<AssetTreeNode[]> => {
    const res = await rpcClient.call<unknown>('assets.listTree');
    if (Array.isArray(res)) return res.map(normalizeTreeNode);
    const obj = res as Record<string, unknown> | null;
    const list = obj?.children ?? obj?.tree ?? obj?.nodes ?? obj?.items ?? [];
    return Array.isArray(list) ? list.map(normalizeTreeNode) : [];
  },
  listBuiltinSkeletons: async (): Promise<BuiltinSkeletonEntry[]> => {
    const res = await rpcClient.call<unknown>('assets.listBuiltinSkeletons');
    if (!Array.isArray(res)) throw new Error('Invalid assets.listBuiltinSkeletons response: expected array');
    return res.filter((item): item is BuiltinSkeletonEntry => {
      if (!item || typeof item !== 'object') return false;
      const o = item as Record<string, unknown>;
      const data = o.data && typeof o.data === 'object' ? (o.data as Record<string, unknown>) : null;
      return typeof o.id === 'string' && typeof o.name === 'string' && typeof o.label === 'string'
        && typeof o.readOnly === 'boolean'
        && Boolean(data && typeof data.Name === 'string' && Array.isArray(data.Bones));
    });
  },
  getContentRefs: (): Promise<ContentRefCatalog> => rpcClient.call<ContentRefCatalog>('assets.getContentRefs'),
  readFile: async <T = unknown>(path: string): Promise<T> => {
    const res = await rpcClient.call<unknown>('assets.readFile', { path });
    if (typeof res === 'string') return JSON.parse(res) as T;
    const obj = res as Record<string, unknown> | null;
    if (obj && 'json' in obj && obj.json !== undefined && obj.json !== null) return obj.json as T;
    if (typeof obj?.rawText === 'string') return JSON.parse(obj.rawText) as T;
    if (typeof obj?.content === 'string') return JSON.parse(obj.content) as T;
    return res as T;
  },
  writeFile: (path: string, content: string) =>
    rpcClient.call<{ path?: string; kind?: string; bytesWritten?: number; warnings?: string[] } | void>('assets.writeFile', { path, json: content }),
  createAsset: (path: string, kind: AssetKind, template: AssetTemplate = 'empty') =>
    rpcClient.call<{ path?: string; rawText?: string; content?: string }>('assets.createAsset', { path, kind, template }),
  deleteFile: (path: string) => rpcClient.call<void>('assets.deleteFile', { path }),
  renameFile: (oldPath: string, newPath: string) => rpcClient.call<{ oldPath?: string; newPath?: string; path?: string }>('assets.renameFile', { oldPath, newPath }),
};

export const liveLinkApi = {
  connect: async (pipeName?: string) => normalizeSnapshot(await rpcClient.call('livelink.connect', pipeName ? { pipeName } : undefined)),
  disconnect: async () => normalizeSnapshot(await rpcClient.call('livelink.disconnect')),
  getState: async () => normalizeSnapshot(await rpcClient.call('livelink.getState')),
  refresh: async () => normalizeSnapshot(await rpcClient.call('livelink.refresh')),
  readProps: (target: string, properties?: string[]) =>
    rpcClient.call<LiveLinkReadPropsResult>('livelink.readProps', properties ? { target, properties } : { target }),
  writeProps: (target: string, values: Record<string, unknown>) =>
    rpcClient.call<LiveLinkWriteResult>('livelink.writeProps', { target, values }),
  restoreProps: (target?: string | null) => rpcClient.call<{ restored: number }>('livelink.restoreProps', target ? { target } : {}),
  previewAnim: (params: PreviewAnimParams) => rpcClient.call<LiveLinkPreviewState>('livelink.previewAnim', params as unknown as Record<string, unknown>),
  previewTimeline: (params: PreviewTimelineParams) => rpcClient.call<LiveLinkPreviewState>('livelink.previewTimeline', params as unknown as Record<string, unknown>),
  setPreviewTime: (params: SetPreviewTimeParams) => rpcClient.call<LiveLinkPreviewState>('livelink.setPreviewTime', params as unknown as Record<string, unknown>),
  stopPreview: () => rpcClient.call<{ mode: string }>('livelink.stopPreview'),
  normalizeSnapshot,
};

export function fetchTimelineSchema(): Promise<TimelineSchemaSnapshot> {
  return rpcClient.call<TimelineSchemaSnapshot>('timeline.getSchema');
}
