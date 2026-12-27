import { create } from 'zustand';
import { canonicalDocKey, useEditorStore } from '../../store/editorStore';
import type {
  AnimationClipData, KnownValueType, PropertyClipData, TimelineAnimationClipData, TimelineAnimationTrackData, TimelineData,
  TimelineEventNodeData, TimelineHostSchema, TimelinePolymorphicNodeSchema, TimelinePropertyTrackData, TimelineSlotData,
  TimelineTrackData, TimelineWindowNodeData,
} from '../../types/assets';
import { deleteKeyframes } from '../animation/animationEval';
import {
  basenameOf, cloneJsonValue, computeTimelineDuration, createAnimationClip, createEventNode, createPropertyClip, createWindowNode,
  getNodeTypeId, makeInlineClipKey, normalizeAssetPath, normalizeWrapMode, partitionCompatibleNodes, roundTime, snapTime,
  toCanonicalAssetPath, type TimelineSelection,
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
  expandedInlineClips: Record<string, string>;
  expandedInlineCurves: Record<string, true>;
  inlineActiveChannels: Record<string, string>;
  hostByFile: Record<string, string>;
  pendingNodeCreate: PendingNodeCreateRequest | null;
  clipboard: TimelineClipboardEntry | null;
  setSelection: (sel: TimelineSelection) => void;
  validateSelection: (doc: TimelineData | null, clearItemSelection?: boolean) => void;
  reconcileExpandedInline: (doc: TimelineData | null) => void;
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
  setInlineClipExpanded: (clipKey: string, expanded: boolean, animPath?: string) => void;
  collapseInlineClip: (clipKey: string) => void;
  toggleInlineCurveExpanded: (curveKey: string) => void;
  setInlineActiveChannel: (curveKey: string, channel: string) => void;
  pruneInlineAfterClipDelete: (slotIdx: number, trackIdx: number, deletedItemIdx: number) => void;
  pruneInlineAfterTrackDelete: (slotIdx: number, deletedTrackIdx: number) => void;
  pruneInlineAfterSlotDelete: (deletedSlotIdx: number) => void;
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

function parseInlineClipKey(clipKey: string): { slotIdx: number; trackIdx: number; itemIdx: number } | null {
  const parts = clipKey.split(':');
  if (parts.length !== 3) return null;
  const slotIdx = Number(parts[0]);
  const trackIdx = Number(parts[1]);
  const itemIdx = Number(parts[2]);
  if (!Number.isInteger(slotIdx) || !Number.isInteger(trackIdx) || !Number.isInteger(itemIdx)) return null;
  return { slotIdx, trackIdx, itemIdx };
}

function remapInlineMaps(
  state: Pick<TimelineModuleState, 'expandedInlineClips' | 'expandedInlineCurves' | 'inlineActiveChannels'>,
  remapClipKey: (parsed: { slotIdx: number; trackIdx: number; itemIdx: number }) => string | null,
): Pick<TimelineModuleState, 'expandedInlineClips' | 'expandedInlineCurves' | 'inlineActiveChannels'> {
  const expandedInlineClips: Record<string, string> = {};
  for (const [ck, animKey] of Object.entries(state.expandedInlineClips)) {
    const p = parseInlineClipKey(ck);
    const nextKey = p ? remapClipKey(p) : null;
    if (nextKey) expandedInlineClips[nextKey] = animKey;
  }
  const remapCurveKey = (curveKey: string): string | null => {
    const sep = curveKey.indexOf('::');
    if (sep < 0) return null;
    const p = parseInlineClipKey(curveKey.slice(0, sep));
    const nextClipKey = p ? remapClipKey(p) : null;
    return nextClipKey ? `${nextClipKey}${curveKey.slice(sep)}` : null;
  };
  const expandedInlineCurves: Record<string, true> = {};
  for (const k of Object.keys(state.expandedInlineCurves)) {
    const nk = remapCurveKey(k);
    if (nk) expandedInlineCurves[nk] = true;
  }
  const inlineActiveChannels: Record<string, string> = {};
  for (const [k, v] of Object.entries(state.inlineActiveChannels)) {
    const nk = remapCurveKey(k);
    if (nk) inlineActiveChannels[nk] = v;
  }
  return { expandedInlineClips, expandedInlineCurves, inlineActiveChannels };
}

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
  if (sel.kind === 'window') return track.kind === 'window' && sel.itemIdx >= 0 && sel.itemIdx < (track.windows?.length ?? 0);
  if (sel.kind === 'inlineAnimTrack' || sel.kind === 'inlineAnimKeys') {
    if (track.kind !== 'animation') return false;
    const clip = track.clips?.[sel.itemIdx];
    if (!clip) return false;
    const clipAnimKey = canonicalDocKey(clip.clip ?? '');
    if (!clipAnimKey || clipAnimKey !== canonicalDocKey(sel.animPath)) return false;
    const entry = useEditorStore.getState().getDocumentEntry(sel.animPath);
    if (!entry || entry.kind !== 'anim' || !entry.document) return false;
    const animDoc = entry.document as AnimationClipData;
    const animTracks = animDoc.tracks ?? [];
    if (sel.kind === 'inlineAnimTrack') {
      return sel.animTrackIdx >= 0 && sel.animTrackIdx < animTracks.length;
    }
    if (sel.selectedKeys.length === 0) return false;
    return sel.selectedKeys.every((r) => (
      r.trackIndex >= 0
      && r.trackIndex < animTracks.length
      && r.keyIndex >= 0
      && r.keyIndex < (animTracks[r.trackIndex]?.curve?.keys?.length ?? 0)
    ));
  }
  return false;
}

