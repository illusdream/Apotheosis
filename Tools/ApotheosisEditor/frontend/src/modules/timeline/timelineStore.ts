import { create } from 'zustand';
import { useEditorStore } from '../../store/editorStore';
import type {
  KnownValueType, PropertyClipData, TimelineAnimationClipData, TimelineAnimationTrackData, TimelineData,
  TimelineEventNodeData, TimelineHostSchema, TimelinePolymorphicNodeSchema, TimelinePropertyTrackData, TimelineSlotData,
  TimelineTrackData, TimelineWindowNodeData,
} from '../../types/assets';
import {
  cloneJsonValue, computeTimelineDuration, createAnimationClip, createEventNode, createPropertyClip, createWindowNode,
  getNodeTypeId, normalizeAssetPath, normalizeWrapMode, partitionCompatibleNodes, roundTime, snapTime, toCanonicalAssetPath,
  type TimelineSelection,
} from './timelineTypes';

export const TIMELINE_HOST_STORAGE_KEY = 'apotheosis.v2.timelineHostByFile';

export const TIMELINE_FPS = 60;
export const TIMELINE_FRAME_SEC = 1 / TIMELINE_FPS;
export const MIN_TIMELINE_ZOOM_PX = 10;
export const MAX_TIMELINE_ZOOM_PX = 4200;

export interface PendingNodeCreateRequest {
  kind: 'event' | 'window';
  slotIdx: number;
  trackIdx: number;
  time: number;
  source: 'sequencer' | 'detail';
}

export type TimelineClipboardEntry =
  | { kind: 'propertyClip'; sourceDocPath: string | null; sourceSlotIdx: number; sourceTrackRef: TimelineTrackData; valueType: KnownValueType; item: PropertyClipData }
  | { kind: 'animationClip'; sourceDocPath: string | null; sourceSlotIdx: number; sourceTrackRef: TimelineTrackData; item: TimelineAnimationClipData }
  | { kind: 'event'; sourceDocPath: string | null; sourceSlotIdx: number; sourceTrackRef: TimelineTrackData; item: TimelineEventNodeData }
  | { kind: 'window'; sourceDocPath: string | null; sourceSlotIdx: number; sourceTrackRef: TimelineTrackData; item: TimelineWindowNodeData };

interface TimelineModuleState {
  selection: TimelineSelection; currentTime: number; playing: boolean; speed: number;
  snapEnabled: boolean; snapStep: number; pxPerSec: number; scrollX: number; liveSyncNonce: number;
  collapsedSlots: Record<string, boolean>; animDurations: Record<string, number>;
  hostByFile: Record<string, string>;
  pendingNodeCreate: PendingNodeCreateRequest | null;
  clipboard: TimelineClipboardEntry | null;
  setSelection: (sel: TimelineSelection) => void;
  validateSelection: (doc: TimelineData | null, clearItemSelection?: boolean) => void;
  setClipboard: (entry: TimelineClipboardEntry | null) => void;
  setCurrentTime: (t: number) => void;
  stepFrame: (deltaFrames: number) => void;
  resetToStart: () => void;
  setPlaying: (playing: boolean) => void;
  togglePlaying: () => void;
  setSpeed: (speed: number) => void;
  setSnapEnabled: (enabled: boolean) => void;
  setSnapStep: (step: number) => void;
  setPxPerSec: (px: number) => void;
  setScrollX: (x: number) => void;
  setView: (pxPerSec: number, scrollX: number) => void;
  toggleSlotCollapsed: (slotId: string) => void;
  setSlotCollapsed: (slotId: string, collapsed: boolean) => void;
  setAnimDuration: (clipPath: string, duration: number) => void;
  setHostForFile: (assetPath: string | null | undefined, hostFullTypeName: string | null) => void;
  setPendingNodeCreate: (req: PendingNodeCreateRequest | null) => void;
  resetForDocument: () => void;
}

const clampZoom = (px: number) => Math.max(MIN_TIMELINE_ZOOM_PX, Math.min(MAX_TIMELINE_ZOOM_PX, Number.isFinite(px) ? px : 160));
const clampScroll = (x: number) => (Number.isFinite(x) ? Math.max(0, x) : 0);

