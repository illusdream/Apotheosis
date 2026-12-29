import { create } from 'zustand';
import { canonicalDocKey, registerAnimKeysReindexedListener, useEditorStore } from '../../store/editorStore';
import type {
  AnimationClipData, TimelineAnimationClipData, TimelineAnimationTrackData, TimelineData,
  TimelineEventNodeData, TimelineInputData, TimelinePolymorphicNodeSchema,
  TimelineTrackData, TimelineWindowNodeData,
} from '../../types/assets';
import { deleteKeyframes, remapKeyRefsByTrackMap, reorderAnimationTracks } from '../animation/animationEval';
import { useDrawerUiStore, type CurveYRange } from '../animation/AnimationInlineCurveDrawer';
import { EDITOR_FPS, FRAME_SEC, frameToSec, secToFrame } from '../../utils/frameTime';
import { computeKeyPermutation, computeReferencePermutation, reorderArray } from '../../utils/reorder';
import {
  basenameOf, cloneJsonValue, computeTimelineDuration, createAnimationClip, createEventNode, createWindowNode,
  getNodeTypeId, getTrackAtScope, getTracksForScope, makeInlineClipKey, makePinnedTrackKey, normalizeWrapMode,
  parsePinnedTrackKey, remapInlineCurveKeyAfterInputMove, remapInlineCurveKeyAfterTrackMove, snapTime,
  toCanonicalAssetPath, type TimelineSelection, type TrackScope,
} from './timelineTypes';

export const TIMELINE_FPS = EDITOR_FPS;
export const TIMELINE_FRAME_SEC = FRAME_SEC;
export const MIN_TIMELINE_ZOOM_PX = 10;
export const MAX_TIMELINE_ZOOM_PX = 4200;
export const DEFAULT_TIMELINE_HEADER_WIDTH = 240;
export const MIN_TIMELINE_HEADER_WIDTH = 168;
export const MAX_TIMELINE_HEADER_WIDTH = 380;

export type TimelineViewFilter = 'all' | 'expandedInline' | 'pinned';

const HEADER_WIDTH_STORAGE_KEY = 'apotheosis.v2.timeline.headerWidth';
const COMPACT_MODE_STORAGE_KEY = 'apotheosis.v2.timeline.compactMode';

const clampHeaderWidth = (w: number): number => Math.max(
  MIN_TIMELINE_HEADER_WIDTH,
  Math.min(MAX_TIMELINE_HEADER_WIDTH, Math.round(Number.isFinite(w) ? w : DEFAULT_TIMELINE_HEADER_WIDTH)),
);

function loadStoredHeaderWidth(): number {
  try {
    const raw = window.localStorage.getItem(HEADER_WIDTH_STORAGE_KEY);
    if (raw !== null) {
      const parsed = Number(raw);
      if (Number.isFinite(parsed)) return clampHeaderWidth(parsed);
    }
  } catch { /* ignore */ }
  return DEFAULT_TIMELINE_HEADER_WIDTH;
}

function loadStoredCompactMode(): boolean {
  try {
    return window.localStorage.getItem(COMPACT_MODE_STORAGE_KEY) === 'true';
  } catch { /* ignore */ }
  return false;
}

export interface PendingNodeCreateRequest {
  kind: 'event' | 'window';
  scope: TrackScope;
  trackIdx: number;
  time: number;
  source: 'sequencer' | 'detail';
  anchor?: { x: number; y: number } | null;
}

export type TimelineClipboardEntry =
  | { kind: 'animationClip'; sourceDocPath: string | null; sourceInputIdx: number; sourceTrackRef: TimelineTrackData; item: TimelineAnimationClipData }
  | { kind: 'event'; sourceDocPath: string | null; sourceScope: TrackScope; sourceTrackRef: TimelineTrackData; item: TimelineEventNodeData }
  | { kind: 'window'; sourceDocPath: string | null; sourceScope: TrackScope; sourceTrackRef: TimelineTrackData; item: TimelineWindowNodeData };

interface TimelineModuleState {
  selection: TimelineSelection; currentTime: number; playing: boolean; speed: number;
  snapEnabled: boolean; snapFrames: number; pxPerSec: number; scrollX: number;
  liveSyncNonce: number; liveSyncFireEvents: boolean; liveSyncFromTime: number | null; scrubNonce: number;
  globalCollapsed: boolean;
  collapsedInputs: Record<string, boolean>;
  animDurations: Record<string, number>;
  expandedInlineClips: Record<string, string>;
  expandedInlineCurves: Record<string, true>;
  inlineActiveChannels: Record<string, string>;
  inlineCustomYRanges: Record<string, CurveYRange | null>;
  viewFilter: TimelineViewFilter;
  searchQuery: string;
  pinnedTrackKeys: Record<string, true>;
  pinnedTrackRefs: Record<string, Set<TimelineTrackData>>;
  headerWidth: number;
  compactMode: boolean;
  pendingNodeCreate: PendingNodeCreateRequest | null;
  clipboard: TimelineClipboardEntry | null;
  setSelection: (sel: TimelineSelection) => void;
  validateSelection: (doc: TimelineData | null, clearItemSelection?: boolean) => void;
  reconcileExpandedInline: (doc: TimelineData | null) => void;
  reconcilePinnedTracks: (nextDoc: TimelineData | null, prevDoc?: TimelineData | null, sameDocument?: boolean) => void;
  setClipboard: (entry: TimelineClipboardEntry | null) => void;
  setCurrentTime: (t: number) => void;
  finishPlaybackAt: (time: number) => void;
  stepFrame: (deltaFrames: number) => void;
  resetToStart: () => void;
  setPlaying: (playing: boolean) => void;
  togglePlaying: () => void;
  setSpeed: (speed: number) => void;
  setSnapEnabled: (enabled: boolean) => void;
  setSnapFrames: (frames: number) => void;
  setPxPerSec: (px: number) => void;
  setScrollX: (x: number) => void;
  setView: (pxPerSec: number, scrollX: number) => void;
  toggleGlobalCollapsed: () => void;
  setGlobalCollapsed: (collapsed: boolean) => void;
  toggleInputCollapsed: (inputId: string) => void;
  setInputCollapsed: (inputId: string, collapsed: boolean) => void;
  setAnimDuration: (clipPath: string, duration: number) => void;
  setInlineClipExpanded: (clipKey: string, expanded: boolean, animPath?: string) => void;
  collapseInlineClip: (clipKey: string) => void;
  toggleInlineCurveExpanded: (curveKey: string) => void;
  setInlineActiveChannel: (curveKey: string, channel: string) => void;
  setInlineCustomYRange: (curveKey: string, range: CurveYRange | null) => void;
  pruneInlineAfterClipDelete: (inputIdx: number, trackIdx: number, deletedItemIdx: number) => void;
  pruneInlineAfterTrackDelete: (scope: TrackScope, deletedTrackIdx: number) => void;
  pruneInlineAfterInputDelete: (deletedInputIdx: number) => void;
  remapStateAfterTrackMove: (scope: TrackScope, indexMap: readonly number[]) => void;
  remapStateAfterInputMove: (indexMap: readonly number[]) => void;
  remapInlineSelectionAfterAnimTrackMove: (inputIdx: number, trackIdx: number, itemIdx: number, trackIndexMap: readonly number[], animPath?: string) => void;
  togglePinTrack: (scope: TrackScope, trackIdx: number) => void;
  clearPinnedTracks: () => void;
  setViewFilter: (viewFilter: TimelineViewFilter) => void;
  setSearchQuery: (searchQuery: string) => void;
  setHeaderWidth: (width: number, persist?: boolean) => void;
  toggleCompactMode: () => void;
  setPendingNodeCreate: (req: PendingNodeCreateRequest | null) => void;
  resetForDocument: () => void;
}

