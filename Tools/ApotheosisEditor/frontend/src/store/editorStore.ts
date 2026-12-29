import { create } from 'zustand';
import { assetsApi, fetchTimelineSchema, liveLinkApi, rpcClient } from '../api/rpcClient';
import {
  inferAssetKind, type AnimationClipData, type AssetDocument, type AssetKind, type AssetTemplate, type AssetTreeNode,
  type ContentRefCatalog, type TimelineData, type TimelineSchemaSnapshot, type WorkspaceInfo,
} from '../types/assets';
import { quantizeAnimationClipTimes, quantizeTimelineTimes } from '../utils/frameTime';
import type {
  LiveLinkConnectionState, LiveLinkHelloInfo, LiveLinkPreviewState, LiveLinkPropertySchema,
  LiveLinkStateSnapshot, LiveLinkTargetInfo, LiveLinkTypeSchema, LiveLinkWriteResult,
  PreviewAnimParams, PreviewTimelineParams, SetPreviewTimeParams,
} from '../types/livelink';

export const CACHED_SCHEMAS_STORAGE_KEY = 'apotheosis.v2.cachedSchemas';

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

export interface DocumentHistoryEntry {
  targetKey: string;
  targetPath: string;
  snapshot: AssetDocument;
  previousRevision: number;
  expectedRevision: number;
}

export interface LinkedDocumentEntry {
  path: string;
  kind: AssetKind;
  document: AssetDocument | null;
  dirty: boolean;
  docRevision: number;
  loadError?: string;
}

export interface OpenDocumentTab {
  path: string;
  kind: AssetKind;
  document: AssetDocument;
  dirty: boolean;
  docRevision: number;
  undoStack: DocumentHistoryEntry[];
  redoStack: DocumentHistoryEntry[];
}

export type SharedDocumentEntry = OpenDocumentTab | LinkedDocumentEntry;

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
  timelineInputMappings: Record<string, string>; activePreview: LiveLinkPreviewState | null;
}

interface ActiveDocMirror {
  openTabs: OpenDocumentTab[];
  activeAssetPath: string | null;
  activeKind: AssetKind | null;
  document: AssetDocument | null;
  dirty: boolean;
  docRevision: number;
  undoStack: DocumentHistoryEntry[];
  redoStack: DocumentHistoryEntry[];
  canUndo: boolean;
  canRedo: boolean;
}

interface EditorState extends ActiveDocMirror {
  rpcConnected: boolean; workspace: WorkspaceInfo | null; assetTree: AssetTreeNode[]; treeLoading: boolean;
  linkedDocs: Record<string, LinkedDocumentEntry>;
  statusMessage: string | null;
  historyNonce: number;
  viewport: ViewportState; liveLink: LiveLinkStoreState;
  timelineSchema: TimelineSchemaStoreState;
  contentRefs: ContentRefCatalog | null;
  cachedSchemas: LiveLinkTypeSchema[];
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
  refreshContentRefs: () => Promise<void>;
  loadTimelineSchema: () => Promise<void>;
  refreshTimelineSchema: () => Promise<void>;
  openAsset: (path: string, opts?: { skipDirtyConfirm?: boolean }) => Promise<void>;
  switchTab: (path: string) => void;
  closeTab: (path: string, opts?: { force?: boolean }) => boolean;
  closeOtherTabs: (path: string) => void;
  getDocumentEntry: (path: string) => SharedDocumentEntry | null;
  ensureDocumentLoaded: (path: string) => Promise<SharedDocumentEntry | null>;
  promoteLinkedDocToBackgroundTab: (path: string, opts?: { silent?: boolean }) => boolean;
  saveDocumentByPath: (path: string) => Promise<boolean>;
  saveAsset: () => Promise<boolean>; createAsset: (path: string, kind: AssetKind, template?: AssetTemplate) => Promise<void>;
  deleteAsset: (path: string) => Promise<void>; renameAsset: (oldPath: string, newPath: string) => Promise<void>;
  updateDocument: <T extends AssetDocument = AssetDocument>(updater: (prev: T) => T, opts?: { recordUndo?: boolean }) => void;
  mutateDocument: <T extends AssetDocument = AssetDocument>(updater: (prev: T) => T, opts?: { recordUndo?: boolean }) => void;
  updateDocumentByPath: <T extends AssetDocument = AssetDocument>(path: string, updater: (prev: T) => T, opts?: { recordUndo?: boolean; ownerTabKey?: string }) => boolean;
  undo: () => void; redo: () => void;
  setViewport: (patch: Partial<ViewportState>) => void; resetViewport: () => void;
  applyLiveLinkSnapshot: (snap: LiveLinkStateSnapshot) => void;
  connectLiveLink: (pipeName?: string) => Promise<void>; disconnectLiveLink: () => Promise<void>; refreshLiveLink: () => Promise<void>;
  setLiveLinkOptions: (patch: Partial<Pick<LiveLinkStoreState, 'pipeName' | 'syncAnimEnabled' | 'syncAnimTarget' | 'syncTimelineEnabled'>>) => void;
  setTimelineInputMapping: (inputId: string, targetId: string) => void;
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
  timelineInputMappings: {}, activePreview: null,
};

const DEFAULT_TIMELINE_SCHEMA: TimelineSchemaStoreState = {
  snapshot: null,
  loading: false,
  error: null,
};

interface InflightDocLoad {
  epoch: number;
  promise: Promise<{ path: string; kind: AssetKind; document: AssetDocument }>;
}

const pendingPropWrites = new Map<string, { values: Record<string, unknown>; callbacks: Array<(res: LiveLinkWriteResult) => void> }>();
const inflightDocLoads = new Map<string, InflightDocLoad>();
const docKeyEpochs = new Map<string, number>();
let writeFlushTimer: number | null = null;
let rpcInitialized = false;

function getDocKeyEpoch(key: string): number {
  return docKeyEpochs.get(key) ?? 0;
}

function invalidateDocKey(key: string): number {
  if (!key) return 0;
  const next = getDocKeyEpoch(key) + 1;
  docKeyEpochs.set(key, next);
  inflightDocLoads.delete(key);
  return next;
}

function loadDocumentDeduplicated(key: string, relPath: string, kind: AssetKind): InflightDocLoad {
  const epoch = getDocKeyEpoch(key);
  const existing = inflightDocLoads.get(key);
  if (existing && existing.epoch === epoch) return existing;
  const promise = assetsApi.readFile<AssetDocument>(relPath).then((document) => ({ path: relPath, kind, document }));
  const record: InflightDocLoad = { epoch, promise };
  inflightDocLoads.set(key, record);
  void promise.finally(() => {
    if (inflightDocLoads.get(key) === record) inflightDocLoads.delete(key);
  });
  return record;
}

