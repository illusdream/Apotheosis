import { create } from 'zustand';
import { assetsApi, fetchTimelineSchema, liveLinkApi, rpcClient } from '../api/rpcClient';
import {
  inferAssetKind, type AssetDocument, type AssetKind, type AssetTemplate, type AssetTreeNode,
  type TimelineSchemaSnapshot, type WorkspaceInfo,
} from '../types/assets';
import type {
  LiveLinkConnectionState, LiveLinkHelloInfo, LiveLinkPreviewState, LiveLinkPropertySchema,
  LiveLinkStateSnapshot, LiveLinkTargetInfo, LiveLinkTypeSchema, LiveLinkWriteResult,
  PreviewAnimParams, PreviewTimelineParams, SetPreviewTimeParams,
} from '../types/livelink';

export const CACHED_SCHEMAS_STORAGE_KEY = 'apotheosis.v2.cachedSchemas';

export type EffectiveSchemaSource = 'online' | 'cache' | 'none';

export interface EffectiveSchemasResult {
  schemas: LiveLinkTypeSchema[];
  source: EffectiveSchemaSource;
  cachedAt: number | null;
}

export type CameraPreset = '1920x1080' | '1280x720';
export type EditorPanelId = 'assets' | 'outline' | 'viewport' | 'timeline' | 'detail' | 'livelink';

export const EDITOR_PANELS: readonly { id: EditorPanelId; title: string }[] = [
  { id: 'assets', title: '资产' },
  { id: 'outline', title: '大纲' },
  { id: 'viewport', title: '视口' },
  { id: 'timeline', title: '时间轴 / 轨道' },
  { id: 'detail', title: 'Detail 属性' },
  { id: 'livelink', title: 'Live Link' },
];

export interface OpenDocumentTab {
  path: string;
  kind: AssetKind;
  document: AssetDocument;
  dirty: boolean;
  docRevision: number;
  undoStack: AssetDocument[];
  redoStack: AssetDocument[];
}

export interface ViewportState {
  zoom: number; panX: number; panY: number; mirrorX: boolean;
  showGrid: boolean; showScaleBar: boolean; showPlayerDummy: boolean; showCameraFrame: boolean; cameraPreset: CameraPreset;
}

export interface TimelineSchemaStoreState {
  snapshot: TimelineSchemaSnapshot | null;
  loading: boolean;
  error: string | null;
}

export interface LiveLinkStoreState {
  connectionState: LiveLinkConnectionState; pipeName: string; hello: LiveLinkHelloInfo | null;
  schemas: LiveLinkTypeSchema[]; targets: LiveLinkTargetInfo[]; lastError: string | null;
  syncAnimEnabled: boolean; syncAnimTarget: string; syncTimelineEnabled: boolean;
  timelineSlotMappings: Record<string, string>; activePreview: LiveLinkPreviewState | null;
}

interface ActiveDocMirror {
  openTabs: OpenDocumentTab[];
  activeAssetPath: string | null;
  activeKind: AssetKind | null;
  document: AssetDocument | null;
  dirty: boolean;
  docRevision: number;
  undoStack: AssetDocument[];
  redoStack: AssetDocument[];
  canUndo: boolean;
  canRedo: boolean;
}

interface EditorState extends ActiveDocMirror {
  rpcConnected: boolean; workspace: WorkspaceInfo | null; assetTree: AssetTreeNode[]; treeLoading: boolean;
  statusMessage: string | null;
  viewport: ViewportState; liveLink: LiveLinkStoreState;
  timelineSchema: TimelineSchemaStoreState;
  cachedSchemas: LiveLinkTypeSchema[]; cachedSchemasAt: number | null;
  openPanelIds: string[];
  _focusPanel?: (panelId: string) => void;
  _togglePanel?: (panelId: string) => void;
  _closePanel?: (panelId: string) => void;
  _resetLayout?: () => void;