const clampZoom = (px: number) => Math.max(MIN_TIMELINE_ZOOM_PX, Math.min(MAX_TIMELINE_ZOOM_PX, Number.isFinite(px) ? px : 160));
const clampScroll = (x: number) => (Number.isFinite(x) ? Math.max(0, x) : 0);

function parseInlineClipKey(clipKey: string): { inputIdx: number; trackIdx: number; itemIdx: number } | null {
  const parts = clipKey.split(':');
  if (parts.length !== 3) return null;
  const inputIdx = Number(parts[0]);
  const trackIdx = Number(parts[1]);
  const itemIdx = Number(parts[2]);
  if (!Number.isInteger(inputIdx) || !Number.isInteger(trackIdx) || !Number.isInteger(itemIdx)) return null;
  return { inputIdx, trackIdx, itemIdx };
}

function remapInlineMaps(
  state: Pick<TimelineModuleState, 'expandedInlineClips' | 'expandedInlineCurves' | 'inlineActiveChannels' | 'inlineCustomYRanges'>,
  remapClipKey: (parsed: { inputIdx: number; trackIdx: number; itemIdx: number }) => string | null,
): Pick<TimelineModuleState, 'expandedInlineClips' | 'expandedInlineCurves' | 'inlineActiveChannels' | 'inlineCustomYRanges'> {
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
  const inlineCustomYRanges: Record<string, CurveYRange | null> = {};
  for (const [k, v] of Object.entries(state.inlineCustomYRanges)) {
    const nk = remapCurveKey(k);
    if (nk) inlineCustomYRanges[nk] = v;
  }
  return { expandedInlineClips, expandedInlineCurves, inlineActiveChannels, inlineCustomYRanges };
}

function collectTrackLocations(doc: TimelineData | null | undefined): Map<TimelineTrackData, { scope: TrackScope; trackIdx: number }> {
  const map = new Map<TimelineTrackData, { scope: TrackScope; trackIdx: number }>();
  if (!doc) return map;
  (doc.tracks ?? []).forEach((tr, trackIdx) => { map.set(tr, { scope: 'global', trackIdx }); });
  (doc.inputs ?? []).forEach((inp, inputIdx) => {
    (inp.tracks ?? []).forEach((tr, trackIdx) => { map.set(tr, { scope: inputIdx, trackIdx }); });
  });
  return map;
}

function samePinnedKeys(a: Record<string, true>, b: Record<string, true>): boolean {
  const keysA = Object.keys(a);
  const keysB = Object.keys(b);
  if (keysA.length !== keysB.length) return false;
  for (const k of keysA) if (!(k in b)) return false;
  return true;
}