/** Normalize a workspace asset path relative to Assets/ (slashes unified, leading ./, /, and Assets/ stripped). */
export function normalizeRelativeAssetPath(path: string): string {
  let s = (path ?? '').trim().replace(/\\/g, '/').replace(/\/+/g, '/');
  while (true) {
    if (s.startsWith('./')) s = s.slice(2).replace(/^\/+/, '');
    else if (s.startsWith('/')) s = s.replace(/^\/+/, '');
    else if (s.toLowerCase().startsWith('assets/')) s = s.slice('assets/'.length).replace(/^\/+/, '');
    else break;
  }
  return s;
}

/** Canonical case-insensitive document key shared across openTabs, linkedDocs, and .timeline clip references. */
export function canonicalDocKey(path: string): string {
  return normalizeRelativeAssetPath(path).toLowerCase();
}

function findTreePathByKey(nodes: readonly AssetTreeNode[], key: string): string | null {
  for (const node of nodes) {
    if (node.isDir) {
      if (node.children) {
        const hit = findTreePathByKey(node.children, key);
        if (hit) return hit;
      }
    } else if (canonicalDocKey(node.path) === key) {
      return node.path;
    }
  }
  return null;
}

function collectTimelineAnimRefs(doc: TimelineData): string[] {
  const seen = new Set<string>();
  const refs: string[] = [];
  const visitTracks = (tracks?: readonly TimelineData['tracks'][number][]) => {
    for (const tr of tracks ?? []) {
      if (tr.kind !== 'animation') continue;
      for (const clip of tr.clips ?? []) {
        const raw = (clip.clip ?? '').trim();
        const key = canonicalDocKey(raw);
        if (!key || seen.has(key)) continue;
        seen.add(key);
        refs.push(raw);
      }
    }
  };
  visitTracks(doc.tracks);
  for (const input of doc.inputs ?? []) {
    visitTracks(input.tracks);
  }
  return refs;
}

export interface DocumentLookupState {
  openTabs: readonly OpenDocumentTab[];
  linkedDocs: Readonly<Record<string, LinkedDocumentEntry>>;
}

/** Return paths of dirty in-memory .anim documents referenced by a .timeline tab. */
export function getDirtyLinkedAnimPaths(state: DocumentLookupState, timelineTab: OpenDocumentTab | null | undefined): string[] {
  if (!timelineTab || timelineTab.kind !== 'timeline' || !timelineTab.document) return [];
  const mainKey = canonicalDocKey(timelineTab.path);
  const refs = collectTimelineAnimRefs(timelineTab.document as TimelineData);
  const dirtyPaths: string[] = [];
  for (const ref of refs) {
    const animKey = canonicalDocKey(ref);
    if (!animKey || animKey === mainKey) continue;
    const tabIdx = findTabIndexByKey(state.openTabs, animKey);
    const entry = tabIdx >= 0 ? state.openTabs[tabIdx] : state.linkedDocs[animKey];
    if (entry && entry.kind === 'anim' && entry.document !== null && entry.dirty) {
      dirtyPaths.push(entry.path);
    }
  }
  return dirtyPaths;
}

/** Whether a tab itself is dirty or (for .timeline) references any dirty in-memory .anim document. */
export function tabHasUnsavedChanges(state: DocumentLookupState, tab: OpenDocumentTab | null | undefined): boolean {
  if (!tab) return false;
  if (tab.dirty) return true;
  return getDirtyLinkedAnimPaths(state, tab).length > 0;
}

function getOrphanDirtyLinkedAnimEntries(
  closingTabs: readonly OpenDocumentTab[],
  remainingTabs: readonly OpenDocumentTab[],
  linkedDocs: Readonly<Record<string, LinkedDocumentEntry>>,
): Array<{ key: string; path: string }> {
  const remainingTabKeys = new Set(remainingTabs.map((t) => canonicalDocKey(t.path)));
  const stillReferencedKeys = new Set<string>();
  for (const tab of remainingTabs) {
    if (tab.kind !== 'timeline' || !tab.document) continue;
    for (const ref of collectTimelineAnimRefs(tab.document as TimelineData)) {
      const k = canonicalDocKey(ref);
      if (k) stillReferencedKeys.add(k);
    }
  }
  const seen = new Set<string>();
  const orphans: Array<{ key: string; path: string }> = [];
  for (const tab of closingTabs) {
    if (tab.kind !== 'timeline' || !tab.document) continue;
    for (const ref of collectTimelineAnimRefs(tab.document as TimelineData)) {
      const k = canonicalDocKey(ref);
      if (!k || seen.has(k) || remainingTabKeys.has(k) || stillReferencedKeys.has(k)) continue;
      const linked = linkedDocs[k];
      if (linked && linked.kind === 'anim' && linked.document !== null && linked.dirty) {
        seen.add(k);
        orphans.push({ key: k, path: linked.path });
      }
    }
  }
  return orphans;
}

function isAnimReferencedByAnyOpenTimeline(animKey: string, tabs: readonly OpenDocumentTab[]): boolean {
  if (!animKey) return false;
  for (const tab of tabs) {
    if (tab.kind !== 'timeline' || !tab.document) continue;
    for (const ref of collectTimelineAnimRefs(tab.document as TimelineData)) {
      if (canonicalDocKey(ref) === animKey) return true;
    }
  }
  return false;
}

function pruneHistoryForKeys(openTabs: readonly OpenDocumentTab[], keysToPrune: ReadonlySet<string>): OpenDocumentTab[] {
  if (keysToPrune.size === 0) return openTabs.slice();
  return openTabs.map((t) => {
    const nextUndo = t.undoStack.filter((e) => !keysToPrune.has(e.targetKey));
    const nextRedo = t.redoStack.filter((e) => !keysToPrune.has(e.targetKey));
    if (nextUndo.length === t.undoStack.length && nextRedo.length === t.redoStack.length) return t;
    return { ...t, undoStack: nextUndo, redoStack: nextRedo };
  });
}

function rebaseMatchingHistoryTop(
  stack: readonly DocumentHistoryEntry[],
  targetKey: string,
  fromRevision: number,
  toRevision: number,
): DocumentHistoryEntry[] {
  for (let i = stack.length - 1; i >= 0; i--) {
    if (stack[i].targetKey !== targetKey) continue;
    if (stack[i].expectedRevision !== fromRevision) return stack.slice();
    const copy = stack.slice();
    copy[i] = { ...copy[i], expectedRevision: toRevision };
    return copy;
  }
  return stack.slice();
}

type BeforeSaveFlusher = () => boolean;
const beforeSaveFlushers = new Set<BeforeSaveFlusher>();

/** Register a synchronous draft-flushing callback invoked right before `saveAsset` serializes the document. */
export function registerBeforeSaveFlusher(flusher: BeforeSaveFlusher): () => void {
  beforeSaveFlushers.add(flusher);
  return () => { beforeSaveFlushers.delete(flusher); };
}

type AnimKeysReindexedListener = (animKey: string) => void;
const animKeysReindexedListeners = new Set<AnimKeysReindexedListener>();

/** Register a callback invoked when save-time quantization merges or reorders keyframes on an .anim document. */
export function registerAnimKeysReindexedListener(listener: AnimKeysReindexedListener): () => void {
  animKeysReindexedListeners.add(listener);
  return () => { animKeysReindexedListeners.delete(listener); };
}