  setOpenPanelIds: (ids: string[]) => void;
  setLayoutHandlers: (handlers: {
    focusPanel: (id: string) => void;
    togglePanel: (id: string) => void;
    closePanel: (id: string) => void;
    resetLayout: () => void;
  }) => void;
  focusPanel: (panelId: string) => void; togglePanel: (panelId: string) => void; closePanel: (panelId: string) => void; resetLayout: () => void; setStatus: (msg: string | null) => void;
  initRpc: () => void; refreshTree: () => Promise<void>;
  loadTimelineSchema: () => Promise<void>;
  refreshTimelineSchema: () => Promise<void>;
  openAsset: (path: string, opts?: { skipDirtyConfirm?: boolean }) => Promise<void>;
  switchTab: (path: string) => void;
  closeTab: (path: string, opts?: { force?: boolean }) => boolean;
  closeOtherTabs: (path: string) => void;
  saveAsset: () => Promise<boolean>; createAsset: (path: string, kind: AssetKind, template?: AssetTemplate) => Promise<void>;
  deleteAsset: (path: string) => Promise<void>; renameAsset: (oldPath: string, newPath: string) => Promise<void>;
  updateDocument: <T extends AssetDocument = AssetDocument>(updater: (prev: T) => T, opts?: { recordUndo?: boolean }) => void;
  mutateDocument: <T extends AssetDocument = AssetDocument>(updater: (prev: T) => T, opts?: { recordUndo?: boolean }) => void;
  undo: () => void; redo: () => void;
  setViewport: (patch: Partial<ViewportState>) => void; resetViewport: () => void;
  applyLiveLinkSnapshot: (snap: LiveLinkStateSnapshot) => void;
  getEffectiveSchemas: () => EffectiveSchemasResult;
  connectLiveLink: (pipeName?: string) => Promise<void>; disconnectLiveLink: () => Promise<void>; refreshLiveLink: () => Promise<void>;
  setLiveLinkOptions: (patch: Partial<Pick<LiveLinkStoreState, 'pipeName' | 'syncAnimEnabled' | 'syncAnimTarget' | 'syncTimelineEnabled'>>) => void;
  setTimelineSlotMapping: (slotId: string, targetId: string) => void;
  queueWriteProps: (target: string, values: Record<string, unknown>, onResult?: (res: LiveLinkWriteResult) => void) => void;
  pushAnimPreview: (params: PreviewAnimParams) => Promise<LiveLinkPreviewState | null>;
  pushTimelinePreview: (params: PreviewTimelineParams) => Promise<LiveLinkPreviewState | null>;
  pushPreviewTime: (params: SetPreviewTimeParams) => Promise<LiveLinkPreviewState | null>;
  stopLivePreview: () => Promise<void>;
}

const MAX_UNDO = 100;
const DEFAULT_VIEWPORT: ViewportState = {
  zoom: 4, panX: 0, panY: 0, mirrorX: false, showGrid: true, showScaleBar: true,
  showPlayerDummy: true, showCameraFrame: false, cameraPreset: '1920x1080',
};
const DEFAULT_LIVELINK: LiveLinkStoreState = {
  connectionState: 'disconnected', pipeName: 'Apotheosis.LiveLink', hello: null, schemas: [], targets: [],
  lastError: null, syncAnimEnabled: false, syncAnimTarget: 'player:anim', syncTimelineEnabled: false,
  timelineSlotMappings: {}, activePreview: null,
};

const DEFAULT_TIMELINE_SCHEMA: TimelineSchemaStoreState = {
  snapshot: null,
  loading: false,
  error: null,
};

const pendingPropWrites = new Map<string, { values: Record<string, unknown>; callbacks: Array<(res: LiveLinkWriteResult) => void> }>();
let writeFlushTimer: number | null = null;
let rpcInitialized = false;

type BeforeSaveFlusher = () => boolean;
const beforeSaveFlushers = new Set<BeforeSaveFlusher>();

/** Register a synchronous draft-flushing callback invoked right before `saveAsset` serializes the document. */
export function registerBeforeSaveFlusher(flusher: BeforeSaveFlusher): () => void {
  beforeSaveFlushers.add(flusher);
  return () => { beforeSaveFlushers.delete(flusher); };
}

function flushBeforeSave(): boolean {
  let ok = true;
  for (const fn of beforeSaveFlushers) {
    if (!fn()) ok = false;
  }
  return ok;
}