function isItemSelection(sel: TimelineSelection): boolean {
  return sel.kind === 'propertyClip'
    || sel.kind === 'animationClip'
    || sel.kind === 'event'
    || sel.kind === 'window'
    || sel.kind === 'inlineAnimTrack'
    || sel.kind === 'inlineAnimKeys';
}

export const useTimelineStore = create<TimelineModuleState>((set, get) => ({
  selection: { kind: 'timeline' }, currentTime: 0, playing: false, speed: 1,
  snapEnabled: true, snapStep: 0.05, pxPerSec: 160, scrollX: 0, liveSyncNonce: 0,
  collapsedSlots: {}, animDurations: {},
  expandedInlineClips: {}, expandedInlineCurves: {}, inlineActiveChannels: {},
  hostByFile: initialHostByFile, pendingNodeCreate: null, clipboard: null,
  setSelection: (selection) => set({ selection }),
  validateSelection: (doc, clearItemSelection = false) => set((s) => {
    if (clearItemSelection && isItemSelection(s.selection)) return { selection: { kind: 'timeline' } };
    if (isSelectionValidForDoc(s.selection, doc)) return s;
    // Fallback inline selection to parent animationClip if the clip itself still exists.
    if (s.selection.kind === 'inlineAnimTrack' || s.selection.kind === 'inlineAnimKeys') {
      const parentClipSel: TimelineSelection = {
        kind: 'animationClip',
        slotIdx: s.selection.slotIdx,
        trackIdx: s.selection.trackIdx,
        itemIdx: s.selection.itemIdx,
      };
      if (isSelectionValidForDoc(parentClipSel, doc)) return { selection: parentClipSel };
    }
    return { selection: { kind: 'timeline' } };
  }),
  reconcileExpandedInline: (doc) => set((s) => {
    const clipEntries = Object.entries(s.expandedInlineClips);
    if (clipEntries.length === 0 && Object.keys(s.expandedInlineCurves).length === 0) return s;
    const ed = useEditorStore.getState();
    let changed = false;
    const nextClips: Record<string, string> = {};
    const validPropsByClip = new Map<string, Set<string>>();

    for (const [ck, expectedAnimKey] of clipEntries) {
      const p = parseInlineClipKey(ck);
      const tr = p ? doc?.slots?.[p.slotIdx]?.tracks?.[p.trackIdx] : undefined;
      const clip = p && tr?.kind === 'animation' ? tr.clips?.[p.itemIdx] : undefined;
      const liveAnimKey = clip ? canonicalDocKey(clip.clip ?? '') : '';
      if (!liveAnimKey || (expectedAnimKey && liveAnimKey !== expectedAnimKey)) {
        changed = true;
        continue;
      }
      nextClips[ck] = liveAnimKey;
      const entry = ed.getDocumentEntry(clip!.clip);
      if (entry?.kind === 'anim' && entry.document) {
        const animDoc = entry.document as AnimationClipData;
        validPropsByClip.set(ck, new Set((animDoc.tracks ?? []).map((t) => t.property)));
      }
    }

    const nextCurves: Record<string, true> = {};
    for (const curveKey of Object.keys(s.expandedInlineCurves)) {
      const sep = curveKey.indexOf('::');
      const ck = sep >= 0 ? curveKey.slice(0, sep) : '';
      const prop = sep >= 0 ? curveKey.slice(sep + 2) : '';
      if (!ck || !(ck in nextClips)) {
        changed = true;
        continue;
      }
      const validProps = validPropsByClip.get(ck);
      if (validProps && !validProps.has(prop)) {
        changed = true;
        continue;
      }
      nextCurves[curveKey] = true;
    }

    const nextChannels: Record<string, string> = {};
    for (const [curveKey, ch] of Object.entries(s.inlineActiveChannels)) {
      const sep = curveKey.indexOf('::');
      const ck = sep >= 0 ? curveKey.slice(0, sep) : '';
      const prop = sep >= 0 ? curveKey.slice(sep + 2) : '';
      if (!ck || !(ck in nextClips)) {
        changed = true;
        continue;
      }
      const validProps = validPropsByClip.get(ck);
      if (validProps && !validProps.has(prop)) {
        changed = true;
        continue;
      }
      nextChannels[curveKey] = ch;
    }

    if (!changed) return s;
    return {
      expandedInlineClips: nextClips,
      expandedInlineCurves: nextCurves,
      inlineActiveChannels: nextChannels,
    };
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
  setInlineClipExpanded: (clipKey, expanded, animPath) => {
    if (!expanded) {
      get().collapseInlineClip(clipKey);
      return;
    }
    const animKey = canonicalDocKey(animPath ?? '');
    set((s) => (s.expandedInlineClips[clipKey] === animKey && clipKey in s.expandedInlineClips
      ? s
      : { expandedInlineClips: { ...s.expandedInlineClips, [clipKey]: animKey } }));
  },
  collapseInlineClip: (clipKey) => set((s) => {
    if (!(clipKey in s.expandedInlineClips)) return s;
    const nextClips = { ...s.expandedInlineClips };
    delete nextClips[clipKey];
    const prefix = `${clipKey}::`;
    let curvesChanged = false;
    const nextCurves = { ...s.expandedInlineCurves };
    for (const k of Object.keys(nextCurves)) {
      if (k.startsWith(prefix)) {
        delete nextCurves[k];
        curvesChanged = true;
      }
    }
    let nextSel = s.selection;
    if (
      (s.selection.kind === 'inlineAnimTrack' || s.selection.kind === 'inlineAnimKeys')
      && makeInlineClipKey(s.selection.slotIdx, s.selection.trackIdx, s.selection.itemIdx) === clipKey
    ) {
      nextSel = {
        kind: 'animationClip',
        slotIdx: s.selection.slotIdx,
        trackIdx: s.selection.trackIdx,
        itemIdx: s.selection.itemIdx,
      };
    }
    return {
      expandedInlineClips: nextClips,
      ...(curvesChanged ? { expandedInlineCurves: nextCurves } : {}),
      selection: nextSel,
    };
  }),
  toggleInlineCurveExpanded: (curveKey) => set((s) => {
    if (s.expandedInlineCurves[curveKey]) {
      const next = { ...s.expandedInlineCurves };
      delete next[curveKey];
      return { expandedInlineCurves: next };
    }
    return { expandedInlineCurves: { ...s.expandedInlineCurves, [curveKey]: true } };
  }),
  setInlineActiveChannel: (curveKey, channel) => set((s) => (
    s.inlineActiveChannels[curveKey] === channel ? s : { inlineActiveChannels: { ...s.inlineActiveChannels, [curveKey]: channel } }
  )),
  pruneInlineAfterClipDelete: (slotIdx, trackIdx, deletedItemIdx) => set((s) => remapInlineMaps(s, (p) => {
    if (p.slotIdx !== slotIdx || p.trackIdx !== trackIdx) return makeInlineClipKey(p.slotIdx, p.trackIdx, p.itemIdx);
    if (p.itemIdx === deletedItemIdx) return null;
    return makeInlineClipKey(p.slotIdx, p.trackIdx, p.itemIdx > deletedItemIdx ? p.itemIdx - 1 : p.itemIdx);
  })),
  pruneInlineAfterTrackDelete: (slotIdx, deletedTrackIdx) => set((s) => remapInlineMaps(s, (p) => {
    if (p.slotIdx !== slotIdx) return makeInlineClipKey(p.slotIdx, p.trackIdx, p.itemIdx);
    if (p.trackIdx === deletedTrackIdx) return null;
    return makeInlineClipKey(p.slotIdx, p.trackIdx > deletedTrackIdx ? p.trackIdx - 1 : p.trackIdx, p.itemIdx);
  })),
  pruneInlineAfterSlotDelete: (deletedSlotIdx) => set((s) => remapInlineMaps(s, (p) => {
    if (p.slotIdx === deletedSlotIdx) return null;
    return makeInlineClipKey(p.slotIdx > deletedSlotIdx ? p.slotIdx - 1 : p.slotIdx, p.trackIdx, p.itemIdx);
  })),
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
  resetForDocument: () => set({
    selection: { kind: 'timeline' }, currentTime: 0, playing: false, scrollX: 0, pendingNodeCreate: null,
    expandedInlineClips: {}, expandedInlineCurves: {}, inlineActiveChannels: {},
  }),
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

/** Mutate an inline-expanded .anim document and explicitly attribute its undo history to the active .timeline tab. */
export function mutateInlineAnimDoc(
  animPath: string,
  updater: (prev: AnimationClipData) => AnimationClipData,
  opts?: { recordUndo?: boolean; ownerTabKey?: string },
): boolean {
  const ed = useEditorStore.getState();
  const ownerTabKey = opts?.ownerTabKey
    ?? (ed.activeKind === 'timeline' && ed.activeAssetPath ? canonicalDocKey(ed.activeAssetPath) : undefined);
  if (!ownerTabKey) return false;
  return ed.updateDocumentByPath<AnimationClipData>(animPath, updater, {
    recordUndo: opts?.recordUndo,
    ownerTabKey,
  });
}

/** Promote any dirty linked-only .anim whose last reference across all open .timeline tabs was just removed. */
export function preserveOrphanDirtyLinkedAnims(candidatePaths: readonly string[]): void {
  const candidateKeys = new Set<string>();
  for (const p of candidatePaths) {
    const k = canonicalDocKey(p ?? '');
    if (k) candidateKeys.add(k);
  }
  if (candidateKeys.size === 0) return;

  const ed = useEditorStore.getState();
  const stillReferenced = new Set<string>();
  for (const tab of ed.openTabs) {
    if (tab.kind !== 'timeline' || !tab.document) continue;
    const tlDoc = tab.document as TimelineData;
    for (const slot of tlDoc.slots ?? []) {
      for (const tr of slot.tracks ?? []) {
        if (tr.kind !== 'animation') continue;
        for (const c of tr.clips ?? []) {
          const k = canonicalDocKey(c.clip ?? '');
          if (k) stillReferenced.add(k);
        }
      }
    }
  }

  const promotedNames: string[] = [];
  for (const k of candidateKeys) {
    if (stillReferenced.has(k)) continue;
    const linked = useEditorStore.getState().linkedDocs[k];
    if (!linked || linked.kind !== 'anim' || linked.document === null || !linked.dirty) continue;
    if (useEditorStore.getState().promoteLinkedDocToBackgroundTab(linked.path, { silent: true })) {
      promotedNames.push(basenameOf(linked.path));
    }
  }
  if (promotedNames.length > 0) {
    useEditorStore.getState().setStatus(`已保留未保存的 ${promotedNames.join('、')} 至标签栏`);
  }
}

/** Delete an animation sub-track across all shared inline clips, remapping selection and pruning curve state. */
export function deleteInlineAnimTrack(animPath: string, animTrackIdx: number): boolean {
  const targetAnimKey = canonicalDocKey(animPath);
  if (!targetAnimKey) return false;
  const prevSel = useTimelineStore.getState().selection;
  const entry = useEditorStore.getState().getDocumentEntry(animPath);
  const animDoc = entry?.kind === 'anim' ? (entry.document as AnimationClipData | null) : null;
  if (!animDoc || animTrackIdx < 0 || animTrackIdx >= (animDoc.tracks?.length ?? 0)) return false;

  const deletedProp = animDoc.tracks[animTrackIdx]?.property ?? '';
  const ok = mutateInlineAnimDoc(animPath, (prev) => ({
    ...prev,
    tracks: (prev.tracks ?? []).filter((_, i) => i !== animTrackIdx),
  }));
  if (!ok) return false;

  // Remap any inline selection referencing the same .anim document across all clip instances.
  if (prevSel.kind === 'inlineAnimTrack' && canonicalDocKey(prevSel.animPath) === targetAnimKey) {
    if (prevSel.animTrackIdx === animTrackIdx) {
      useTimelineStore.getState().setSelection({
        kind: 'animationClip', slotIdx: prevSel.slotIdx, trackIdx: prevSel.trackIdx, itemIdx: prevSel.itemIdx,
      });
    } else if (prevSel.animTrackIdx > animTrackIdx) {
      useTimelineStore.getState().setSelection({ ...prevSel, animTrackIdx: prevSel.animTrackIdx - 1 });
    } else {
      useTimelineStore.getState().setSelection(prevSel);
    }
  } else if (prevSel.kind === 'inlineAnimKeys' && canonicalDocKey(prevSel.animPath) === targetAnimKey) {
    const nextKeys = prevSel.selectedKeys
      .filter((r) => r.trackIndex !== animTrackIdx)
      .map((r) => (r.trackIndex > animTrackIdx ? { ...r, trackIndex: r.trackIndex - 1 } : r));
    if (nextKeys.length > 0) {
      useTimelineStore.getState().setSelection({ ...prevSel, selectedKeys: nextKeys });
    } else {
      useTimelineStore.getState().setSelection({
        kind: 'animationClip', slotIdx: prevSel.slotIdx, trackIdx: prevSel.trackIdx, itemIdx: prevSel.itemIdx,
      });
    }
  }

  // Prune expanded curve entries targeting the deleted property for all clips referencing this .anim.
  if (deletedProp) {
    useTimelineStore.setState((s) => {
      let changed = false;
      const nextCurves = { ...s.expandedInlineCurves };
      const nextChannels = { ...s.inlineActiveChannels };
      for (const [ck, clipAnimKey] of Object.entries(s.expandedInlineClips)) {
        if (clipAnimKey !== targetAnimKey) continue;
        const curveKey = `${ck}::${deletedProp}`;
        if (curveKey in nextCurves) {
          delete nextCurves[curveKey];
          changed = true;
        }
        if (curveKey in nextChannels) {
          delete nextChannels[curveKey];
          changed = true;
        }
      }
      return changed ? { expandedInlineCurves: nextCurves, inlineActiveChannels: nextChannels } : s;
    });
  }
  return true;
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

  const removedAnimPath = kind === 'animationClip' && track.kind === 'animation'
    ? ((track.clips?.[itemIdx]?.clip ?? '').trim())
    : '';

  mutateTrack(slotIdx, trackIdx, (tr) => {
    if (kind === 'propertyClip' && tr.kind === 'property' && tr.clips) return { ...tr, clips: { ...tr.clips, items: tr.clips.items.filter((_, i) => i !== itemIdx) } };
    if (kind === 'animationClip' && tr.kind === 'animation') return { ...tr, clips: (tr.clips ?? []).filter((_, i) => i !== itemIdx) };
    if (kind === 'event' && tr.kind === 'event') return { ...tr, events: (tr.events ?? []).filter((_, i) => i !== itemIdx) };
    if (kind === 'window' && tr.kind === 'window') return { ...tr, windows: (tr.windows ?? []).filter((_, i) => i !== itemIdx) };
    return tr;
  });
  if (kind === 'animationClip') {
    useTimelineStore.getState().pruneInlineAfterClipDelete(slotIdx, trackIdx, itemIdx);
    if (removedAnimPath) preserveOrphanDirtyLinkedAnims([removedAnimPath]);
  }
  useTimelineStore.getState().setSelection({ kind: 'track', slotIdx, trackIdx });
  return true;
}

export function deleteSelectedItem(): boolean {
  const sel = useTimelineStore.getState().selection;
  if (sel.kind === 'inlineAnimKeys') {
    if (sel.selectedKeys.length === 0) return false;
    const ok = mutateInlineAnimDoc(sel.animPath, (prev) => deleteKeyframes(prev, sel.selectedKeys));
    if (!ok) return false;
    const primaryTrackIdx = sel.selectedKeys[0]?.trackIndex;
    const entry = useEditorStore.getState().getDocumentEntry(sel.animPath);
    const animDoc = entry?.document as AnimationClipData | null | undefined;
    if (animDoc && primaryTrackIdx !== undefined && animDoc.tracks?.[primaryTrackIdx]) {
      useTimelineStore.getState().setSelection({
        kind: 'inlineAnimTrack',
        slotIdx: sel.slotIdx,
        trackIdx: sel.trackIdx,
        itemIdx: sel.itemIdx,
        animPath: sel.animPath,
        animTrackIdx: primaryTrackIdx,
      });
    } else {
      useTimelineStore.getState().setSelection({
        kind: 'animationClip',
        slotIdx: sel.slotIdx,
        trackIdx: sel.trackIdx,
        itemIdx: sel.itemIdx,
      });
    }
    return true;
  }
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
  if (sel.kind === 'inlineAnimTrack' || sel.kind === 'inlineAnimKeys') return false;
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

// Clear item-level selection on Undo / Redo to prevent index-shift mis-deletion, and reconcile inline state on edits.
useEditorStore.subscribe((state, prev) => {
  if (state.activeKind !== 'timeline') return;
  const tlDoc = (state.document as TimelineData | null) ?? null;
  if (state.historyNonce !== prev.historyNonce) {
    useTimelineStore.getState().validateSelection(tlDoc, true);
    useTimelineStore.getState().reconcileExpandedInline(tlDoc);
  } else if (state.document !== prev.document || state.linkedDocs !== prev.linkedDocs || state.openTabs !== prev.openTabs) {
    useTimelineStore.getState().validateSelection(tlDoc, false);
    useTimelineStore.getState().reconcileExpandedInline(tlDoc);
  }
});