function loadHostByFileFromStorage(): Record<string, string> {
  try {
    if (typeof window === 'undefined' || !window.localStorage) return {};
    const raw = window.localStorage.getItem(TIMELINE_HOST_STORAGE_KEY);
    if (!raw) return {};
    const parsed = JSON.parse(raw) as unknown;
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return {};
    const out: Record<string, string> = {};
    for (const [k, v] of Object.entries(parsed as Record<string, unknown>)) {
      const normKey = normalizeAssetPath(k);
      if (normKey && typeof v === 'string' && v.trim()) out[normKey] = v.trim();
    }
    return out;
  } catch {
    return {};
  }
}

function saveHostByFileToStorage(map: Record<string, string>): void {
  try {
    if (typeof window === 'undefined' || !window.localStorage) return;
    window.localStorage.setItem(TIMELINE_HOST_STORAGE_KEY, JSON.stringify(map));
  } catch {
    // Ignore storage quota or restricted storage access.
  }
}

const initialHostByFile = loadHostByFileFromStorage();

function isSelectionValidForDoc(sel: TimelineSelection, doc: TimelineData | null): boolean {
  if (sel.kind === 'timeline') return true;
  if (!doc) return false;
  const slot = doc.slots?.[sel.slotIdx];
  if (!slot) return false;
  if (sel.kind === 'slot') return true;
  const track = slot.tracks?.[sel.trackIdx];
  if (!track) return false;
  if (sel.kind === 'track') return true;
  if (sel.kind === 'propertyClip') return track.kind === 'property' && sel.itemIdx >= 0 && sel.itemIdx < (track.clips?.items?.length ?? 0);
  if (sel.kind === 'animationClip') return track.kind === 'animation' && sel.itemIdx >= 0 && sel.itemIdx < (track.clips?.length ?? 0);
  if (sel.kind === 'event') return track.kind === 'event' && sel.itemIdx >= 0 && sel.itemIdx < (track.events?.length ?? 0);
  return track.kind === 'window' && sel.itemIdx >= 0 && sel.itemIdx < (track.windows?.length ?? 0);
}

function isItemSelection(sel: TimelineSelection): boolean {
  return sel.kind === 'propertyClip' || sel.kind === 'animationClip' || sel.kind === 'event' || sel.kind === 'window';
}