function didAnimTrackKeysChangeStructure(prevDoc: AnimationClipData, nextDoc: AnimationClipData): boolean {
  const prevTracks = prevDoc.tracks ?? [];
  const nextTracks = nextDoc.tracks ?? [];
  if (prevTracks.length !== nextTracks.length) return true;
  for (let i = 0; i < prevTracks.length; i++) {
    const pk = prevTracks[i]?.curve?.keys ?? [];
    const nk = nextTracks[i]?.curve?.keys ?? [];
    if (pk.length !== nk.length) return true;
    for (let j = 0; j < pk.length; j++) {
      if (pk[j].v !== nk[j].v) return true;
    }
  }
  return false;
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

const initialSchemaCache = loadCachedSchemasFromStorage();

function errMsg(err: unknown): string { return err instanceof Error ? err.message : String(err); }
function basenameOf(path: string): string { const idx = Math.max(path.lastIndexOf('/'), path.lastIndexOf('\\')); return idx >= 0 ? path.slice(idx + 1) : path; }

function findTabIndexByKey(openTabs: readonly OpenDocumentTab[], key: string): number {
  if (!key) return -1;
  return openTabs.findIndex((t) => canonicalDocKey(t.path) === key);
}

function syncActiveTab(openTabs: OpenDocumentTab[], activePath: string | null, fallbackRev = 0): ActiveDocMirror {
  const activeKey = activePath ? canonicalDocKey(activePath) : '';
  const tab = activeKey ? (openTabs.find((t) => t.path === activePath) ?? openTabs.find((t) => canonicalDocKey(t.path) === activeKey) ?? null) : null;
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
  interface SaveSingleResult {
    ok: boolean;
    path: string;
    warnings: string[];
    unchanged: boolean;
    error?: string;
  }

  const updateDocumentByPath = <T extends AssetDocument = AssetDocument>(
    path: string,
    updater: (prev: T) => T,
    opts?: { recordUndo?: boolean; ownerTabKey?: string },
  ): boolean => {
    const targetKey = canonicalDocKey(path);
    if (!targetKey) return false;
    const state = get();
    const tabIdx = findTabIndexByKey(state.openTabs, targetKey);
    const linked = tabIdx < 0 ? state.linkedDocs[targetKey] : undefined;
    const prevDoc = tabIdx >= 0 ? state.openTabs[tabIdx].document : (linked?.document ?? null);
    if (!prevDoc) return false;

    const next = updater(prevDoc as T);
    if (next === prevDoc) return false;
    const rec = opts?.recordUndo !== false;
    const explicitOwnerKey = opts?.ownerTabKey ? canonicalDocKey(opts.ownerTabKey) : '';

    set((s) => {
      const liveTabIdx = findTabIndexByKey(s.openTabs, targetKey);
      const liveLinked = liveTabIdx < 0 ? s.linkedDocs[targetKey] : undefined;
      if (liveTabIdx < 0 && (!liveLinked || liveLinked.document === null)) return s;

      const activeKey = s.activeAssetPath ? canonicalDocKey(s.activeAssetPath) : '';
      const ownerIdx = explicitOwnerKey
        ? findTabIndexByKey(s.openTabs, explicitOwnerKey)
        : (activeKey ? findTabIndexByKey(s.openTabs, activeKey) : liveTabIdx);
      const openTabs = s.openTabs.slice();
      let linkedDocs = s.linkedDocs;
      const targetPath = liveTabIdx >= 0 ? openTabs[liveTabIdx].path : liveLinked!.path;
      const currentSnapshot = liveTabIdx >= 0 ? openTabs[liveTabIdx].document : liveLinked!.document!;
      const prevRev = liveTabIdx >= 0 ? openTabs[liveTabIdx].docRevision : liveLinked!.docRevision;
      const nextRev = prevRev + 1;
      const historyEntry: DocumentHistoryEntry = {
        targetKey,
        targetPath,
        snapshot: currentSnapshot,
        previousRevision: prevRev,
        expectedRevision: nextRev,
      };

      const applyOwnerHistory = (tab: OpenDocumentTab): Pick<OpenDocumentTab, 'undoStack' | 'redoStack'> => {
        if (rec) {
          return {
            undoStack: [...tab.undoStack.slice(-(MAX_UNDO - 1)), historyEntry],
            redoStack: [],
          };
        }
        // Continuous non-undo drag updates advance the top undo entry's expectedRevision on the same owner tab.
        const top = tab.undoStack[tab.undoStack.length - 1];
        if (top && top.targetKey === targetKey && top.expectedRevision === prevRev) {
          const nextUndo = tab.undoStack.slice();
          nextUndo[nextUndo.length - 1] = { ...top, expectedRevision: nextRev };
          return { undoStack: nextUndo, redoStack: tab.redoStack };
        }
        return { undoStack: tab.undoStack, redoStack: tab.redoStack };
      };

      if (liveTabIdx >= 0) {
        const prevTab = openTabs[liveTabIdx];
        const isOwnerSelf = ownerIdx === liveTabIdx;
        const selfHistory = isOwnerSelf
          ? applyOwnerHistory(prevTab)
          : { undoStack: prevTab.undoStack, redoStack: rec ? [] : prevTab.redoStack };
        openTabs[liveTabIdx] = {
          ...prevTab,
          document: next,
          dirty: true,
          docRevision: nextRev,
          undoStack: selfHistory.undoStack,
          redoStack: selfHistory.redoStack,
        };
      } else {
        linkedDocs = {
          ...s.linkedDocs,
          [targetKey]: {
            ...liveLinked!,
            document: next,
            dirty: true,
            docRevision: nextRev,
            loadError: undefined,
          },
        };
      }

      if (ownerIdx >= 0 && liveTabIdx !== ownerIdx) {
        const ownerTab = openTabs[ownerIdx];
        const ownerHistory = applyOwnerHistory(ownerTab);
        openTabs[ownerIdx] = {
          ...ownerTab,
          undoStack: ownerHistory.undoStack,
          redoStack: ownerHistory.redoStack,
        };
      }

      return { ...syncActiveTab(openTabs, s.activeAssetPath, s.docRevision), linkedDocs };
    });
    return true;
  };

  const applyMutation = <T extends AssetDocument = AssetDocument>(updater: (prev: T) => T, opts?: { recordUndo?: boolean }) => {
    const activePath = get().activeAssetPath;
    if (!activePath) return;
    updateDocumentByPath(activePath, updater, opts);
  };

  const saveDocumentByKeyInternal = async (targetKey: string): Promise<SaveSingleResult> => {
    const s0 = get();
    const tabIdx = findTabIndexByKey(s0.openTabs, targetKey);
    const linked = tabIdx < 0 ? s0.linkedDocs[targetKey] : undefined;
    const entry = tabIdx >= 0 ? s0.openTabs[tabIdx] : linked;
    if (!entry || !entry.document) {
      return { ok: false, path: entry?.path ?? targetKey, warnings: [], unchanged: true, error: '文档未加载' };
    }

    const savedPath = entry.path;
    const rawDoc = entry.document;
    const savedDoc: AssetDocument = entry.kind === 'anim'
      ? quantizeAnimationClipTimes(rawDoc as AnimationClipData)
      : entry.kind === 'timeline'
        ? quantizeTimelineTimes(rawDoc as TimelineData)
        : rawDoc;
    const docChanged = savedDoc !== rawDoc;
    const keysReindexed = docChanged
      && entry.kind === 'anim'
      && didAnimTrackKeysChangeStructure(rawDoc as AnimationClipData, savedDoc as AnimationClipData);
    const savedRevision = entry.docRevision;
    try {
      const res = await assetsApi.writeFile(savedPath, JSON.stringify(savedDoc, null, 2));
      const warnings = Array.isArray(res?.warnings) ? res.warnings : [];
      let unchanged = true;
      set((s) => {
        const liveTabIdx = findTabIndexByKey(s.openTabs, targetKey);
        if (liveTabIdx >= 0) {
          const tab = s.openTabs[liveTabIdx];
          unchanged = tab.docRevision === savedRevision;
          if (!unchanged) return s;
          if (!docChanged && !tab.dirty) return s;
          const openTabs = s.openTabs.slice();
          openTabs[liveTabIdx] = docChanged ? { ...tab, document: savedDoc, dirty: false } : { ...tab, dirty: false };
          return syncActiveTab(openTabs, s.activeAssetPath, s.docRevision);
        }
        const liveLinked = s.linkedDocs[targetKey];
        if (liveLinked) {
          unchanged = liveLinked.docRevision === savedRevision;
          if (!unchanged) return s;
          if (!docChanged && !liveLinked.dirty) return s;
          return {
            linkedDocs: {
              ...s.linkedDocs,
              [targetKey]: docChanged ? { ...liveLinked, document: savedDoc, dirty: false } : { ...liveLinked, dirty: false },
            },
          };
        }
        return s;
      });
      if (unchanged && keysReindexed) {
        for (const listener of animKeysReindexedListeners) listener(targetKey);
      }
      return { ok: true, path: savedPath, warnings, unchanged };
    } catch (err) {
      return { ok: false, path: savedPath, warnings: [], unchanged: false, error: errMsg(err) };
    }
  };

  return {
    rpcConnected: false, workspace: null, assetTree: [], treeLoading: false, linkedDocs: {},
    openTabs: [], activeAssetPath: null, activeKind: null, document: null, dirty: false, docRevision: 0,
    undoStack: [], redoStack: [], canUndo: false, canRedo: false, statusMessage: null, historyNonce: 0,
    viewport: { ...DEFAULT_VIEWPORT }, liveLink: { ...DEFAULT_LIVELINK },
    timelineSchema: { ...DEFAULT_TIMELINE_SCHEMA },
    contentRefs: null,
    cachedSchemas: initialSchemaCache.schemas,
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

    refreshContentRefs: async () => {
      try {
        const contentRefs = await assetsApi.getContentRefs();
        set({ contentRefs });
      } catch {
        // Ignore catalog load failure so editing remains non-blocking.
      }
    },

    refreshTimelineSchema: async () => {
      await Promise.all([get().loadTimelineSchema(), get().refreshContentRefs()]);
    },

    refreshTree: async () => {
      set({ treeLoading: true });
      void get().refreshContentRefs();
      try { set({ assetTree: await assetsApi.listTree(), treeLoading: false }); }
      catch (err) { set({ treeLoading: false, statusMessage: errMsg(err) }); }
    },

    getDocumentEntry: (path) => {
      const key = canonicalDocKey(path);
      if (!key) return null;
      const s = get();
      const tabIdx = findTabIndexByKey(s.openTabs, key);
      if (tabIdx >= 0) return s.openTabs[tabIdx];
      return s.linkedDocs[key] ?? null;
    },

    promoteLinkedDocToBackgroundTab: (path, opts) => {
      const key = canonicalDocKey(path);
      if (!key) return false;
      let promoted = false;
      set((s) => {
        if (findTabIndexByKey(s.openTabs, key) >= 0) return s;
        const curLinked = s.linkedDocs[key];
        if (!curLinked || curLinked.document === null) return s;
        const nextLinked = { ...s.linkedDocs };
        delete nextLinked[key];
        const bgTab: OpenDocumentTab = {
          path: curLinked.path,
          kind: curLinked.kind,
          document: curLinked.document,
          dirty: curLinked.dirty,
          docRevision: curLinked.docRevision,
          undoStack: [],
          redoStack: [],
        };
        promoted = true;
        return {
          ...syncActiveTab([...s.openTabs, bgTab], s.activeAssetPath, s.docRevision),
          linkedDocs: nextLinked,
          statusMessage: opts?.silent ? s.statusMessage : `已保留未保存的 ${basenameOf(curLinked.path)} 至标签栏`,
        };
      });
      return promoted;
    },

    ensureDocumentLoaded: async (path) => {
      const key = canonicalDocKey(path);
      if (!key) return null;
      const s0 = get();
      const existingTabIdx = findTabIndexByKey(s0.openTabs, key);
      if (existingTabIdx >= 0) return s0.openTabs[existingTabIdx];
      const existingLinked = s0.linkedDocs[key];
      if (existingLinked && existingLinked.document !== null) return existingLinked;

      const kind = inferAssetKind(path);
      if (!kind) return null;
      const relPath = findTreePathByKey(s0.assetTree, key) ?? normalizeRelativeAssetPath(path);
      const loadRecord = loadDocumentDeduplicated(key, relPath, kind);

      try {
        const loaded = await loadRecord.promise;
        // Ignore stale read if this path was deleted or renamed while in flight.
        if (getDocKeyEpoch(key) !== loadRecord.epoch) return null;
        let resolved: SharedDocumentEntry | null = null;
        set((s) => {
          if (getDocKeyEpoch(key) !== loadRecord.epoch) return s;
          // Invariant: never duplicate a document already opened in openTabs.
          const liveTabIdx = findTabIndexByKey(s.openTabs, key);
          if (liveTabIdx >= 0) {
            resolved = s.openTabs[liveTabIdx];
            if (key in s.linkedDocs) {
              const nextLinked = { ...s.linkedDocs };
              delete nextLinked[key];
              return { linkedDocs: nextLinked };
            }
            return s;
          }
          const curLinked = s.linkedDocs[key];
          if (curLinked && curLinked.document !== null) {
            resolved = curLinked;
            return s;
          }
          const entry: LinkedDocumentEntry = {
            path: loaded.path, kind: loaded.kind, document: loaded.document, dirty: false, docRevision: 1,
          };
          resolved = entry;
          return { linkedDocs: { ...s.linkedDocs, [key]: entry } };
        });
        return resolved;
      } catch (err) {
        if (getDocKeyEpoch(key) !== loadRecord.epoch) return null;
        const errorText = errMsg(err);
        let failedEntry: LinkedDocumentEntry | null = null;
        set((s) => {
          if (getDocKeyEpoch(key) !== loadRecord.epoch) return s;
          if (findTabIndexByKey(s.openTabs, key) >= 0) return s;
          const curLinked = s.linkedDocs[key];
          if (curLinked && curLinked.document !== null) return s;
          failedEntry = {
            path: relPath, kind, document: null, dirty: false, docRevision: curLinked?.docRevision ?? 0, loadError: errorText,
          };
          return { linkedDocs: { ...s.linkedDocs, [key]: failedEntry } };
        });
        return failedEntry;
      }
    },

    openAsset: async (path) => {
      const kind = inferAssetKind(path);
      if (!kind) { set({ statusMessage: `不支持的文件类型: ${path}` }); return; }
      const key = canonicalDocKey(path);
      if (!key) return;
      // Already open in a tab: activate directly without discarding edits or undo history
      const existingIdx = findTabIndexByKey(get().openTabs, key);
      if (existingIdx >= 0) {
        get().switchTab(get().openTabs[existingIdx].path);
        return;
      }
      // Already loaded in linkedDocs: promote into openTabs preserving in-memory edits, dirty flag, and revision
      const linked = get().linkedDocs[key];
      if (linked && linked.document !== null) {
        set((s) => {
          const liveIdx = findTabIndexByKey(s.openTabs, key);
          if (liveIdx >= 0) {
            return { ...syncActiveTab(s.openTabs, s.openTabs[liveIdx].path, s.docRevision), statusMessage: null };
          }
          const curLinked = s.linkedDocs[key];
          if (!curLinked || curLinked.document === null) return s;
          const nextLinked = { ...s.linkedDocs };
          delete nextLinked[key];
          const promotedTab: OpenDocumentTab = {
            path: curLinked.path,
            kind: curLinked.kind,
            document: curLinked.document,
            dirty: curLinked.dirty,
            docRevision: curLinked.docRevision,
            undoStack: [],
            redoStack: [],
          };
          return {
            ...syncActiveTab([...s.openTabs, promotedTab], promotedTab.path, s.docRevision),
            linkedDocs: nextLinked,
            statusMessage: null,
          };
        });
        return;
      }

      const relPath = findTreePathByKey(get().assetTree, key) ?? normalizeRelativeAssetPath(path);
      const loadRecord = loadDocumentDeduplicated(key, relPath, kind);
      try {
        const loaded = await loadRecord.promise;
        if (getDocKeyEpoch(key) !== loadRecord.epoch) return;
        set((s) => {
          if (getDocKeyEpoch(key) !== loadRecord.epoch) return s;
          const liveIdx = findTabIndexByKey(s.openTabs, key);
          if (liveIdx >= 0) {
            return { ...syncActiveTab(s.openTabs, s.openTabs[liveIdx].path, s.docRevision), statusMessage: null };
          }
          const curLinked = s.linkedDocs[key];
          let nextLinked = s.linkedDocs;
          if (key in s.linkedDocs) {
            nextLinked = { ...s.linkedDocs };
            delete nextLinked[key];
          }
          // If linkedDocs acquired dirty in-memory edits while reading disk, preserve them on promotion.
          const newTab: OpenDocumentTab = curLinked && curLinked.document !== null
            ? {
              path: curLinked.path,
              kind: curLinked.kind,
              document: curLinked.document,
              dirty: curLinked.dirty,
              docRevision: curLinked.docRevision,
              undoStack: [],
              redoStack: [],
            }
            : {
              path: loaded.path, kind: loaded.kind, document: loaded.document, dirty: false, docRevision: 1, undoStack: [], redoStack: [],
            };
          return { ...syncActiveTab([...s.openTabs, newTab], newTab.path, s.docRevision), linkedDocs: nextLinked, statusMessage: null };
        });
      } catch (err) {
        if (getDocKeyEpoch(key) !== loadRecord.epoch) return;
        set({ statusMessage: `打开失败: ${errMsg(err)}` });
      }
    },

    switchTab: (path) => {
      const key = canonicalDocKey(path);
      set((s) => {
        const idx = findTabIndexByKey(s.openTabs, key);
        if (idx < 0) return s;
        const targetPath = s.openTabs[idx].path;
        if (s.activeAssetPath === targetPath) return s;
        return { ...syncActiveTab(s.openTabs, targetPath, s.docRevision), statusMessage: null };
      });
    },

    closeTab: (path, opts) => {
      const { openTabs, linkedDocs, activeAssetPath, docRevision } = get();
      const key = canonicalDocKey(path);
      const idx = findTabIndexByKey(openTabs, key);
      if (idx < 0) return false;
      const target = openTabs[idx];
      const nextTabsRaw = openTabs.filter((_, i) => i !== idx);
      const orphanDirtyAnims = getOrphanDirtyLinkedAnimEntries([target], nextTabsRaw, linkedDocs);

      if (!opts?.force && (target.dirty || orphanDirtyAnims.length > 0)) {
        const animNames = orphanDirtyAnims.map((a) => basenameOf(a.path)).join('、');
        const promptMsg = target.dirty && orphanDirtyAnims.length > 0
          ? `「${basenameOf(target.path)}」及其关联动画（${animNames}）有未保存更改，确定放弃更改并关闭该标签页吗？`
          : target.dirty
            ? `「${basenameOf(target.path)}」有未保存更改，确定关闭该标签页吗？`
            : `「${basenameOf(target.path)}」关联的动画（${animNames}）有未保存更改，确定放弃这些修改并关闭该标签页吗？`;
        if (!window.confirm(promptMsg)) return false;
      }

      const discardedKeys = new Set<string>();
      if (target.dirty || opts?.force) discardedKeys.add(key);
      for (const a of orphanDirtyAnims) discardedKeys.add(a.key);

      let nextLinked = linkedDocs;
      if (discardedKeys.size > 0) {
        let linkedChanged = false;
        const copy = { ...linkedDocs };
        for (const k of discardedKeys) {
          invalidateDocKey(k);
          if (k in copy) {
            delete copy[k];
            linkedChanged = true;
          }
        }
        if (linkedChanged) nextLinked = copy;
      }

      // Demote a clean closed .anim tab back into linkedDocs if any remaining open .timeline tab still references it.
      if (!opts?.force && !target.dirty && target.kind === 'anim' && isAnimReferencedByAnyOpenTimeline(key, nextTabsRaw)) {
        nextLinked = {
          ...nextLinked,
          [key]: {
            path: target.path,
            kind: target.kind,
            document: target.document,
            dirty: false,
            docRevision: target.docRevision,
          },
        };
      }

      const nextTabs = pruneHistoryForKeys(nextTabsRaw, discardedKeys);
      const nextActive = activeAssetPath && canonicalDocKey(activeAssetPath) === key
        ? (nextTabs[idx]?.path ?? nextTabs[idx - 1]?.path ?? null)
        : activeAssetPath;
      set({ ...syncActiveTab(nextTabs, nextActive, docRevision + 1), linkedDocs: nextLinked });
      return true;
    },

    closeOtherTabs: (keepPath) => {
      const { openTabs, linkedDocs, docRevision } = get();
      const keepKey = canonicalDocKey(keepPath);
      const keepIdx = findTabIndexByKey(openTabs, keepKey);
      if (keepIdx < 0) return;
      const keep = openTabs[keepIdx];
      const closingTabs = openTabs.filter((_, i) => i !== keepIdx);
      const dirtyOthers = closingTabs.filter((t) => t.dirty);
      const orphanDirtyAnims = getOrphanDirtyLinkedAnimEntries(closingTabs, [keep], linkedDocs);

      if (dirtyOthers.length > 0 || orphanDirtyAnims.length > 0) {
        const parts: string[] = [];
        if (dirtyOthers.length > 0) parts.push(`${dirtyOthers.length} 个其他标签页`);
        if (orphanDirtyAnims.length > 0) parts.push(`${orphanDirtyAnims.length} 个关联动画`);
        if (!window.confirm(`有 ${parts.join('和 ')}存在未保存更改，确定放弃更改并关闭它们吗？`)) return;
      }

      const discardedKeys = new Set<string>();
      for (const t of dirtyOthers) discardedKeys.add(canonicalDocKey(t.path));
      for (const a of orphanDirtyAnims) discardedKeys.add(a.key);

      let nextLinked = linkedDocs;
      if (discardedKeys.size > 0) {
        let linkedChanged = false;
        const copy = { ...linkedDocs };
        for (const k of discardedKeys) {
          invalidateDocKey(k);
          if (k in copy) {
            delete copy[k];
            linkedChanged = true;
          }
        }
        if (linkedChanged) nextLinked = copy;
      }

      for (const t of closingTabs) {
        if (t.dirty || t.kind !== 'anim') continue;
        const tk = canonicalDocKey(t.path);
        if (tk && isAnimReferencedByAnyOpenTimeline(tk, [keep])) {
          nextLinked = {
            ...nextLinked,
            [tk]: {
              path: t.path,
              kind: t.kind,
              document: t.document,
              dirty: false,
              docRevision: t.docRevision,
            },
          };
        }
      }

      const [nextKeep] = pruneHistoryForKeys([keep], discardedKeys);
      set({ ...syncActiveTab([nextKeep], nextKeep.path, docRevision + 1), linkedDocs: nextLinked });
    },

    saveDocumentByPath: async (path) => {
      const key = canonicalDocKey(path);
      if (!key) return false;
      const res = await saveDocumentByKeyInternal(key);
      if (!res.ok) {
        set({ statusMessage: `保存失败 (${res.path}): ${res.error ?? '未知错误'}` });
        return false;
      }
      const warnSuffix = res.warnings.length > 0 ? `（${res.warnings.length} 条兼容性告警）` : '';
      set({
        statusMessage: res.unchanged
          ? `已保存 ${res.path}${warnSuffix}`
          : `已保存 ${res.path}${warnSuffix}（存在更新修改尚未保存）`,
      });
      return true;
    },

    saveAsset: async () => {
      if (!flushBeforeSave()) {
        set({ statusMessage: '保存已中止：存在未修正的扩展 JSON 语法错误' });
        return false;
      }
      const { activeAssetPath: savedPath, activeKind, document } = get();
      if (!savedPath || !document) return false;

      const mainKey = canonicalDocKey(savedPath);
      const mainRes = await saveDocumentByKeyInternal(mainKey);
      if (!mainRes.ok) {
        set({ statusMessage: `保存失败 (${basenameOf(mainRes.path)}): ${mainRes.error ?? '保存失败'}` });
        return false;
      }

      const linkedResults: SaveSingleResult[] = [];
      if (activeKind === 'timeline') {
        const animRefs = collectTimelineAnimRefs(document as TimelineData);
        for (const ref of animRefs) {
          const animKey = canonicalDocKey(ref);
          if (!animKey || animKey === mainKey) continue;
          const entry = get().getDocumentEntry(ref);
          if (entry && entry.kind === 'anim' && entry.document !== null && entry.dirty) {
            linkedResults.push(await saveDocumentByKeyInternal(animKey));
          }
        }
      }

      const failedLinked = linkedResults.filter((r) => !r.ok);
      if (failedLinked.length > 0) {
        const succeededNames = [
          basenameOf(mainRes.path),
          ...linkedResults.filter((r) => r.ok).map((r) => basenameOf(r.path)),
        ];
        const failedDetails = failedLinked.map((f) => `${basenameOf(f.path)} (${f.error ?? '保存失败'})`).join('、');
        set({ statusMessage: `部分保存失败：已保存 ${succeededNames.join('、')}；失败 ${failedDetails}` });
        return false;
      }

      const warnSuffix = mainRes.warnings.length > 0 ? `（${mainRes.warnings.length} 条兼容性告警）` : '';
      const linkedSuffix = linkedResults.length > 0 ? ` 及 ${linkedResults.length} 个关联 .anim` : '';
      const anyUpdatedDuringSave = !mainRes.unchanged || linkedResults.some((r) => !r.unchanged);
      set({
        statusMessage: anyUpdatedDuringSave
          ? `已保存 ${mainRes.path}${linkedSuffix}${warnSuffix}（存在更新修改尚未保存）`
          : `已保存 ${mainRes.path}${linkedSuffix}${warnSuffix}`,
      });
      return true;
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
        const key = canonicalDocKey(path);
        invalidateDocKey(key);
        set((s) => {
          const idx = findTabIndexByKey(s.openTabs, key);
          const remainingRaw = idx >= 0 ? s.openTabs.filter((_, i) => i !== idx) : s.openTabs;
          const pruneSet = new Set<string>(key ? [key] : []);
          const nextTabs = pruneHistoryForKeys(remainingRaw, pruneSet);
          let linkedDocs = s.linkedDocs;
          if (key && key in s.linkedDocs) {
            const copy = { ...s.linkedDocs };
            delete copy[key];
            linkedDocs = copy;
          }
          const nextActive = idx >= 0 && s.activeAssetPath && canonicalDocKey(s.activeAssetPath) === key
            ? (nextTabs[idx]?.path ?? nextTabs[idx - 1]?.path ?? null)
            : s.activeAssetPath;
          return { ...syncActiveTab(nextTabs, nextActive, idx >= 0 ? s.docRevision + 1 : s.docRevision), linkedDocs };
        });
        await get().refreshTree();
      } catch (err) { set({ statusMessage: `删除失败: ${errMsg(err)}` }); }
    },

    renameAsset: async (oldPath, newPath) => {
      try {
        const res = await assetsApi.renameFile(oldPath, newPath);
        const finalPath = res?.newPath || res?.path || newPath;
        const nextKind = inferAssetKind(finalPath);
        const oldKey = canonicalDocKey(oldPath);
        const newKey = canonicalDocKey(finalPath);
        const canonicalNewRef = finalPath ? `Assets/${normalizeRelativeAssetPath(finalPath)}` : '';
        invalidateDocKey(oldKey);
        if (newKey && newKey !== oldKey) invalidateDocKey(newKey);
        set((s) => {
          const oldTabIdx = findTabIndexByKey(s.openTabs, oldKey);
          const oldLinked = oldKey in s.linkedDocs ? s.linkedDocs[oldKey] : undefined;
          const isAnimRename = (nextKind ?? (oldTabIdx >= 0 ? s.openTabs[oldTabIdx].kind : oldLinked?.kind)) === 'anim';
          const remapStack = (stack: DocumentHistoryEntry[]) => (
            stack.map((e) => (e.targetKey === oldKey ? { ...e, targetKey: newKey, targetPath: finalPath } : e))
          );
          const rewriteTrackClips = (tracks: TimelineData['tracks']): { nextTracks: TimelineData['tracks']; changed: boolean } => {
            let changed = false;
            const nextTracks = (tracks ?? []).map((tr) => {
              if (tr.kind !== 'animation') return tr;
              let trackChanged = false;
              const nextClips = (tr.clips ?? []).map((clip) => {
                if (canonicalDocKey(clip.clip ?? '') !== oldKey) return clip;
                trackChanged = true;
                return { ...clip, clip: canonicalNewRef };
              });
              if (!trackChanged) return tr;
              changed = true;
              return { ...tr, clips: nextClips };
            });
            return { nextTracks, changed };
          };
          const openTabs = s.openTabs.map((t, i) => {
            if (i === oldTabIdx) {
              return {
                ...t,
                path: finalPath,
                kind: nextKind ?? t.kind,
                undoStack: remapStack(t.undoStack),
                redoStack: remapStack(t.redoStack),
              };
            }
            if (isAnimRename && t.kind === 'timeline' && t.document && oldKey && newKey && oldKey !== newKey) {
              const tlDoc = t.document as TimelineData;
              const globalRes = rewriteTrackClips(tlDoc.tracks ?? []);
              let inputsChanged = false;
              const nextInputs = (tlDoc.inputs ?? []).map((inp) => {
                const inpRes = rewriteTrackClips(inp.tracks ?? []);
                if (!inpRes.changed) return inp;
                inputsChanged = true;
                return { ...inp, tracks: inpRes.nextTracks };
              });
              const refsUpdated = globalRes.changed || inputsChanged;
              const hasRemappedHistory = t.undoStack.some((e) => e.targetKey === oldKey) || t.redoStack.some((e) => e.targetKey === oldKey);
              if (refsUpdated || hasRemappedHistory) {
                const nextRev = refsUpdated ? t.docRevision + 1 : t.docRevision;
                const tabKey = canonicalDocKey(t.path);
                let nextUndo = hasRemappedHistory ? remapStack(t.undoStack) : t.undoStack;
                let nextRedo = hasRemappedHistory ? remapStack(t.redoStack) : t.redoStack;
                if (refsUpdated) {
                  nextUndo = rebaseMatchingHistoryTop(nextUndo, tabKey, t.docRevision, nextRev);
                  nextRedo = rebaseMatchingHistoryTop(nextRedo, tabKey, t.docRevision, nextRev);
                }
                return {
                  ...t,
                  document: refsUpdated ? ({ ...tlDoc, tracks: globalRes.nextTracks, inputs: nextInputs } satisfies TimelineData) : tlDoc,
                  dirty: t.dirty || refsUpdated,
                  docRevision: nextRev,
                  undoStack: nextUndo,
                  redoStack: nextRedo,
                };
              }
              return t;
            }
            const nextUndo = t.undoStack.filter((e) => e.targetKey !== oldKey);
            const nextRedo = t.redoStack.filter((e) => e.targetKey !== oldKey);
            if (nextUndo.length === t.undoStack.length && nextRedo.length === t.redoStack.length) return t;
            return { ...t, undoStack: nextUndo, redoStack: nextRedo };
          });
          let linkedDocs = s.linkedDocs;
          if (oldLinked || (oldTabIdx >= 0 && newKey in s.linkedDocs)) {
            const copy = { ...s.linkedDocs };
            delete copy[oldKey];
            if (oldTabIdx >= 0) {
              if (newKey) delete copy[newKey];
            } else if (oldLinked && newKey) {
              // 保留已加载（尤其是未保存）的内联文档并迁移至新路径键，避免重命名丢失编辑。
              copy[newKey] = { ...oldLinked, path: finalPath, kind: nextKind ?? oldLinked.kind };
            }
            linkedDocs = copy;
          }
          const nextActive = s.activeAssetPath && canonicalDocKey(s.activeAssetPath) === oldKey ? finalPath : s.activeAssetPath;
          return { ...syncActiveTab(openTabs, nextActive, s.docRevision), linkedDocs };
        });
        await get().refreshTree();
      } catch (err) { set({ statusMessage: `重命名失败: ${errMsg(err)}` }); }
    },

    updateDocument: applyMutation,
    mutateDocument: applyMutation,
    updateDocumentByPath,

    undo: () => {
      const { activeAssetPath } = get();
      if (!activeAssetPath) return;
      const activeKey = canonicalDocKey(activeAssetPath);
      set((s) => {
        const activeIdx = findTabIndexByKey(s.openTabs, activeKey);
        if (activeIdx < 0) return s;
        const activeTab = s.openTabs[activeIdx];
        if (activeTab.undoStack.length === 0) return s;

        const entry = activeTab.undoStack[activeTab.undoStack.length - 1];
        const remainingUndo = activeTab.undoStack.slice(0, -1);
        const openTabs = s.openTabs.slice();
        let linkedDocs = s.linkedDocs;
        const targetTabIdx = findTabIndexByKey(openTabs, entry.targetKey);
        const linkedTarget = targetTabIdx < 0 ? s.linkedDocs[entry.targetKey] : undefined;

        if (targetTabIdx < 0 && (!linkedTarget || linkedTarget.document === null)) {
          openTabs[activeIdx] = { ...activeTab, undoStack: remainingUndo };
          return {
            ...syncActiveTab(openTabs, activeTab.path, s.docRevision),
            statusMessage: `目标文档「${basenameOf(entry.targetPath)}」已不存在，已跳过失效撤销`,
          };
        }

        const currentRev = targetTabIdx >= 0 ? openTabs[targetTabIdx].docRevision : linkedTarget!.docRevision;
        if (currentRev !== entry.expectedRevision) {
          openTabs[activeIdx] = { ...activeTab, undoStack: remainingUndo };
          return {
            ...syncActiveTab(openTabs, activeTab.path, s.docRevision),
            statusMessage: '该关联动画已在其他标签页修改，已跳过冲突撤销',
          };
        }

        const currentDoc = targetTabIdx >= 0 ? openTabs[targetTabIdx].document : linkedTarget!.document!;
        const currentPath = targetTabIdx >= 0 ? openTabs[targetTabIdx].path : linkedTarget!.path;
        const nextRev = currentRev + 1;
        const rebasedUndo = rebaseMatchingHistoryTop(remainingUndo, entry.targetKey, entry.previousRevision, nextRev);
        const inverseEntry: DocumentHistoryEntry = {
          targetKey: entry.targetKey,
          targetPath: currentPath,
          snapshot: currentDoc,
          previousRevision: currentRev,
          expectedRevision: nextRev,
        };
        const nextRedo = [...activeTab.redoStack.slice(-(MAX_UNDO - 1)), inverseEntry];

        if (targetTabIdx >= 0) {
          const targetTab = openTabs[targetTabIdx];
          if (targetTabIdx === activeIdx) {
            openTabs[activeIdx] = {
              ...targetTab,
              document: entry.snapshot,
              dirty: true,
              docRevision: nextRev,
              undoStack: rebasedUndo,
              redoStack: nextRedo,
            };
          } else {
            openTabs[targetTabIdx] = {
              ...targetTab,
              document: entry.snapshot,
              dirty: true,
              docRevision: nextRev,
            };
            openTabs[activeIdx] = {
              ...activeTab,
              undoStack: rebasedUndo,
              redoStack: nextRedo,
            };
          }
        } else {
          linkedDocs = {
            ...s.linkedDocs,
            [entry.targetKey]: {
              ...linkedTarget!,
              document: entry.snapshot,
              dirty: true,
              docRevision: nextRev,
            },
          };
          openTabs[activeIdx] = {
            ...activeTab,
            undoStack: rebasedUndo,
            redoStack: nextRedo,
          };
        }

        return {
          ...syncActiveTab(openTabs, activeTab.path, s.docRevision),
          linkedDocs,
          historyNonce: s.historyNonce + 1,
          statusMessage: null,
        };
      });
    },

    redo: () => {
      const { activeAssetPath } = get();
      if (!activeAssetPath) return;
      const activeKey = canonicalDocKey(activeAssetPath);
      set((s) => {
        const activeIdx = findTabIndexByKey(s.openTabs, activeKey);
        if (activeIdx < 0) return s;
        const activeTab = s.openTabs[activeIdx];
        if (activeTab.redoStack.length === 0) return s;

        const entry = activeTab.redoStack[activeTab.redoStack.length - 1];
        const remainingRedo = activeTab.redoStack.slice(0, -1);
        const openTabs = s.openTabs.slice();
        let linkedDocs = s.linkedDocs;
        const targetTabIdx = findTabIndexByKey(openTabs, entry.targetKey);
        const linkedTarget = targetTabIdx < 0 ? s.linkedDocs[entry.targetKey] : undefined;

        if (targetTabIdx < 0 && (!linkedTarget || linkedTarget.document === null)) {
          openTabs[activeIdx] = { ...activeTab, redoStack: remainingRedo };
          return {
            ...syncActiveTab(openTabs, activeTab.path, s.docRevision),
            statusMessage: `目标文档「${basenameOf(entry.targetPath)}」已不存在，已跳过失效重做`,
          };
        }

        const currentRev = targetTabIdx >= 0 ? openTabs[targetTabIdx].docRevision : linkedTarget!.docRevision;
        if (currentRev !== entry.expectedRevision) {
          openTabs[activeIdx] = { ...activeTab, redoStack: remainingRedo };
          return {
            ...syncActiveTab(openTabs, activeTab.path, s.docRevision),
            statusMessage: '该关联动画已在其他标签页修改，已跳过冲突重做',
          };
        }

        const currentDoc = targetTabIdx >= 0 ? openTabs[targetTabIdx].document : linkedTarget!.document!;
        const currentPath = targetTabIdx >= 0 ? openTabs[targetTabIdx].path : linkedTarget!.path;
        const nextRev = currentRev + 1;
        const rebasedRedo = rebaseMatchingHistoryTop(remainingRedo, entry.targetKey, entry.previousRevision, nextRev);
        const inverseEntry: DocumentHistoryEntry = {
          targetKey: entry.targetKey,
          targetPath: currentPath,
          snapshot: currentDoc,
          previousRevision: currentRev,
          expectedRevision: nextRev,
        };
        const nextUndo = [...activeTab.undoStack.slice(-(MAX_UNDO - 1)), inverseEntry];

        if (targetTabIdx >= 0) {
          const targetTab = openTabs[targetTabIdx];
          if (targetTabIdx === activeIdx) {
            openTabs[activeIdx] = {
              ...targetTab,
              document: entry.snapshot,
              dirty: true,
              docRevision: nextRev,
              redoStack: rebasedRedo,
              undoStack: nextUndo,
            };
          } else {
            openTabs[targetTabIdx] = {
              ...targetTab,
              document: entry.snapshot,
              dirty: true,
              docRevision: nextRev,
            };
            openTabs[activeIdx] = {
              ...activeTab,
              redoStack: rebasedRedo,
              undoStack: nextUndo,
            };
          }
        } else {
          linkedDocs = {
            ...s.linkedDocs,
            [entry.targetKey]: {
              ...linkedTarget!,
              document: entry.snapshot,
              dirty: true,
              docRevision: nextRev,
            },
          };
          openTabs[activeIdx] = {
            ...activeTab,
            redoStack: rebasedRedo,
            undoStack: nextUndo,
          };
        }

        return {
          ...syncActiveTab(openTabs, activeTab.path, s.docRevision),
          linkedDocs,
          historyNonce: s.historyNonce + 1,
          statusMessage: null,
        };
      });
    },

    setViewport: (patch) => set((s) => ({ viewport: { ...s.viewport, ...patch } })),
    resetViewport: () => set((s) => ({ viewport: { ...s.viewport, zoom: 4, panX: 0, panY: 0 } })),

    applyLiveLinkSnapshot: (snap) => set((s) => {
      const animTargets = snap.targets.filter((t) => t.kind === 'animation_runtime');
      const syncAnimTarget = animTargets.some((t) => t.id === s.liveLink.syncAnimTarget)
        ? s.liveLink.syncAnimTarget : (animTargets[0]?.id ?? s.liveLink.syncAnimTarget);
      let cachedSchemas = s.cachedSchemas;
      if (snap.schemas.length > 0) {
        cachedSchemas = snap.schemas;
        saveCachedSchemasToStorage(snap.schemas, Date.now());
      }
      return {
        liveLink: {
          ...s.liveLink, connectionState: snap.state, hello: snap.hello, schemas: snap.schemas,
          targets: snap.targets, lastError: snap.lastError, syncAnimTarget,
          activePreview: snap.preview !== undefined ? snap.preview : (snap.state === 'connected' ? s.liveLink.activePreview : null),
        },
        cachedSchemas,
      };
    }),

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
    setTimelineInputMapping: (inputId, targetId) =>
      set((s) => {
        const next = { ...s.liveLink.timelineInputMappings };
        if (targetId) next[inputId] = targetId;
        else delete next[inputId];
        return { liveLink: { ...s.liveLink, timelineInputMappings: next } };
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