interface PersistedSchemaCache {
  schemas: LiveLinkTypeSchema[];
  cachedAt: number | null;
}

function isValidPropertySchema(raw: unknown): raw is LiveLinkPropertySchema {
  if (!raw || typeof raw !== 'object') return false;
  const o = raw as Record<string, unknown>;
  return typeof o.id === 'string' && typeof o.valueType === 'string';
}

function isValidTypeSchema(raw: unknown): raw is LiveLinkTypeSchema {
  if (!raw || typeof raw !== 'object') return false;
  const o = raw as Record<string, unknown>;
  return typeof o.type === 'string' && typeof o.name === 'string' && Array.isArray(o.properties)
    && o.properties.every(isValidPropertySchema);
}

function loadCachedSchemasFromStorage(): PersistedSchemaCache {
  try {
    if (typeof window === 'undefined' || !window.localStorage) return { schemas: [], cachedAt: null };
    const raw = window.localStorage.getItem(CACHED_SCHEMAS_STORAGE_KEY);
    if (!raw) return { schemas: [], cachedAt: null };
    const parsed = JSON.parse(raw) as unknown;
    if (Array.isArray(parsed)) {
      const schemas = parsed.filter(isValidTypeSchema);
      return { schemas, cachedAt: schemas.length > 0 ? Date.now() : null };
    }
    if (parsed && typeof parsed === 'object') {
      const obj = parsed as Record<string, unknown>;
      const schemas = Array.isArray(obj.schemas) ? obj.schemas.filter(isValidTypeSchema) : [];
      const cachedAt = typeof obj.cachedAt === 'number' && Number.isFinite(obj.cachedAt) ? obj.cachedAt : null;
      return { schemas, cachedAt: schemas.length > 0 ? cachedAt : null };
    }
  } catch {
    // Ignore malformed cache or restricted storage access.
  }
  return { schemas: [], cachedAt: null };
}

function saveCachedSchemasToStorage(schemas: LiveLinkTypeSchema[], cachedAt: number): void {
  try {
    if (typeof window === 'undefined' || !window.localStorage) return;
    const payload: PersistedSchemaCache = { schemas, cachedAt };
    window.localStorage.setItem(CACHED_SCHEMAS_STORAGE_KEY, JSON.stringify(payload));
  } catch {
    // Ignore storage quota or serialization failures.
  }
}

export function selectEffectiveSchemas(state: {
  liveLink: Pick<LiveLinkStoreState, 'connectionState' | 'schemas'>;
  cachedSchemas: LiveLinkTypeSchema[];
  cachedSchemasAt: number | null;
}): EffectiveSchemasResult {
  if (state.liveLink.connectionState === 'connected' && state.liveLink.schemas.length > 0) {
    return { schemas: state.liveLink.schemas, source: 'online', cachedAt: state.cachedSchemasAt };
  }
  if (state.cachedSchemas.length > 0) {
    return { schemas: state.cachedSchemas, source: 'cache', cachedAt: state.cachedSchemasAt };
  }
  return { schemas: [], source: 'none', cachedAt: null };
}

const initialSchemaCache = loadCachedSchemasFromStorage();

function errMsg(err: unknown): string { return err instanceof Error ? err.message : String(err); }
function basenameOf(path: string): string { const idx = Math.max(path.lastIndexOf('/'), path.lastIndexOf('\\')); return idx >= 0 ? path.slice(idx + 1) : path; }

function syncActiveTab(openTabs: OpenDocumentTab[], activePath: string | null, fallbackRev = 0): ActiveDocMirror {
  const tab = activePath ? openTabs.find((t) => t.path === activePath) ?? null : null;
  if (!tab) {
    return {
      openTabs, activeAssetPath: null, activeKind: null, document: null, dirty: false,
      docRevision: fallbackRev, undoStack: [], redoStack: [], canUndo: false, canRedo: false,
    };
  }
  return {
    openTabs, activeAssetPath: tab.path, activeKind: tab.kind, document: tab.document, dirty: tab.dirty,
    docRevision: tab.docRevision, undoStack: tab.undoStack, redoStack: tab.redoStack,
    canUndo: tab.undoStack.length > 0, canRedo: tab.redoStack.length > 0,
  };
}