export const useTimelineStore = create<TimelineModuleState>((set, get) => ({
  selection: { kind: 'timeline' }, currentTime: 0, playing: false, speed: 1,
  snapEnabled: true, snapStep: 0.05, pxPerSec: 160, scrollX: 0, liveSyncNonce: 0,
  collapsedSlots: {}, animDurations: {}, hostByFile: initialHostByFile, pendingNodeCreate: null, clipboard: null,
  setSelection: (selection) => set({ selection }),
  validateSelection: (doc, clearItemSelection = false) => set((s) => {
    if (clearItemSelection && isItemSelection(s.selection)) return { selection: { kind: 'timeline' } };
    return isSelectionValidForDoc(s.selection, doc) ? s : { selection: { kind: 'timeline' } };
  }),
  setClipboard: (clipboard) => set({ clipboard }),
  setCurrentTime: (t) => set({ currentTime: Number.isFinite(t) ? Math.max(0, t) : 0 }),
  stepFrame: (deltaFrames) => {
    if (!deltaFrames) return;
    const st = get();
    const rawFrame = st.currentTime * TIMELINE_FPS;
    const nearest = Math.round(rawFrame);
    const onGrid = Math.abs(rawFrame - nearest) < 0.05;
    const targetFrame = onGrid
      ? nearest + deltaFrames
      : (deltaFrames > 0 ? Math.ceil(rawFrame) + deltaFrames - 1 : Math.floor(rawFrame) + deltaFrames + 1);
    set({ currentTime: roundTime(Math.max(0, targetFrame / TIMELINE_FPS)), playing: false, liveSyncNonce: st.liveSyncNonce + 1 });
  },
  resetToStart: () => set((s) => ({ currentTime: 0, playing: false, liveSyncNonce: s.liveSyncNonce + 1 })),
  setPlaying: (playing) => {
    const st = get();
    let nextTime = st.currentTime;
    if (playing) {
      const ed = useEditorStore.getState();
      const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
      if (doc && normalizeWrapMode(doc.wrap) === 'Clamp') {
        const dur = Math.max(TIMELINE_FRAME_SEC, doc.duration > 0 ? doc.duration : computeTimelineDuration(doc));
        if (nextTime >= dur - 1e-4) nextTime = 0;
      }
    }
    set({ playing, currentTime: nextTime });
  },
  togglePlaying: () => get().setPlaying(!get().playing),
  setSpeed: (speed) => set({ speed }),
  setSnapEnabled: (snapEnabled) => set({ snapEnabled }),
  setSnapStep: (snapStep) => set({ snapStep }),
  setPxPerSec: (px) => set({ pxPerSec: clampZoom(px) }),
  setScrollX: (x) => set({ scrollX: clampScroll(x) }),
  setView: (pxPerSec, scrollX) => set({ pxPerSec: clampZoom(pxPerSec), scrollX: clampScroll(scrollX) }),
  toggleSlotCollapsed: (slotId) => set((s) => ({ collapsedSlots: { ...s.collapsedSlots, [slotId]: !s.collapsedSlots[slotId] } })),
  setSlotCollapsed: (slotId, collapsed) => set((s) => (
    Boolean(s.collapsedSlots[slotId]) === collapsed ? s : { collapsedSlots: { ...s.collapsedSlots, [slotId]: collapsed } }
  )),
  setAnimDuration: (clipPath, duration) => {
    const key = toCanonicalAssetPath(clipPath);
    if (!key) return;
    set((s) => (s.animDurations[key] === duration ? s : { animDurations: { ...s.animDurations, [key]: duration } }));
  },
  setHostForFile: (assetPath, hostFullTypeName) => {
    const key = normalizeAssetPath(assetPath ?? '');
    if (!key) return;
    const cleanHost = (hostFullTypeName ?? '').trim();
    set((s) => {
      const prev = s.hostByFile[key] ?? '';
      if (prev === cleanHost) return s;
      const next = { ...s.hostByFile };
      if (cleanHost) next[key] = cleanHost;
      else delete next[key];
      saveHostByFileToStorage(next);
      return { hostByFile: next };
    });
  },
  setPendingNodeCreate: (pendingNodeCreate) => set({ pendingNodeCreate }),
  resetForDocument: () => set({ selection: { kind: 'timeline' }, currentTime: 0, playing: false, scrollX: 0, pendingNodeCreate: null }),
}));

/** Resolve the active host schema for the given file path without clearing unmatched persisted IDs. */
export function resolveActiveHostForFile(
  hostByFile: Readonly<Record<string, string>>,
  assetPath: string | null | undefined,
  hosts: readonly TimelineHostSchema[] | null | undefined,
): TimelineHostSchema | null {
  const key = normalizeAssetPath(assetPath ?? '');
  if (!key || !hosts || hosts.length === 0) return null;
  const hostFullName = hostByFile[key];
  if (!hostFullName) return null;
  return hosts.find((h) => h.fullTypeName === hostFullName) ?? null;
}

export function updateTimelineDoc(updater: (prev: TimelineData) => TimelineData, recordUndo = true): void {
  const s = useEditorStore.getState();
  if (s.activeKind === 'timeline' && s.document) s.updateDocument<TimelineData>(updater, { recordUndo });
}

export function mutateSlot(slotIdx: number, updater: (slot: TimelineSlotData) => TimelineSlotData, recordUndo = true): void {
  updateTimelineDoc((doc) => {
    const slots = doc.slots ?? [];
    if (slotIdx < 0 || slotIdx >= slots.length) return doc;
    const next = slots.slice();
    next[slotIdx] = updater(slots[slotIdx]);
    return { ...doc, slots: next };
  }, recordUndo);
}

export function mutateTrack<T extends TimelineTrackData = TimelineTrackData>(
  slotIdx: number, trackIdx: number, updater: (track: T) => T, recordUndo = true,
): void {
  mutateSlot(slotIdx, (slot) => {
    const tracks = slot.tracks ?? [];
    if (trackIdx < 0 || trackIdx >= tracks.length) return slot;
    const next = tracks.slice();
    next[trackIdx] = updater(tracks[trackIdx] as T);
    return { ...slot, tracks: next };
  }, recordUndo);
}