function isSelectionValidForDoc(sel: TimelineSelection, doc: TimelineData | null): boolean {
  if (sel.kind === 'timeline' || sel.kind === 'globalGroup') return true;
  if (!doc) return false;
  if (sel.kind === 'input') return Boolean(doc.inputs?.[sel.inputIdx]);
  if (sel.kind === 'track') {
    return Boolean(getTrackAtScope(doc, sel.scope, sel.trackIdx));
  }
  if (sel.kind === 'event') {
    const tr = getTrackAtScope(doc, sel.scope, sel.trackIdx);
    return tr?.kind === 'event' && sel.itemIdx >= 0 && sel.itemIdx < (tr.events?.length ?? 0);
  }
  if (sel.kind === 'window') {
    const tr = getTrackAtScope(doc, sel.scope, sel.trackIdx);
    return tr?.kind === 'window' && sel.itemIdx >= 0 && sel.itemIdx < (tr.windows?.length ?? 0);
  }
  const track = doc.inputs?.[sel.inputIdx]?.tracks?.[sel.trackIdx];
  if (!track || track.kind !== 'animation') return false;
  if (sel.kind === 'animationClip') return sel.itemIdx >= 0 && sel.itemIdx < (track.clips?.length ?? 0);
  if (sel.kind === 'inlineAnimTrack' || sel.kind === 'inlineAnimKeys') {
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
  return sel.kind === 'animationClip'
    || sel.kind === 'event'
    || sel.kind === 'window'
    || sel.kind === 'inlineAnimTrack'
    || sel.kind === 'inlineAnimKeys';
}

export const useTimelineStore = create<TimelineModuleState>((set, get) => ({
  selection: { kind: 'timeline' }, currentTime: 0, playing: false, speed: 1,
  snapEnabled: true, snapFrames: 1, pxPerSec: 160, scrollX: 0,
  liveSyncNonce: 0, liveSyncFireEvents: false, liveSyncFromTime: null, scrubNonce: 0,
  globalCollapsed: false, collapsedInputs: {}, animDurations: {},
  expandedInlineClips: {}, expandedInlineCurves: {}, inlineActiveChannels: {}, inlineCustomYRanges: {},
  viewFilter: 'all', searchQuery: '', pinnedTrackKeys: {}, pinnedTrackRefs: {},
  headerWidth: loadStoredHeaderWidth(), compactMode: loadStoredCompactMode(),
  pendingNodeCreate: null, clipboard: null,
  setSelection: (selection) => set({ selection }),
  validateSelection: (doc, clearItemSelection = false) => set((s) => {
    if (clearItemSelection && isItemSelection(s.selection)) return { selection: { kind: 'timeline' } };
    if (isSelectionValidForDoc(s.selection, doc)) return s;
    if (s.selection.kind === 'inlineAnimTrack' || s.selection.kind === 'inlineAnimKeys') {
      const parentClipSel: TimelineSelection = {
        kind: 'animationClip',
        inputIdx: s.selection.inputIdx,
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
      const tr = p ? doc?.inputs?.[p.inputIdx]?.tracks?.[p.trackIdx] : undefined;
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

    const nextYRanges: Record<string, CurveYRange | null> = {};
    for (const [curveKey, range] of Object.entries(s.inlineCustomYRanges)) {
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
      nextYRanges[curveKey] = range;
    }

    if (!changed) return s;
    return {
      expandedInlineClips: nextClips,
      expandedInlineCurves: nextCurves,
      inlineActiveChannels: nextChannels,
      inlineCustomYRanges: nextYRanges,
    };
  }),
  reconcilePinnedTracks: (nextDoc, prevDoc = null, sameDocument = true) => set((s) => {
    const keys = Object.keys(s.pinnedTrackKeys);
    if (keys.length === 0) return s;
    if (!nextDoc || !sameDocument) {
      return { pinnedTrackKeys: {}, pinnedTrackRefs: {} };
    }
    const nextLocs = collectTrackLocations(nextDoc);
    const prevLocs = collectTrackLocations(prevDoc);
    const nextKeys: Record<string, true> = {};
    const nextRefs: Record<string, Set<TimelineTrackData>> = {};
    let refsChanged = false;

    for (const oldKey of keys) {
      const refSet = s.pinnedTrackRefs[oldKey];
      // 1) Exact object-reference match: immune to index shifts on track/input add/delete and Undo/Redo.
      let matchedLoc: { scope: TrackScope; trackIdx: number } | undefined;
      if (refSet) {
        for (const ref of refSet) {
          const loc = nextLocs.get(ref);
          if (loc) {
            matchedLoc = loc;
            break;
          }
        }
      }
      if (matchedLoc) {
        const resolvedKey = makePinnedTrackKey(matchedLoc.scope, matchedLoc.trackIdx);
        nextKeys[resolvedKey] = true;
        nextRefs[resolvedKey] = refSet!;
        if (resolvedKey !== oldKey) refsChanged = true;
        continue;
      }

      // 2) In-place immutable edit of the pinned track itself: brand-new object at same scope/index with unchanged track count.
      const parsed = parsePinnedTrackKey(oldKey);
      if (parsed) {
        const candidate = getTrackAtScope(nextDoc, parsed.scope, parsed.trackIdx);
        const sameLen = prevDoc !== null
          && getTracksForScope(nextDoc, parsed.scope).length === getTracksForScope(prevDoc, parsed.scope).length;
        if (candidate && sameLen && !prevLocs.has(candidate)) {
          const mergedRefs = new Set<TimelineTrackData>(refSet ?? []);
          mergedRefs.add(candidate);
          nextKeys[oldKey] = true;
          nextRefs[oldKey] = mergedRefs;
          refsChanged = true;
          continue;
        }
      }
      refsChanged = true;
    }

    if (!refsChanged && samePinnedKeys(s.pinnedTrackKeys, nextKeys)) return s;
    return { pinnedTrackKeys: nextKeys, pinnedTrackRefs: nextRefs };
  }),
  setClipboard: (clipboard) => set({ clipboard }),
  setCurrentTime: (t) => set((s) => ({
    currentTime: Number.isFinite(t) ? Math.max(0, t) : 0,
    liveSyncFireEvents: false,
    liveSyncFromTime: null,
    scrubNonce: s.scrubNonce + 1,
  })),
  finishPlaybackAt: (time) => set({
    currentTime: frameToSec(secToFrame(time)),
    playing: false,
    liveSyncFireEvents: false,
    liveSyncFromTime: null,
  }),
  stepFrame: (deltaFrames) => {
    if (!deltaFrames) return;
    const st = get();
    const curFrame = secToFrame(st.currentTime);
    const nextFrame = Math.max(0, curFrame + Math.round(deltaFrames));
    set({
      currentTime: frameToSec(nextFrame),
      playing: false,
      liveSyncFireEvents: deltaFrames > 0,
      liveSyncFromTime: deltaFrames > 0 ? frameToSec(curFrame) : null,
      liveSyncNonce: st.liveSyncNonce + 1,
    });
  },
  resetToStart: () => set((s) => ({
    currentTime: 0,
    playing: false,
    liveSyncFireEvents: false,
    liveSyncFromTime: null,
    liveSyncNonce: s.liveSyncNonce + 1,
  })),
  setPlaying: (playing) => {
    const st = get();
    if (st.playing === playing) return;
    let nextTime = st.currentTime;
    if (playing) {
      const ed = useEditorStore.getState();
      const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
      if (doc && normalizeWrapMode(doc.wrap) === 'Clamp') {
        const docDur = typeof doc.duration === 'number' && Number.isFinite(doc.duration) && doc.duration > 0 ? doc.duration : 0;
        const durFrame = Math.max(1, secToFrame(docDur || computeTimelineDuration(doc, st.animDurations)));
        if (secToFrame(nextTime) >= durFrame) nextTime = 0;
      }
    } else {
      // Snap playhead to nearest integer frame on pause.
      nextTime = frameToSec(secToFrame(nextTime));
    }
    set({
      playing,
      currentTime: nextTime,
      liveSyncFireEvents: false,
      liveSyncFromTime: null,
      liveSyncNonce: st.liveSyncNonce + 1,
    });
  },
  togglePlaying: () => get().setPlaying(!get().playing),
  setSpeed: (speed) => set({ speed, liveSyncFireEvents: false, liveSyncFromTime: null }),
  setSnapEnabled: (snapEnabled) => set({ snapEnabled }),
  setSnapFrames: (frames) => set({ snapFrames: Number.isFinite(frames) && frames >= 1 ? Math.round(frames) : 1 }),
  setPxPerSec: (px) => set({ pxPerSec: clampZoom(px) }),
  setScrollX: (x) => set({ scrollX: clampScroll(x) }),
  setView: (pxPerSec, scrollX) => set({ pxPerSec: clampZoom(pxPerSec), scrollX: clampScroll(scrollX) }),
  toggleGlobalCollapsed: () => set((s) => ({ globalCollapsed: !s.globalCollapsed })),
  setGlobalCollapsed: (globalCollapsed) => set((s) => (s.globalCollapsed === globalCollapsed ? s : { globalCollapsed })),
  toggleInputCollapsed: (inputId) => set((s) => ({ collapsedInputs: { ...s.collapsedInputs, [inputId]: !s.collapsedInputs[inputId] } })),
  setInputCollapsed: (inputId, collapsed) => set((s) => (
    Boolean(s.collapsedInputs[inputId]) === collapsed ? s : { collapsedInputs: { ...s.collapsedInputs, [inputId]: collapsed } }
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
    let yRangesChanged = false;
    const nextYRanges = { ...s.inlineCustomYRanges };
    for (const k of Object.keys(nextYRanges)) {
      if (k.startsWith(prefix)) {
        delete nextYRanges[k];
        yRangesChanged = true;
      }
    }
    let nextSel = s.selection;
    if (
      (s.selection.kind === 'inlineAnimTrack' || s.selection.kind === 'inlineAnimKeys')
      && makeInlineClipKey(s.selection.inputIdx, s.selection.trackIdx, s.selection.itemIdx) === clipKey
    ) {
      nextSel = {
        kind: 'animationClip',
        inputIdx: s.selection.inputIdx,
        trackIdx: s.selection.trackIdx,
        itemIdx: s.selection.itemIdx,
      };
    }
    return {
      expandedInlineClips: nextClips,
      ...(curvesChanged ? { expandedInlineCurves: nextCurves } : {}),
      ...(yRangesChanged ? { inlineCustomYRanges: nextYRanges } : {}),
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
  setInlineCustomYRange: (curveKey, range) => set((s) => (
    s.inlineCustomYRanges[curveKey] === range ? s : { inlineCustomYRanges: { ...s.inlineCustomYRanges, [curveKey]: range } }
  )),
  pruneInlineAfterClipDelete: (inputIdx, trackIdx, deletedItemIdx) => set((s) => remapInlineMaps(s, (p) => {
    if (p.inputIdx !== inputIdx || p.trackIdx !== trackIdx) return makeInlineClipKey(p.inputIdx, p.trackIdx, p.itemIdx);
    if (p.itemIdx === deletedItemIdx) return null;
    return makeInlineClipKey(p.inputIdx, p.trackIdx, p.itemIdx > deletedItemIdx ? p.itemIdx - 1 : p.itemIdx);
  })),
  pruneInlineAfterTrackDelete: (scope, deletedTrackIdx) => set((s) => (
    typeof scope === 'number'
      ? remapInlineMaps(s, (p) => {
        if (p.inputIdx !== scope) return makeInlineClipKey(p.inputIdx, p.trackIdx, p.itemIdx);
        if (p.trackIdx === deletedTrackIdx) return null;
        return makeInlineClipKey(p.inputIdx, p.trackIdx > deletedTrackIdx ? p.trackIdx - 1 : p.trackIdx, p.itemIdx);
      })
      : s
  )),
  pruneInlineAfterInputDelete: (deletedInputIdx) => set((s) => remapInlineMaps(s, (p) => {
    if (p.inputIdx === deletedInputIdx) return null;
    return makeInlineClipKey(p.inputIdx > deletedInputIdx ? p.inputIdx - 1 : p.inputIdx, p.trackIdx, p.itemIdx);
  })),
  remapStateAfterTrackMove: (scope, indexMap) => {
    set((s) => {
      const mapIdx = (idx: number) => (idx >= 0 && idx < indexMap.length ? indexMap[idx] : idx);

      let nextSel = s.selection;
      if ((nextSel.kind === 'track' || nextSel.kind === 'event' || nextSel.kind === 'window') && nextSel.scope === scope) {
        const mapped = mapIdx(nextSel.trackIdx);
        if (mapped !== nextSel.trackIdx) nextSel = { ...nextSel, trackIdx: mapped };
      } else if (
        typeof scope === 'number'
        && (nextSel.kind === 'animationClip' || nextSel.kind === 'inlineAnimTrack' || nextSel.kind === 'inlineAnimKeys')
        && nextSel.inputIdx === scope
      ) {
        const mapped = mapIdx(nextSel.trackIdx);
        if (mapped !== nextSel.trackIdx) nextSel = { ...nextSel, trackIdx: mapped };
      }

      const inlinePatch = typeof scope === 'number'
        ? remapInlineMaps(s, (p) => (
          p.inputIdx === scope
            ? makeInlineClipKey(p.inputIdx, mapIdx(p.trackIdx), p.itemIdx)
            : makeInlineClipKey(p.inputIdx, p.trackIdx, p.itemIdx)
        ))
        : null;

      // Remap pinned track keys atomically alongside their object reference sets so reconcilePinnedTracks never drops them.
      let pinnedChanged = false;
      const nextPinnedKeys: Record<string, true> = {};
      const nextPinnedRefs: Record<string, Set<TimelineTrackData>> = {};
      for (const oldKey of Object.keys(s.pinnedTrackKeys)) {
        const parsed = parsePinnedTrackKey(oldKey);
        const nextKey = parsed && parsed.scope === scope ? makePinnedTrackKey(scope, mapIdx(parsed.trackIdx)) : oldKey;
        if (nextKey !== oldKey) pinnedChanged = true;
        nextPinnedKeys[nextKey] = true;
        if (s.pinnedTrackRefs[oldKey]) nextPinnedRefs[nextKey] = s.pinnedTrackRefs[oldKey];
      }

      return {
        ...(nextSel !== s.selection ? { selection: nextSel } : {}),
        ...(inlinePatch ?? {}),
        ...(pinnedChanged ? { pinnedTrackKeys: nextPinnedKeys, pinnedTrackRefs: nextPinnedRefs } : {}),
      };
    });
    if (typeof scope === 'number') {
      useDrawerUiStore.getState().remapDrawerKeys((k) => remapInlineCurveKeyAfterTrackMove(k, scope, indexMap));
    }
  },
  remapStateAfterInputMove: (indexMap) => {
    set((s) => {
      const mapIdx = (idx: number) => (idx >= 0 && idx < indexMap.length ? indexMap[idx] : idx);

      let nextSel = s.selection;
      if (nextSel.kind === 'input' || nextSel.kind === 'animationClip' || nextSel.kind === 'inlineAnimTrack' || nextSel.kind === 'inlineAnimKeys') {
        const mapped = mapIdx(nextSel.inputIdx);
        if (mapped !== nextSel.inputIdx) nextSel = { ...nextSel, inputIdx: mapped };
      } else if ((nextSel.kind === 'track' || nextSel.kind === 'event' || nextSel.kind === 'window') && typeof nextSel.scope === 'number') {
        const mapped = mapIdx(nextSel.scope);
        if (mapped !== nextSel.scope) nextSel = { ...nextSel, scope: mapped };
      }

      const inlinePatch = remapInlineMaps(s, (p) => makeInlineClipKey(mapIdx(p.inputIdx), p.trackIdx, p.itemIdx));

      let nextClipboard = s.clipboard;
      const activeDocPath = useEditorStore.getState().activeAssetPath;
      if (nextClipboard && nextClipboard.sourceDocPath === activeDocPath) {
        if (nextClipboard.kind === 'animationClip') {
          const mapped = mapIdx(nextClipboard.sourceInputIdx);
          if (mapped !== nextClipboard.sourceInputIdx) nextClipboard = { ...nextClipboard, sourceInputIdx: mapped };
        } else if (typeof nextClipboard.sourceScope === 'number') {
          const mapped = mapIdx(nextClipboard.sourceScope);
          if (mapped !== nextClipboard.sourceScope) nextClipboard = { ...nextClipboard, sourceScope: mapped };
        }
      }

      let pinnedChanged = false;
      const nextPinnedKeys: Record<string, true> = {};
      const nextPinnedRefs: Record<string, Set<TimelineTrackData>> = {};
      for (const oldKey of Object.keys(s.pinnedTrackKeys)) {
        const parsed = parsePinnedTrackKey(oldKey);
        const nextKey = parsed && typeof parsed.scope === 'number'
          ? makePinnedTrackKey(mapIdx(parsed.scope), parsed.trackIdx)
          : oldKey;
        if (nextKey !== oldKey) pinnedChanged = true;
        nextPinnedKeys[nextKey] = true;
        if (s.pinnedTrackRefs[oldKey]) nextPinnedRefs[nextKey] = s.pinnedTrackRefs[oldKey];
      }

      return {
        ...(nextSel !== s.selection ? { selection: nextSel } : {}),
        ...inlinePatch,
        ...(nextClipboard !== s.clipboard ? { clipboard: nextClipboard } : {}),
        ...(pinnedChanged ? { pinnedTrackKeys: nextPinnedKeys, pinnedTrackRefs: nextPinnedRefs } : {}),
      };
    });
    useDrawerUiStore.getState().remapDrawerKeys((k) => remapInlineCurveKeyAfterInputMove(k, indexMap));
  },
  remapInlineSelectionAfterAnimTrackMove: (inputIdx, trackIdx, itemIdx, trackIndexMap, animPath) => set((s) => {
    const sel = s.selection;
    if (sel.kind !== 'inlineAnimTrack' && sel.kind !== 'inlineAnimKeys') return s;
    const matchesClip = sel.inputIdx === inputIdx && sel.trackIdx === trackIdx && sel.itemIdx === itemIdx;
    const matchesSharedAnim = Boolean(animPath && canonicalDocKey(sel.animPath) === canonicalDocKey(animPath));
    if (!matchesClip && !matchesSharedAnim) return s;

    if (sel.kind === 'inlineAnimTrack') {
      const mapped = sel.animTrackIdx >= 0 && sel.animTrackIdx < trackIndexMap.length
        ? trackIndexMap[sel.animTrackIdx]
        : sel.animTrackIdx;
      return mapped !== sel.animTrackIdx ? { selection: { ...sel, animTrackIdx: mapped } } : s;
    }

    const nextKeys = remapKeyRefsByTrackMap(sel.selectedKeys, trackIndexMap);
    const changed = nextKeys.some((r, i) => r.trackIndex !== sel.selectedKeys[i]?.trackIndex);
    return changed ? { selection: { ...sel, selectedKeys: nextKeys } } : s;
  }),
  togglePinTrack: (scope, trackIdx) => set((s) => {
    const key = makePinnedTrackKey(scope, trackIdx);
    if (s.pinnedTrackKeys[key]) {
      const nextKeys = { ...s.pinnedTrackKeys };
      const nextRefs = { ...s.pinnedTrackRefs };
      delete nextKeys[key];
      delete nextRefs[key];
      return { pinnedTrackKeys: nextKeys, pinnedTrackRefs: nextRefs };
    }
    const ed = useEditorStore.getState();
    const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
    const track = getTrackAtScope(doc, scope, trackIdx);
    if (!track) return s;
    return {
      pinnedTrackKeys: { ...s.pinnedTrackKeys, [key]: true },
      pinnedTrackRefs: { ...s.pinnedTrackRefs, [key]: new Set([track]) },
    };
  }),
  clearPinnedTracks: () => set((s) => (
    Object.keys(s.pinnedTrackKeys).length === 0 ? s : { pinnedTrackKeys: {}, pinnedTrackRefs: {} }
  )),
  setViewFilter: (viewFilter) => set((s) => (s.viewFilter === viewFilter ? s : { viewFilter })),
  setSearchQuery: (searchQuery) => set((s) => (s.searchQuery === searchQuery ? s : { searchQuery })),
  setHeaderWidth: (width, persist = true) => {
    const clamped = clampHeaderWidth(width);
    if (persist) {
      try { window.localStorage.setItem(HEADER_WIDTH_STORAGE_KEY, String(clamped)); } catch { /* ignore */ }
    }
    set((s) => (s.headerWidth === clamped ? s : { headerWidth: clamped }));
  },
  toggleCompactMode: () => set((s) => {
    const next = !s.compactMode;
    try { window.localStorage.setItem(COMPACT_MODE_STORAGE_KEY, String(next)); } catch { /* ignore */ }
    return { compactMode: next };
  }),
  setPendingNodeCreate: (pendingNodeCreate) => set({ pendingNodeCreate }),
  resetForDocument: () => set((s) => ({
    selection: { kind: 'timeline' }, currentTime: 0, playing: false,
    liveSyncFireEvents: false, liveSyncFromTime: null, liveSyncNonce: s.liveSyncNonce + 1,
    scrollX: 0, pendingNodeCreate: null,
    globalCollapsed: false, expandedInlineClips: {}, expandedInlineCurves: {}, inlineActiveChannels: {}, inlineCustomYRanges: {},
    viewFilter: 'all', searchQuery: '', pinnedTrackKeys: {}, pinnedTrackRefs: {},
  })),
}));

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
  const scanTracks = (tracks?: readonly TimelineTrackData[]) => {
    for (const tr of tracks ?? []) {
      if (tr.kind !== 'animation') continue;
      for (const c of tr.clips ?? []) {
        const k = canonicalDocKey(c.clip ?? '');
        if (k) stillReferenced.add(k);
      }
    }
  };
  for (const tab of ed.openTabs) {
    if (tab.kind !== 'timeline' || !tab.document) continue;
    const tlDoc = tab.document as TimelineData;
    scanTracks(tlDoc.tracks);
    for (const input of tlDoc.inputs ?? []) scanTracks(input.tracks);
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

  if (prevSel.kind === 'inlineAnimTrack' && canonicalDocKey(prevSel.animPath) === targetAnimKey) {
    if (prevSel.animTrackIdx === animTrackIdx) {
      useTimelineStore.getState().setSelection({
        kind: 'animationClip', inputIdx: prevSel.inputIdx, trackIdx: prevSel.trackIdx, itemIdx: prevSel.itemIdx,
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
        kind: 'animationClip', inputIdx: prevSel.inputIdx, trackIdx: prevSel.trackIdx, itemIdx: prevSel.itemIdx,
      });
    }
  }

  if (deletedProp) {
    useTimelineStore.setState((s) => {
      let changed = false;
      const nextCurves = { ...s.expandedInlineCurves };
      const nextChannels = { ...s.inlineActiveChannels };
      const nextYRanges = { ...s.inlineCustomYRanges };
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
        if (curveKey in nextYRanges) {
          delete nextYRanges[curveKey];
          changed = true;
        }
      }
      return changed ? { expandedInlineCurves: nextCurves, inlineActiveChannels: nextChannels, inlineCustomYRanges: nextYRanges } : s;
    });
  }
  return true;
}

export function mutateInput(inputIdx: number, updater: (input: TimelineInputData) => TimelineInputData, recordUndo = true): void {
  updateTimelineDoc((doc) => {
    const inputs = doc.inputs ?? [];
    if (inputIdx < 0 || inputIdx >= inputs.length) return doc;
    const next = inputs.slice();
    next[inputIdx] = updater(inputs[inputIdx]);
    return { ...doc, inputs: next };
  }, recordUndo);
}

export function mutateTrack<T extends TimelineTrackData = TimelineTrackData>(
  scope: TrackScope, trackIdx: number, updater: (track: T) => T, recordUndo = true,
): void {
  if (scope === 'global') {
    updateTimelineDoc((doc) => {
      const tracks = doc.tracks ?? [];
      if (trackIdx < 0 || trackIdx >= tracks.length) return doc;
      const next = tracks.slice();
      next[trackIdx] = updater(tracks[trackIdx] as T);
      return { ...doc, tracks: next };
    }, recordUndo);
    return;
  }

  mutateInput(scope, (input) => {
    const tracks = input.tracks ?? [];
    if (trackIdx < 0 || trackIdx >= tracks.length) return input;
    const next = tracks.slice();
    next[trackIdx] = updater(tracks[trackIdx] as T);
    return { ...input, tracks: next };
  }, recordUndo);
}

export function mutatePolymorphicNodeIfMatched<T extends TimelineEventNodeData | TimelineWindowNodeData>(
  expectedDocPath: string | null,
  kind: 'event' | 'window',
  scope: TrackScope,
  trackIdx: number,
  itemIdx: number,
  expectedTypeId: string,
  updater: (current: T) => T,
  recordUndo = true,
): boolean {
  const ed = useEditorStore.getState();
  if (ed.activeKind !== 'timeline' || !ed.document || ed.activeAssetPath !== expectedDocPath) return false;
  const doc = ed.document as TimelineData;
  const track = getTrackAtScope(doc, scope, trackIdx);
  if (!track || track.kind !== kind) return false;
  const list = track.kind === 'event' ? (track.events ?? []) : (track.windows ?? []);
  const current = list[itemIdx];
  if (!current || getNodeTypeId(current) !== expectedTypeId) return false;

  mutateTrack(scope, trackIdx, (tr) => {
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
  scope: TrackScope,
  trackIdx: number,
  time: number,
  def: TimelinePolymorphicNodeSchema,
): void {
  const ed = useEditorStore.getState();
  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  const track = getTrackAtScope(doc, scope, trackIdx);
  if (!track || track.kind !== kind) return;

  const setSel = useTimelineStore.getState().setSelection;
  if (kind === 'event' && track.kind === 'event') {
    const itemIdx = (track.events ?? []).length;
    mutateTrack(scope, trackIdx, (tr) => (tr.kind === 'event' ? { ...tr, events: [...(tr.events ?? []), createEventNode(def, time)] } : tr));
    setSel({ kind: 'event', scope, trackIdx, itemIdx });
  } else if (kind === 'window' && track.kind === 'window') {
    const itemIdx = (track.windows ?? []).length;
    mutateTrack(scope, trackIdx, (tr) => (tr.kind === 'window' ? { ...tr, windows: [...(tr.windows ?? []), createWindowNode(def, time)] } : tr));
    setSel({ kind: 'window', scope, trackIdx, itemIdx });
  }
}

export function addAnimationClip(
  inputIdx: number,
  trackIdx: number,
  time: number,
  clipPath = '',
): boolean {
  const ed = useEditorStore.getState();
  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  if (!doc) return false;
  const inputs = doc.inputs ?? [];
  if (!Number.isInteger(inputIdx) || inputIdx < 0 || inputIdx >= inputs.length) return false;
  const tracks = inputs[inputIdx]?.tracks ?? [];
  if (!Number.isInteger(trackIdx) || trackIdx < 0 || trackIdx >= tracks.length) return false;
  const track = tracks[trackIdx];
  if (!track || track.kind !== 'animation') return false;

  const itemIdx = (track.clips ?? []).length;
  mutateTrack<TimelineAnimationTrackData>(inputIdx, trackIdx, (tr) => ({
    ...tr,
    clips: [...(tr.clips ?? []), createAnimationClip(time, 0.5, clipPath)],
  }));
  useTimelineStore.getState().setSelection({ kind: 'animationClip', inputIdx, trackIdx, itemIdx });
  return true;
}

export function addItemToTrack(
  scope: TrackScope,
  trackIdx: number,
  track: TimelineTrackData,
  time: number,
  defaultAnimPath = '',
  source: 'sequencer' | 'detail' = 'sequencer',
  anchor?: { x: number; y: number } | null,
): void {
  if (track.kind === 'animation') {
    if (scope !== 'global') addAnimationClip(scope, trackIdx, time, defaultAnimPath);
    return;
  }

  const ed = useEditorStore.getState();
  const snap = ed.timelineSchema.snapshot;
  const kindLabel = track.kind === 'event' ? 'Event' : 'Window';
  if (!snap || snap.status !== 'ready' || !snap.schema) {
    ed.setStatus(`离线 Schema 未就绪，无法新建 ${kindLabel} 节点：请先构建主 Mod 后点击刷新 Schema`);
    return;
  }

  useTimelineStore.getState().setPendingNodeCreate({
    kind: track.kind,
    scope,
    trackIdx,
    time,
    source,
    anchor: anchor ?? null,
  });
}

export function deleteTrackItem(
  kind: 'animationClip' | 'event' | 'window',
  scope: TrackScope,
  trackIdx: number,
  itemIdx: number,
  expectedItem?: unknown,
): boolean {
  const ed = useEditorStore.getState();
  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  if (!doc) return false;
  const tracks = getTracksForScope(doc, scope);
  if (!Number.isInteger(trackIdx) || trackIdx < 0 || trackIdx >= tracks.length) return false;
  const track = tracks[trackIdx];
  if (!track) return false;

  let list: readonly unknown[] | null = null;
  if (kind === 'animationClip' && track.kind === 'animation') list = track.clips ?? null;
  else if (kind === 'event' && track.kind === 'event') list = track.events ?? null;
  else if (kind === 'window' && track.kind === 'window') list = track.windows ?? null;

  if (!list || !Number.isInteger(itemIdx) || itemIdx < 0 || itemIdx >= list.length) return false;
  if (expectedItem !== undefined && list[itemIdx] !== expectedItem) return false;

  const removedAnimPath = kind === 'animationClip' && track.kind === 'animation'
    ? ((track.clips?.[itemIdx]?.clip ?? '').trim())
    : '';

  mutateTrack(scope, trackIdx, (tr) => {
    if (kind === 'animationClip' && tr.kind === 'animation') return { ...tr, clips: (tr.clips ?? []).filter((_, i) => i !== itemIdx) };
    if (kind === 'event' && tr.kind === 'event') return { ...tr, events: (tr.events ?? []).filter((_, i) => i !== itemIdx) };
    if (kind === 'window' && tr.kind === 'window') return { ...tr, windows: (tr.windows ?? []).filter((_, i) => i !== itemIdx) };
    return tr;
  });
  if (kind === 'animationClip' && scope !== 'global') {
    useTimelineStore.getState().pruneInlineAfterClipDelete(scope, trackIdx, itemIdx);
    if (removedAnimPath) preserveOrphanDirtyLinkedAnims([removedAnimPath]);
  }
  useTimelineStore.getState().setSelection({ kind: 'track', scope, trackIdx });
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
        inputIdx: sel.inputIdx,
        trackIdx: sel.trackIdx,
        itemIdx: sel.itemIdx,
        animPath: sel.animPath,
        animTrackIdx: primaryTrackIdx,
      });
    } else {
      useTimelineStore.getState().setSelection({
        kind: 'animationClip',
        inputIdx: sel.inputIdx,
        trackIdx: sel.trackIdx,
        itemIdx: sel.itemIdx,
      });
    }
    return true;
  }
  if (sel.kind === 'animationClip') return deleteTrackItem('animationClip', sel.inputIdx, sel.trackIdx, sel.itemIdx);
  if (sel.kind === 'event' || sel.kind === 'window') return deleteTrackItem(sel.kind, sel.scope, sel.trackIdx, sel.itemIdx);
  return false;
}

export function copySelectedItem(): boolean {
  const sel = useTimelineStore.getState().selection;
  const ed = useEditorStore.getState();
  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  if (!doc) return false;

  if (sel.kind === 'animationClip') {
    const track = doc.inputs?.[sel.inputIdx]?.tracks?.[sel.trackIdx];
    if (!track || track.kind !== 'animation') return false;
    const item = track.clips?.[sel.itemIdx];
    if (!item) return false;
    useTimelineStore.getState().setClipboard({
      kind: 'animationClip', sourceDocPath: ed.activeAssetPath, sourceInputIdx: sel.inputIdx, sourceTrackRef: track,
      item: cloneJsonValue(item),
    });
    ed.setStatus('已复制动画片段');
    return true;
  }
  if (sel.kind === 'event') {
    const track = getTrackAtScope(doc, sel.scope, sel.trackIdx);
    if (!track || track.kind !== 'event') return false;
    const item = track.events?.[sel.itemIdx];
    if (!item) return false;
    useTimelineStore.getState().setClipboard({
      kind: 'event', sourceDocPath: ed.activeAssetPath, sourceScope: sel.scope, sourceTrackRef: track,
      item: cloneJsonValue(item),
    });
    ed.setStatus('已复制事件节点');
    return true;
  }
  if (sel.kind === 'window') {
    const track = getTrackAtScope(doc, sel.scope, sel.trackIdx);
    if (!track || track.kind !== 'window') return false;
    const item = track.windows?.[sel.itemIdx];
    if (!item) return false;
    useTimelineStore.getState().setClipboard({
      kind: 'window', sourceDocPath: ed.activeAssetPath, sourceScope: sel.scope, sourceTrackRef: track,
      item: cloneJsonValue(item),
    });
    ed.setStatus('已复制窗口节点');
    return true;
  }
  return false;
}

function isTrackCompatibleWithClipboard(track: TimelineTrackData | undefined, entry: TimelineClipboardEntry, scope: TrackScope): boolean {
  if (!track) return false;
  if (entry.kind === 'animationClip') return scope !== 'global' && track.kind === 'animation';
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

  let targetScope: TrackScope | null = null;
  let targetTrackIdx = -1;

  if ((sel.kind === 'track' || sel.kind === 'event' || sel.kind === 'window')
    && isTrackCompatibleWithClipboard(getTrackAtScope(doc, sel.scope, sel.trackIdx), entry, sel.scope)) {
    targetScope = sel.scope;
    targetTrackIdx = sel.trackIdx;
  } else if (sel.kind === 'animationClip'
    && isTrackCompatibleWithClipboard(getTrackAtScope(doc, sel.inputIdx, sel.trackIdx), entry, sel.inputIdx)) {
    targetScope = sel.inputIdx;
    targetTrackIdx = sel.trackIdx;
  } else if (entry.sourceDocPath === ed.activeAssetPath) {
    const srcScope: TrackScope = entry.kind === 'animationClip' ? entry.sourceInputIdx : entry.sourceScope;
    const sourceTracks = getTracksForScope(doc, srcScope);
    const matchedIdx = sourceTracks.indexOf(entry.sourceTrackRef);
    if (matchedIdx >= 0 && isTrackCompatibleWithClipboard(sourceTracks[matchedIdx], entry, srcScope)) {
      targetScope = srcScope;
      targetTrackIdx = matchedIdx;
    }
  }

  if (targetScope === null || targetTrackIdx < 0) {
    ed.setStatus('请先选中目标轨道再粘贴');
    return false;
  }

  const track = getTrackAtScope(doc, targetScope, targetTrackIdx);
  if (!track) return false;

  const rawT = Math.max(0, tl.currentTime);
  const pasteTime = snapTime(rawT, tl.snapEnabled, tl.snapFrames, [], 0).time;
  const pasteFrame = secToFrame(pasteTime);

  const expandTargetScope = () => {
    if (targetScope === 'global') tl.setGlobalCollapsed(false);
    else {
      const inp = doc.inputs?.[targetScope];
      if (inp) tl.setInputCollapsed(inp.id, false);
    }
  };

  if (entry.kind === 'animationClip' && track.kind === 'animation' && targetScope !== 'global') {
    const itemIdx = (track.clips ?? []).length;
    const rawDur = entry.item.duration;
    const cloned: TimelineAnimationClipData = {
      ...cloneJsonValue(entry.item),
      start: pasteTime,
      duration: typeof rawDur === 'number' && Number.isFinite(rawDur) && rawDur > 0 ? frameToSec(Math.max(1, secToFrame(rawDur))) : 0,
    };
    mutateTrack<TimelineAnimationTrackData>(targetScope, targetTrackIdx, (tr) => ({
      ...tr,
      clips: [...(tr.clips ?? []), cloned],
    }));
    expandTargetScope();
    tl.setSelection({ kind: 'animationClip', inputIdx: targetScope, trackIdx: targetTrackIdx, itemIdx });
    return true;
  }

  if (entry.kind === 'event' && track.kind === 'event') {
    const itemIdx = (track.events ?? []).length;
    const cloned: TimelineEventNodeData = { ...cloneJsonValue(entry.item), t: pasteTime };
    mutateTrack(targetScope, targetTrackIdx, (tr) => (tr.kind === 'event' ? { ...tr, events: [...(tr.events ?? []), cloned] } : tr));
    expandTargetScope();
    tl.setSelection({ kind: 'event', scope: targetScope, trackIdx: targetTrackIdx, itemIdx });
    return true;
  }

  if (entry.kind === 'window' && track.kind === 'window') {
    const itemIdx = (track.windows ?? []).length;
    const startF = secToFrame(entry.item.start);
    const endF = Math.max(startF, secToFrame(entry.item.end));
    const durF = endF - startF;
    const cloned: TimelineWindowNodeData = { ...cloneJsonValue(entry.item), start: pasteTime, end: frameToSec(pasteFrame + durF) };
    mutateTrack(targetScope, targetTrackIdx, (tr) => (tr.kind === 'window' ? { ...tr, windows: [...(tr.windows ?? []), cloned] } : tr));
    expandTargetScope();
    tl.setSelection({ kind: 'window', scope: targetScope, trackIdx: targetTrackIdx, itemIdx });
    return true;
  }

  return false;
}

// Clear inline key selection if save-time quantization merged or reordered keyframes on the referenced .anim.
registerAnimKeysReindexedListener((animKey) => {
  const tl = useTimelineStore.getState();
  const sel = tl.selection;
  if (sel.kind !== 'inlineAnimKeys' || canonicalDocKey(sel.animPath) !== animKey) return;
  const entry = useEditorStore.getState().getDocumentEntry(sel.animPath);
  const animDoc = entry?.kind === 'anim' ? (entry.document as AnimationClipData | null) : null;
  const primaryTi = sel.selectedKeys[0]?.trackIndex;
  if (animDoc && primaryTi !== undefined && animDoc.tracks?.[primaryTi]) {
    tl.setSelection({
      kind: 'inlineAnimTrack',
      inputIdx: sel.inputIdx,
      trackIdx: sel.trackIdx,
      itemIdx: sel.itemIdx,
      animPath: sel.animPath,
      animTrackIdx: primaryTi,
    });
  } else {
    tl.setSelection({
      kind: 'animationClip',
      inputIdx: sel.inputIdx,
      trackIdx: sel.trackIdx,
      itemIdx: sel.itemIdx,
    });
  }
});

// Guard flag so forward drag reorders do not trigger duplicate reference-permutation remapping inside the store subscriber.
let suppressDocPermutationRemap = false;

/** Reorder tracks within a single Timeline scope, atomically remapping UI/drawer state and recording one Undo entry. */
export function reorderTimelineTracks(scope: TrackScope, fromRawIdx: number, insertSlot: number): boolean {
  const ed = useEditorStore.getState();
  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  if (!doc) return false;
  const tracks = scope === 'global' ? (doc.tracks ?? []) : (doc.inputs?.[scope]?.tracks ?? []);
  const res = reorderArray(tracks, fromRawIdx, insertSlot);
  if (!res) return false;

  suppressDocPermutationRemap = true;
  try {
    useTimelineStore.getState().remapStateAfterTrackMove(scope, res.indexMap);
    if (scope === 'global') {
      updateTimelineDoc((prev) => {
        const r = reorderArray(prev.tracks ?? [], fromRawIdx, insertSlot);
        return r ? { ...prev, tracks: r.next } : prev;
      }, true);
    } else {
      mutateInput(scope, (inp) => {
        const r = reorderArray(inp.tracks ?? [], fromRawIdx, insertSlot);
        return r ? { ...inp, tracks: r.next } : inp;
      }, true);
    }
  } finally {
    suppressDocPermutationRemap = false;
  }
  return true;
}

/** Reorder Timeline Input groups, atomically remapping UI/drawer/clipboard state and recording one Undo entry. */
export function reorderTimelineInputs(fromInputIdx: number, insertSlot: number): boolean {
  const ed = useEditorStore.getState();
  const doc = ed.activeKind === 'timeline' && ed.document ? (ed.document as TimelineData) : null;
  if (!doc) return false;
  const res = reorderArray(doc.inputs ?? [], fromInputIdx, insertSlot);
  if (!res) return false;

  suppressDocPermutationRemap = true;
  try {
    useTimelineStore.getState().remapStateAfterInputMove(res.indexMap);
    updateTimelineDoc((prev) => {
      const r = reorderArray(prev.inputs ?? [], fromInputIdx, insertSlot);
      return r ? { ...prev, inputs: r.next } : prev;
    }, true);
  } finally {
    suppressDocPermutationRemap = false;
  }
  return true;
}

/** Reorder property sub-tracks of an inline-expanded .anim clip, remapping inline selection atomically. */
export function reorderInlineAnimTracks(
  inputIdx: number,
  trackIdx: number,
  itemIdx: number,
  animPath: string,
  fromAnimIdx: number,
  insertSlot: number,
  ownerTabKey?: string,
): boolean {
  const ed = useEditorStore.getState();
  const entry = ed.getDocumentEntry(animPath);
  const animDoc = entry?.kind === 'anim' ? (entry.document as AnimationClipData | null) : null;
  if (!animDoc) return false;
  const res = reorderAnimationTracks(animDoc, fromAnimIdx, insertSlot);
  if (!res) return false;

  suppressDocPermutationRemap = true;
  try {
    useTimelineStore.getState().remapInlineSelectionAfterAnimTrackMove(
      inputIdx, trackIdx, itemIdx, res.indexMap, animPath,
    );
    return mutateInlineAnimDoc(animPath, (prev) => {
      const r = reorderAnimationTracks(prev, fromAnimIdx, insertSlot);
      return r ? r.nextClip : prev;
    }, { recordUndo: true, ownerTabKey });
  } finally {
    suppressDocPermutationRemap = false;
  }
}

function detectAndApplyTimelinePermutation(prevDoc: TimelineData, nextDoc: TimelineData): boolean {
  const tl = useTimelineStore.getState();
  let remapped = false;

  const prevInputs = prevDoc.inputs ?? [];
  const nextInputs = nextDoc.inputs ?? [];
  const inputPerm = computeReferencePermutation(prevInputs, nextInputs);
  if (inputPerm) {
    tl.remapStateAfterInputMove(inputPerm);
    remapped = true;
  }

  const prevGlobal = prevDoc.tracks ?? [];
  const nextGlobal = nextDoc.tracks ?? [];
  if (prevGlobal !== nextGlobal) {
    const globalPerm = computeReferencePermutation(prevGlobal, nextGlobal);
    if (globalPerm) {
      tl.remapStateAfterTrackMove('global', globalPerm);
      remapped = true;
    }
  }

  if (inputPerm) {
    for (let oldIdx = 0; oldIdx < prevInputs.length; oldIdx++) {
      const newIdx = inputPerm[oldIdx];
      const pTracks = prevInputs[oldIdx]?.tracks ?? [];
      const nTracks = nextInputs[newIdx]?.tracks ?? [];
      if (pTracks !== nTracks) {
        const trackPerm = computeReferencePermutation(pTracks, nTracks);
        if (trackPerm) {
          tl.remapStateAfterTrackMove(newIdx, trackPerm);
          remapped = true;
        }
      }
    }
  } else if (prevInputs.length === nextInputs.length) {
    for (let i = 0; i < prevInputs.length; i++) {
      const pTracks = prevInputs[i]?.tracks ?? [];
      const nTracks = nextInputs[i]?.tracks ?? [];
      if (pTracks !== nTracks) {
        const trackPerm = computeReferencePermutation(pTracks, nTracks);
        if (trackPerm) {
          tl.remapStateAfterTrackMove(i, trackPerm);
          remapped = true;
        }
      }
    }
  }

  return remapped;
}

function findAnimDocInSnapshot(
  state: ReturnType<typeof useEditorStore.getState>,
  animPath: string,
): AnimationClipData | null {
  const key = canonicalDocKey(animPath);
  if (!key) return null;
  const tab = state.openTabs.find((t) => canonicalDocKey(t.path) === key);
  if (tab) return tab.kind === 'anim' ? (tab.document as AnimationClipData | null) : null;
  const linked = state.linkedDocs[key];
  return linked && linked.kind === 'anim' ? (linked.document as AnimationClipData | null) : null;
}

function detectAndApplyInlineAnimPermutation(
  state: ReturnType<typeof useEditorStore.getState>,
  prev: ReturnType<typeof useEditorStore.getState>,
): boolean {
  const tl = useTimelineStore.getState();
  const sel = tl.selection;
  if (sel.kind !== 'inlineAnimTrack' && sel.kind !== 'inlineAnimKeys') return false;
  const prevAnim = findAnimDocInSnapshot(prev, sel.animPath);
  const nextAnim = findAnimDocInSnapshot(state, sel.animPath);
  if (!prevAnim || !nextAnim || prevAnim === nextAnim) return false;
  const perm = computeReferencePermutation(prevAnim.tracks ?? [], nextAnim.tracks ?? [])
    ?? computeKeyPermutation(prevAnim.tracks ?? [], nextAnim.tracks ?? [], (t) => t.property);
  if (!perm) return false;
  tl.remapInlineSelectionAfterAnimTrackMove(sel.inputIdx, sel.trackIdx, sel.itemIdx, perm, sel.animPath);
  return true;
}

// Clear item-level selection on non-reorder Undo / Redo, and auto-remap pure reference permutations on Undo / Redo.
useEditorStore.subscribe((state, prev) => {
  if (state.activeKind !== 'timeline') return;
  const tlDoc = (state.document as TimelineData | null) ?? null;
  const prevTlDoc = prev.activeKind === 'timeline' ? ((prev.document as TimelineData | null) ?? null) : null;
  const sameDoc = state.activeAssetPath === prev.activeAssetPath && prev.activeKind === 'timeline';

  let didPermutationRemap = false;
  if (!suppressDocPermutationRemap && sameDoc) {
    if (state.document !== prev.document && prevTlDoc && tlDoc) {
      didPermutationRemap = detectAndApplyTimelinePermutation(prevTlDoc, tlDoc);
    } else if (state.document === prev.document && (state.linkedDocs !== prev.linkedDocs || state.openTabs !== prev.openTabs)) {
      didPermutationRemap = detectAndApplyInlineAnimPermutation(state, prev);
    }
  }

  if (state.historyNonce !== prev.historyNonce) {
    useTimelineStore.getState().validateSelection(tlDoc, !didPermutationRemap);
    useTimelineStore.getState().reconcileExpandedInline(tlDoc);
    if (state.document !== prev.document) {
      useTimelineStore.getState().reconcilePinnedTracks(tlDoc, prevTlDoc, sameDoc);
    }
  } else if (state.document !== prev.document || state.linkedDocs !== prev.linkedDocs || state.openTabs !== prev.openTabs) {
    useTimelineStore.getState().validateSelection(tlDoc, false);
    useTimelineStore.getState().reconcileExpandedInline(tlDoc);
    if (state.document !== prev.document) {
      useTimelineStore.getState().reconcilePinnedTracks(tlDoc, prevTlDoc, sameDoc);
    }
  }
});