function schedulePropFlush(onError: (msg: string) => void): void {
  if (writeFlushTimer !== null) return;
  writeFlushTimer = window.setTimeout(async () => {
    writeFlushTimer = null;
    const batch = Array.from(pendingPropWrites.entries());
    pendingPropWrites.clear();
    for (const [target, item] of batch) {
      try {
        const res = await liveLinkApi.writeProps(target, item.values);
        item.callbacks.forEach((cb) => cb(res));
      } catch (err) { onError(errMsg(err)); }
    }
  }, 32);
}

export const useEditorStore = create<EditorState>((set, get) => {
  const applyMutation = <T extends AssetDocument = AssetDocument>(updater: (prev: T) => T, opts?: { recordUndo?: boolean }) => {
    const state = get();
    const activePath = state.activeAssetPath;
    if (!activePath || !state.document) return;
    const next = updater(state.document as T);
    if (next === state.document) return;
    const rec = opts?.recordUndo !== false;
    set((s) => {
      const idx = s.openTabs.findIndex((t) => t.path === activePath);
      if (idx < 0) return s;
      const prevTab = s.openTabs[idx];
      const nextTab: OpenDocumentTab = {
        ...prevTab,
        document: next,
        dirty: true,
        docRevision: prevTab.docRevision + 1,
        undoStack: rec ? [...prevTab.undoStack.slice(-(MAX_UNDO - 1)), prevTab.document] : prevTab.undoStack,
        redoStack: rec ? [] : prevTab.redoStack,
      };
      const openTabs = s.openTabs.slice();
      openTabs[idx] = nextTab;
      return syncActiveTab(openTabs, activePath, s.docRevision);
    });
  };

  return {
    rpcConnected: false, workspace: null, assetTree: [], treeLoading: false,
    openTabs: [], activeAssetPath: null, activeKind: null, document: null, dirty: false, docRevision: 0,
    undoStack: [], redoStack: [], canUndo: false, canRedo: false, statusMessage: null,
    viewport: { ...DEFAULT_VIEWPORT }, liveLink: { ...DEFAULT_LIVELINK },
    timelineSchema: { ...DEFAULT_TIMELINE_SCHEMA },
    cachedSchemas: initialSchemaCache.schemas, cachedSchemasAt: initialSchemaCache.cachedAt,
    openPanelIds: EDITOR_PANELS.map((p) => p.id),

    setOpenPanelIds: (ids) => set((s) => (
      s.openPanelIds.length === ids.length && s.openPanelIds.every((id, i) => id === ids[i]) ? s : { openPanelIds: ids }
    )),
    setLayoutHandlers: ({ focusPanel, togglePanel, closePanel, resetLayout }) => set({
      _focusPanel: focusPanel, _togglePanel: togglePanel, _closePanel: closePanel, _resetLayout: resetLayout,
    }),
    focusPanel: (panelId) => get()._focusPanel?.(panelId),
    togglePanel: (panelId) => get()._togglePanel?.(panelId),
    closePanel: (panelId) => get()._closePanel?.(panelId),
    resetLayout: () => get()._resetLayout?.(),
    setStatus: (msg) => set({ statusMessage: msg }),

    initRpc: () => {
      if (rpcInitialized) return;
      rpcInitialized = true;
      rpcClient.onConnectionChange((connected) => {
        set({ rpcConnected: connected });
        if (!connected) return;
        void assetsApi.getWorkspaceInfo().then((workspace) => set({ workspace })).catch(() => undefined);
        void get().refreshTree();
        void get().loadTimelineSchema();
        void liveLinkApi.getState().then((snap) => get().applyLiveLinkSnapshot(snap)).catch(() => undefined);
      });
      rpcClient.onEvent('livelink.stateChanged', (data) => get().applyLiveLinkSnapshot(liveLinkApi.normalizeSnapshot(data)));
      rpcClient.start();
    },

    loadTimelineSchema: async () => {
      set((s) => ({ timelineSchema: { ...s.timelineSchema, loading: true, error: null } }));
      try {
        const snapshot = await fetchTimelineSchema();
        set({ timelineSchema: { snapshot, loading: false, error: null } });
      } catch (err) {
        const msg = errMsg(err);
        set((s) => ({ timelineSchema: { snapshot: s.timelineSchema.snapshot, loading: false, error: msg } }));
      }
    },

    refreshTimelineSchema: async () => {
      await get().loadTimelineSchema();
    },

    refreshTree: async () => {
      set({ treeLoading: true });
      try { set({ assetTree: await assetsApi.listTree(), treeLoading: false }); }
      catch (err) { set({ treeLoading: false, statusMessage: errMsg(err) }); }
    },

    openAsset: async (path) => {
      const kind = inferAssetKind(path);
      if (!kind) { set({ statusMessage: `不支持的文件类型: ${path}` }); return; }
      // Already open in a tab: activate directly without discarding edits or undo history
      if (get().openTabs.some((t) => t.path === path)) {
        get().switchTab(path);
        return;
      }
      try {
        const parsed = await assetsApi.readFile<AssetDocument>(path);
        set((s) => {
          if (s.openTabs.some((t) => t.path === path)) {
            return { ...syncActiveTab(s.openTabs, path, s.docRevision), statusMessage: null };
          }
          const newTab: OpenDocumentTab = {
            path, kind, document: parsed, dirty: false, docRevision: 1, undoStack: [], redoStack: [],
          };
          return { ...syncActiveTab([...s.openTabs, newTab], path, s.docRevision), statusMessage: null };
        });
      } catch (err) { set({ statusMessage: `打开失败: ${errMsg(err)}` }); }
    },

    switchTab: (path) => {
      set((s) => {
        if (s.activeAssetPath === path || !s.openTabs.some((t) => t.path === path)) return s;
        return { ...syncActiveTab(s.openTabs, path, s.docRevision), statusMessage: null };
      });
    },

    closeTab: (path, opts) => {
      const { openTabs, activeAssetPath, docRevision } = get();
      const idx = openTabs.findIndex((t) => t.path === path);
      if (idx < 0) return false;
      const target = openTabs[idx];
      if (!opts?.force && target.dirty && !window.confirm(`「${basenameOf(path)}」有未保存更改，确定关闭该标签页吗？`)) return false;
      const nextTabs = openTabs.filter((t) => t.path !== path);
      const nextActive = activeAssetPath === path
        ? (nextTabs[idx]?.path ?? nextTabs[idx - 1]?.path ?? null)
        : activeAssetPath;
      set(syncActiveTab(nextTabs, nextActive, docRevision + 1));
      return true;
    },

    closeOtherTabs: (keepPath) => {
      const { openTabs, docRevision } = get();
      const keep = openTabs.find((t) => t.path === keepPath);
      if (!keep) return;
      const dirtyOthers = openTabs.filter((t) => t.path !== keepPath && t.dirty);
      if (dirtyOthers.length > 0 && !window.confirm(`有 ${dirtyOthers.length} 个其他标签页存在未保存更改，确定放弃更改并关闭它们吗？`)) return;
      set(syncActiveTab([keep], keep.path, docRevision + 1));
    },

    saveAsset: async () => {
      if (!flushBeforeSave()) {
        set({ statusMessage: '保存已中止：存在未修正的扩展 JSON 语法错误' });
        return false;
      }
      const { activeAssetPath: savedPath, document, docRevision: savedRevision } = get();
      if (!savedPath || !document) return false;
      try {
        const res = await assetsApi.writeFile(savedPath, JSON.stringify(document, null, 2));
        const warnings = Array.isArray(res?.warnings) ? res.warnings : [];
        const warnSuffix = warnings.length > 0 ? `（${warnings.length} 条兼容性告警）` : '';
        set((s) => {
          const idx = s.openTabs.findIndex((t) => t.path === savedPath);
          if (idx < 0) return { statusMessage: `已保存 ${savedPath}${warnSuffix}` };
          const tab = s.openTabs[idx];
          const unchanged = tab.docRevision === savedRevision;
          const openTabs = s.openTabs.slice();
          if (unchanged) openTabs[idx] = { ...tab, dirty: false };
          return {
            ...syncActiveTab(openTabs, s.activeAssetPath, s.docRevision),
            statusMessage: unchanged
              ? `已保存 ${savedPath}${warnSuffix}`
              : `已保存 ${savedPath}${warnSuffix}（存在更新修改尚未保存）`,
          };
        });
        return true;
      } catch (err) { set({ statusMessage: `保存失败: ${errMsg(err)}` }); return false; }
    },

    createAsset: async (path, kind, template = 'empty') => {
      try {
        const res = await assetsApi.createAsset(path, kind, template);
        await get().refreshTree();
        await get().openAsset(res?.path || path);
      } catch (err) { set({ statusMessage: `新建失败: ${errMsg(err)}` }); }
    },

    deleteAsset: async (path) => {
      try {
        await assetsApi.deleteFile(path);
        if (get().openTabs.some((t) => t.path === path)) get().closeTab(path, { force: true });
        await get().refreshTree();
      } catch (err) { set({ statusMessage: `删除失败: ${errMsg(err)}` }); }
    },

    renameAsset: async (oldPath, newPath) => {
      try {
        const res = await assetsApi.renameFile(oldPath, newPath);
        const finalPath = res?.newPath || res?.path || newPath;
        const nextKind = inferAssetKind(finalPath);
        set((s) => {
          if (!s.openTabs.some((t) => t.path === oldPath)) return s;
          const openTabs = s.openTabs.map((t) => (t.path === oldPath ? { ...t, path: finalPath, kind: nextKind ?? t.kind } : t));
          const nextActive = s.activeAssetPath === oldPath ? finalPath : s.activeAssetPath;
          return syncActiveTab(openTabs, nextActive, s.docRevision);
        });
        await get().refreshTree();
      } catch (err) { set({ statusMessage: `重命名失败: ${errMsg(err)}` }); }
    },

    updateDocument: applyMutation,
    mutateDocument: applyMutation,

    undo: () => {
      const { activeAssetPath } = get();
      if (!activeAssetPath) return;
      set((s) => {
        const idx = s.openTabs.findIndex((t) => t.path === activeAssetPath);
        if (idx < 0) return s;
        const tab = s.openTabs[idx];
        if (tab.undoStack.length === 0) return s;
        const nextTab: OpenDocumentTab = {
          ...tab,
          document: tab.undoStack[tab.undoStack.length - 1],
          dirty: true,
          docRevision: tab.docRevision + 1,
          undoStack: tab.undoStack.slice(0, -1),
          redoStack: [...tab.redoStack.slice(-(MAX_UNDO - 1)), tab.document],
        };
        const openTabs = s.openTabs.slice();
        openTabs[idx] = nextTab;
        return syncActiveTab(openTabs, activeAssetPath, s.docRevision);
      });
    },

    redo: () => {
      const { activeAssetPath } = get();
      if (!activeAssetPath) return;
      set((s) => {
        const idx = s.openTabs.findIndex((t) => t.path === activeAssetPath);
        if (idx < 0) return s;
        const tab = s.openTabs[idx];
        if (tab.redoStack.length === 0) return s;
        const nextTab: OpenDocumentTab = {
          ...tab,
          document: tab.redoStack[tab.redoStack.length - 1],
          dirty: true,
          docRevision: tab.docRevision + 1,
          redoStack: tab.redoStack.slice(0, -1),
          undoStack: [...tab.undoStack.slice(-(MAX_UNDO - 1)), tab.document],
        };
        const openTabs = s.openTabs.slice();
        openTabs[idx] = nextTab;
        return syncActiveTab(openTabs, activeAssetPath, s.docRevision);
      });
    },

    setViewport: (patch) => set((s) => ({ viewport: { ...s.viewport, ...patch } })),
    resetViewport: () => set((s) => ({ viewport: { ...s.viewport, zoom: 4, panX: 0, panY: 0 } })),

    applyLiveLinkSnapshot: (snap) => set((s) => {
      const animTargets = snap.targets.filter((t) => t.kind === 'animation_runtime');
      const syncAnimTarget = animTargets.some((t) => t.id === s.liveLink.syncAnimTarget)
        ? s.liveLink.syncAnimTarget : (animTargets[0]?.id ?? s.liveLink.syncAnimTarget);
      let cachedSchemas = s.cachedSchemas;
      let cachedSchemasAt = s.cachedSchemasAt;
      if (snap.schemas.length > 0) {
        const now = Date.now();
        cachedSchemas = snap.schemas;
        cachedSchemasAt = now;
        saveCachedSchemasToStorage(snap.schemas, now);
      }
      return {
        liveLink: {
          ...s.liveLink, connectionState: snap.state, hello: snap.hello, schemas: snap.schemas,
          targets: snap.targets, lastError: snap.lastError, syncAnimTarget,
          activePreview: snap.preview !== undefined ? snap.preview : (snap.state === 'connected' ? s.liveLink.activePreview : null),
        },
        cachedSchemas,
        cachedSchemasAt,
      };
    }),

    getEffectiveSchemas: () => selectEffectiveSchemas(get()),

    connectLiveLink: async (pipeName) => {
      const name = pipeName ?? get().liveLink.pipeName;
      set((s) => ({ liveLink: { ...s.liveLink, pipeName: name, connectionState: 'connecting', lastError: null } }));
      try { get().applyLiveLinkSnapshot(await liveLinkApi.connect(name)); }
      catch (err) { set((s) => ({ liveLink: { ...s.liveLink, connectionState: 'error', lastError: errMsg(err) } })); }
    },

    disconnectLiveLink: async () => {
      try {
        get().applyLiveLinkSnapshot(await liveLinkApi.disconnect());
        set((s) => ({ liveLink: { ...s.liveLink, activePreview: null } }));
      } catch (err) { set((s) => ({ liveLink: { ...s.liveLink, lastError: errMsg(err) } })); }
    },

    refreshLiveLink: async () => {
      try { get().applyLiveLinkSnapshot(await liveLinkApi.refresh()); }
      catch (err) { set((s) => ({ liveLink: { ...s.liveLink, lastError: errMsg(err) } })); }
    },

    setLiveLinkOptions: (patch) => set((s) => ({ liveLink: { ...s.liveLink, ...patch } })),
    setTimelineSlotMapping: (slotId, targetId) =>
      set((s) => {
        const next = { ...s.liveLink.timelineSlotMappings };
        if (targetId) next[slotId] = targetId;
        else delete next[slotId];
        return { liveLink: { ...s.liveLink, timelineSlotMappings: next } };
      }),

    queueWriteProps: (target, values, onResult) => {
      let entry = pendingPropWrites.get(target);
      if (!entry) { entry = { values: {}, callbacks: [] }; pendingPropWrites.set(target, entry); }
      Object.assign(entry.values, values);
      if (onResult) entry.callbacks.push(onResult);
      schedulePropFlush((msg) => set((s) => ({ liveLink: { ...s.liveLink, lastError: msg } })));
    },

    pushAnimPreview: async (params) => {
      try {
        const activePreview = await liveLinkApi.previewAnim(params);
        set((s) => ({ liveLink: { ...s.liveLink, activePreview, lastError: null } }));
        return activePreview;
      } catch (err) { set((s) => ({ liveLink: { ...s.liveLink, lastError: errMsg(err) } })); return null; }
    },

    pushTimelinePreview: async (params) => {
      try {
        const activePreview = await liveLinkApi.previewTimeline(params);
        set((s) => ({ liveLink: { ...s.liveLink, activePreview, lastError: null } }));
        return activePreview;
      } catch (err) { set((s) => ({ liveLink: { ...s.liveLink, lastError: errMsg(err) } })); return null; }
    },

    pushPreviewTime: async (params) => {
      try {
        const activePreview = await liveLinkApi.setPreviewTime(params);
        set((s) => ({ liveLink: { ...s.liveLink, activePreview, lastError: null } }));
        return activePreview;
      } catch (err) { set((s) => ({ liveLink: { ...s.liveLink, lastError: errMsg(err) } })); return null; }
    },

    stopLivePreview: async () => {
      try { await liveLinkApi.stopPreview(); set((s) => ({ liveLink: { ...s.liveLink, activePreview: null, lastError: null } })); }
      catch (err) { set((s) => ({ liveLink: { ...s.liveLink, lastError: errMsg(err) } })); }
    },
  };
});