export function mutatePolymorphicNodeIfMatched<T extends TimelineEventNodeData | TimelineWindowNodeData>(
  expectedDocPath: string | null,
  kind: 'event' | 'window',
  slotIdx: number,
  trackIdx: number,
  itemIdx: number,
  expectedTypeId: string,
  updater: (current: T) => T,
  recordUndo = true,
): boolean {
  const ed = useEditorStore.getState();
  if (ed.activeKind !== 'timeline' || !ed.document || ed.activeAssetPath !== expectedDocPath) return false;
  const doc = ed.document as TimelineData;
  const track = doc.slots?.[slotIdx]?.tracks?.[trackIdx];
  if (!track || track.kind !== kind) return false;
  const list = track.kind === 'event' ? (track.events ?? []) : (track.windows ?? []);
  const current = list[itemIdx];
  if (!current || getNodeTypeId(current) !== expectedTypeId) return false;

  mutateTrack(slotIdx, trackIdx, (tr) => {
    if (kind === 'event' && tr.kind === 'event') {
      const items = (tr.events ?? []).slice();
      const target = items[itemIdx];
      if (!target || getNodeTypeId(target) !== expectedTypeId) return tr;
      items[itemIdx] = updater(target as T) as TimelineEventNodeData;
      return { ...tr, events: items };
    }
    if (kind === 'window' && tr.kind === 'window') {
      const items = (tr.windows ?? []).slice();
      const target = items[itemIdx];
      if (!target || getNodeTypeId(target) !== expectedTypeId) return tr;
      items[itemIdx] = updater(target as T) as TimelineWindowNodeData;
      return { ...tr, windows: items };
    }
    return tr;
  }, recordUndo);
  return true;
}

export function insertPolymorphicNode(
  kind: 'event' | 'window',
  slotIdx: number,
  trackIdx: number,
  time: number,
  def: TimelinePolymorphicNodeSchema,
): void {
  const ed = useEditorStore.getState();
  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  const track = doc?.slots?.[slotIdx]?.tracks?.[trackIdx];
  if (!track || track.kind !== kind) return;

  const setSel = useTimelineStore.getState().setSelection;
  if (kind === 'event' && track.kind === 'event') {
    const itemIdx = (track.events ?? []).length;
    mutateTrack(slotIdx, trackIdx, (tr) => (tr.kind === 'event' ? { ...tr, events: [...(tr.events ?? []), createEventNode(def, time)] } : tr));
    setSel({ kind: 'event', slotIdx, trackIdx, itemIdx });
  } else if (kind === 'window' && track.kind === 'window') {
    const itemIdx = (track.windows ?? []).length;
    mutateTrack(slotIdx, trackIdx, (tr) => (tr.kind === 'window' ? { ...tr, windows: [...(tr.windows ?? []), createWindowNode(def, time)] } : tr));
    setSel({ kind: 'window', slotIdx, trackIdx, itemIdx });
  }
}

export function addAnimationClip(
  slotIdx: number,
  trackIdx: number,
  time: number,
  clipPath = '',
): boolean {
  const ed = useEditorStore.getState();
  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  if (!doc) return false;
  const slots = doc.slots ?? [];
  if (!Number.isInteger(slotIdx) || slotIdx < 0 || slotIdx >= slots.length) return false;
  const tracks = slots[slotIdx]?.tracks ?? [];
  if (!Number.isInteger(trackIdx) || trackIdx < 0 || trackIdx >= tracks.length) return false;
  const track = tracks[trackIdx];
  if (!track || track.kind !== 'animation') return false;

  const itemIdx = (track.clips ?? []).length;
  mutateTrack<TimelineAnimationTrackData>(slotIdx, trackIdx, (tr) => ({
    ...tr,
    clips: [...(tr.clips ?? []), createAnimationClip(time, 0.5, clipPath)],
  }));
  useTimelineStore.getState().setSelection({ kind: 'animationClip', slotIdx, trackIdx, itemIdx });
  return true;
}

export function addItemToTrack(
  slotIdx: number,
  trackIdx: number,
  track: TimelineTrackData,
  time: number,
  defaultAnimPath = '',
  source: 'sequencer' | 'detail' = 'sequencer',
): void {
  const setSel = useTimelineStore.getState().setSelection;
  if (track.kind === 'property') {
    const vt = track.clips?.type ?? 'float';
    const itemIdx = track.clips?.items?.length ?? 0;
    mutateTrack<TimelinePropertyTrackData>(slotIdx, trackIdx, (tr) => ({
      ...tr,
      clips: { type: tr.clips?.type ?? vt, items: [...(tr.clips?.items ?? []), createPropertyClip(time, 0.5, tr.clips?.type ?? vt)] },
    }));
    setSel({ kind: 'propertyClip', slotIdx, trackIdx, itemIdx });
    return;
  }
  if (track.kind === 'animation') {
    addAnimationClip(slotIdx, trackIdx, time, defaultAnimPath);
    return;
  }

  // Event / Window tracks require a ready compile-time schema — never emit illegal 'Event'/'Window' placeholders.
  const ed = useEditorStore.getState();
  const snap = ed.timelineSchema.snapshot;
  const kindLabel = track.kind === 'event' ? 'Event' : 'Window';
  if (!snap || snap.status !== 'ready' || !snap.schema) {
    ed.setStatus(`离线 Schema 未就绪，无法新建 ${kindLabel} 节点：请先构建主 Mod 后点击刷新 Schema`);
    return;
  }

  const defs = track.kind === 'event' ? snap.schema.events : snap.schema.windows;
  if (defs.length === 0) {
    ed.setStatus(`当前 Schema 中尚未注册任何 ${kindLabel} 类型`);
    return;
  }

  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  const slotTargetType = doc?.slots?.[slotIdx]?.targetType ?? '';
  const { compatible } = partitionCompatibleNodes(defs, slotTargetType);

  if (compatible.length === 1) {
    insertPolymorphicNode(track.kind, slotIdx, trackIdx, time, compatible[0]);
    return;
  }

  useTimelineStore.getState().setPendingNodeCreate({
    kind: track.kind,
    slotIdx,
    trackIdx,
    time,
    source,
  });
}

export function deleteTrackItem(
  kind: 'propertyClip' | 'animationClip' | 'event' | 'window',
  slotIdx: number,
  trackIdx: number,
  itemIdx: number,
  expectedItem?: unknown,
): boolean {
  const ed = useEditorStore.getState();
  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  if (!doc) return false;
  const slots = doc.slots ?? [];
  if (!Number.isInteger(slotIdx) || slotIdx < 0 || slotIdx >= slots.length) return false;
  const tracks = slots[slotIdx]?.tracks ?? [];
  if (!Number.isInteger(trackIdx) || trackIdx < 0 || trackIdx >= tracks.length) return false;
  const track = tracks[trackIdx];
  if (!track) return false;

  let list: readonly unknown[] | null = null;
  if (kind === 'propertyClip' && track.kind === 'property') list = track.clips?.items ?? null;
  else if (kind === 'animationClip' && track.kind === 'animation') list = track.clips ?? null;
  else if (kind === 'event' && track.kind === 'event') list = track.events ?? null;
  else if (kind === 'window' && track.kind === 'window') list = track.windows ?? null;

  if (!list || !Number.isInteger(itemIdx) || itemIdx < 0 || itemIdx >= list.length) return false;
  if (expectedItem !== undefined && list[itemIdx] !== expectedItem) return false;

  mutateTrack(slotIdx, trackIdx, (tr) => {
    if (kind === 'propertyClip' && tr.kind === 'property' && tr.clips) return { ...tr, clips: { ...tr.clips, items: tr.clips.items.filter((_, i) => i !== itemIdx) } };
    if (kind === 'animationClip' && tr.kind === 'animation') return { ...tr, clips: (tr.clips ?? []).filter((_, i) => i !== itemIdx) };
    if (kind === 'event' && tr.kind === 'event') return { ...tr, events: (tr.events ?? []).filter((_, i) => i !== itemIdx) };
    if (kind === 'window' && tr.kind === 'window') return { ...tr, windows: (tr.windows ?? []).filter((_, i) => i !== itemIdx) };
    return tr;
  });
  useTimelineStore.getState().setSelection({ kind: 'track', slotIdx, trackIdx });
  return true;
}

export function deleteSelectedItem(): boolean {
  const sel = useTimelineStore.getState().selection;
  if (sel.kind !== 'propertyClip' && sel.kind !== 'animationClip' && sel.kind !== 'event' && sel.kind !== 'window') return false;
  return deleteTrackItem(sel.kind, sel.slotIdx, sel.trackIdx, sel.itemIdx);
}

export function copySelectedItem(): boolean {
  const sel = useTimelineStore.getState().selection;
  if (sel.kind !== 'propertyClip' && sel.kind !== 'animationClip' && sel.kind !== 'event' && sel.kind !== 'window') return false;
  const ed = useEditorStore.getState();
  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  const track = doc?.slots?.[sel.slotIdx]?.tracks?.[sel.trackIdx];
  if (!track) return false;

  if (sel.kind === 'propertyClip' && track.kind === 'property') {
    const item = track.clips?.items?.[sel.itemIdx];
    if (!item) return false;
    useTimelineStore.getState().setClipboard({
      kind: 'propertyClip', sourceDocPath: ed.activeAssetPath, sourceSlotIdx: sel.slotIdx, sourceTrackRef: track,
      valueType: track.clips?.type ?? 'float', item: cloneJsonValue(item),
    });
    ed.setStatus('已复制属性片段');
    return true;
  }
  if (sel.kind === 'animationClip' && track.kind === 'animation') {
    const item = track.clips?.[sel.itemIdx];
    if (!item) return false;
    useTimelineStore.getState().setClipboard({
      kind: 'animationClip', sourceDocPath: ed.activeAssetPath, sourceSlotIdx: sel.slotIdx, sourceTrackRef: track,
      item: cloneJsonValue(item),
    });
    ed.setStatus('已复制动画片段');
    return true;
  }
  if (sel.kind === 'event' && track.kind === 'event') {
    const item = track.events?.[sel.itemIdx];
    if (!item) return false;
    useTimelineStore.getState().setClipboard({
      kind: 'event', sourceDocPath: ed.activeAssetPath, sourceSlotIdx: sel.slotIdx, sourceTrackRef: track,
      item: cloneJsonValue(item),
    });
    ed.setStatus('已复制事件节点');
    return true;
  }
  if (sel.kind === 'window' && track.kind === 'window') {
    const item = track.windows?.[sel.itemIdx];
    if (!item) return false;
    useTimelineStore.getState().setClipboard({
      kind: 'window', sourceDocPath: ed.activeAssetPath, sourceSlotIdx: sel.slotIdx, sourceTrackRef: track,
      item: cloneJsonValue(item),
    });
    ed.setStatus('已复制窗口节点');
    return true;
  }
  return false;
}

function isTrackCompatibleWithClipboard(track: TimelineTrackData | undefined, entry: TimelineClipboardEntry): boolean {
  if (!track) return false;
  if (entry.kind === 'propertyClip') return track.kind === 'property' && (track.clips?.type ?? 'float') === entry.valueType;
  if (entry.kind === 'animationClip') return track.kind === 'animation';
  if (entry.kind === 'event') return track.kind === 'event';
  return track.kind === 'window';
}

export function pasteClipboardAtPlayhead(): boolean {
  const tl = useTimelineStore.getState();
  const entry = tl.clipboard;
  if (!entry) return false;
  const ed = useEditorStore.getState();
  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  if (!doc) return false;

  const sel = tl.selection;
  let targetSlotIdx = -1;
  let targetTrackIdx = -1;
  if ('slotIdx' in sel && 'trackIdx' in sel && isTrackCompatibleWithClipboard(doc.slots?.[sel.slotIdx]?.tracks?.[sel.trackIdx], entry)) {
    targetSlotIdx = sel.slotIdx;
    targetTrackIdx = sel.trackIdx;
  } else if (entry.sourceDocPath === ed.activeAssetPath) {
    // Only fall back to the source track when the exact copied track object still lives in the same slot.
    const sourceTracks = doc.slots?.[entry.sourceSlotIdx]?.tracks;
    const matchedIdx = sourceTracks ? sourceTracks.indexOf(entry.sourceTrackRef) : -1;
    if (matchedIdx >= 0 && isTrackCompatibleWithClipboard(sourceTracks?.[matchedIdx], entry)) {
      targetSlotIdx = entry.sourceSlotIdx;
      targetTrackIdx = matchedIdx;
    }
  }

  if (targetSlotIdx < 0 || targetTrackIdx < 0) {
    ed.setStatus('请先选中目标轨道再粘贴');
    return false;
  }

  const slot = doc.slots?.[targetSlotIdx];
  const track = slot?.tracks?.[targetTrackIdx];
  if (!slot || !track) return false;

  const rawT = Math.max(0, tl.currentTime);
  const pasteTime = tl.snapEnabled ? snapTime(rawT, true, tl.snapStep, [], 0).time : roundTime(rawT);

  if (entry.kind === 'propertyClip' && track.kind === 'property') {
    const itemIdx = track.clips?.items?.length ?? 0;
    const cloned: PropertyClipData = { ...cloneJsonValue(entry.item), start: pasteTime };
    mutateTrack<TimelinePropertyTrackData>(targetSlotIdx, targetTrackIdx, (tr) => ({
      ...tr,
      clips: { type: tr.clips?.type ?? entry.valueType, items: [...(tr.clips?.items ?? []), cloned] },
    }));
    tl.setSlotCollapsed(slot.slotId, false);
    tl.setSelection({ kind: 'propertyClip', slotIdx: targetSlotIdx, trackIdx: targetTrackIdx, itemIdx });
    return true;
  }

  if (entry.kind === 'animationClip' && track.kind === 'animation') {
    const itemIdx = (track.clips ?? []).length;
    const cloned: TimelineAnimationClipData = { ...cloneJsonValue(entry.item), start: pasteTime };
    mutateTrack<TimelineAnimationTrackData>(targetSlotIdx, targetTrackIdx, (tr) => ({
      ...tr,
      clips: [...(tr.clips ?? []), cloned],
    }));
    tl.setSlotCollapsed(slot.slotId, false);
    tl.setSelection({ kind: 'animationClip', slotIdx: targetSlotIdx, trackIdx: targetTrackIdx, itemIdx });
    return true;
  }

  if (entry.kind === 'event' && track.kind === 'event') {
    const itemIdx = (track.events ?? []).length;
    const cloned: TimelineEventNodeData = { ...cloneJsonValue(entry.item), t: pasteTime };
    mutateTrack(targetSlotIdx, targetTrackIdx, (tr) => (tr.kind === 'event' ? { ...tr, events: [...(tr.events ?? []), cloned] } : tr));
    tl.setSlotCollapsed(slot.slotId, false);
    tl.setSelection({ kind: 'event', slotIdx: targetSlotIdx, trackIdx: targetTrackIdx, itemIdx });
    return true;
  }

  if (entry.kind === 'window' && track.kind === 'window') {
    const itemIdx = (track.windows ?? []).length;
    const rawStart = Number.isFinite(entry.item.start) ? entry.item.start : 0;
    const rawEnd = Number.isFinite(entry.item.end) ? entry.item.end : rawStart;
    const dur = Math.max(0, roundTime(rawEnd - rawStart));
    const cloned: TimelineWindowNodeData = { ...cloneJsonValue(entry.item), start: pasteTime, end: roundTime(pasteTime + dur) };
    mutateTrack(targetSlotIdx, targetTrackIdx, (tr) => (tr.kind === 'window' ? { ...tr, windows: [...(tr.windows ?? []), cloned] } : tr));
    tl.setSlotCollapsed(slot.slotId, false);
    tl.setSelection({ kind: 'window', slotIdx: targetSlotIdx, trackIdx: targetTrackIdx, itemIdx });
    return true;
  }

  return false;
}

// Clear item-level selection on Undo / Redo to prevent index-shift mis-deletion, and validate bounds on other edits.
useEditorStore.subscribe((state, prev) => {
  if (state.activeKind !== 'timeline') return;
  if (state.historyNonce !== prev.historyNonce) {
    useTimelineStore.getState().validateSelection((state.document as TimelineData | null) ?? null, true);
  } else if (state.document !== prev.document) {
    useTimelineStore.getState().validateSelection((state.document as TimelineData | null) ?? null, false);
  }
});
