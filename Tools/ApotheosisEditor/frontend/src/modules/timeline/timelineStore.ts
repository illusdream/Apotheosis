import { create } from 'zustand';
import { useEditorStore } from '../../store/editorStore';
import type { TimelineAnimationTrackData, TimelineData, TimelinePropertyTrackData, TimelineSlotData, TimelineTrackData } from '../../types/assets';
import {
  computeTimelineDuration, createAnimationClip, createEventNode, createPropertyClip, createWindowNode,
  normalizeWrapMode, roundTime, toCanonicalAssetPath, type TimelineSelection,
} from './timelineTypes';

export const TIMELINE_FPS = 60;
export const TIMELINE_FRAME_SEC = 1 / TIMELINE_FPS;
export const MIN_TIMELINE_ZOOM_PX = 10;
export const MAX_TIMELINE_ZOOM_PX = 4200;

interface TimelineModuleState {
  selection: TimelineSelection; currentTime: number; playing: boolean; speed: number;
  snapEnabled: boolean; snapStep: number; pxPerSec: number; scrollX: number; liveSyncNonce: number;
  collapsedSlots: Record<string, boolean>; animDurations: Record<string, number>;
  setSelection: (sel: TimelineSelection) => void;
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
  resetForDocument: () => void;
}

const clampZoom = (px: number) => Math.max(MIN_TIMELINE_ZOOM_PX, Math.min(MAX_TIMELINE_ZOOM_PX, Number.isFinite(px) ? px : 160));
const clampScroll = (x: number) => (Number.isFinite(x) ? Math.max(0, x) : 0);

export const useTimelineStore = create<TimelineModuleState>((set, get) => ({
  selection: { kind: 'timeline' }, currentTime: 0, playing: false, speed: 1,
  snapEnabled: true, snapStep: 0.05, pxPerSec: 160, scrollX: 0, liveSyncNonce: 0,
  collapsedSlots: {}, animDurations: {},
  setSelection: (selection) => set({ selection }),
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
  resetForDocument: () => set({ selection: { kind: 'timeline' }, currentTime: 0, playing: false, scrollX: 0 }),
}));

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

export function addItemToTrack(slotIdx: number, trackIdx: number, track: TimelineTrackData, time: number, defaultAnimPath = ''): void {
  const setSel = useTimelineStore.getState().setSelection;
  if (track.kind === 'property') {
    const vt = track.clips?.type ?? 'float'; const itemIdx = track.clips?.items?.length ?? 0;
    mutateTrack<TimelinePropertyTrackData>(slotIdx, trackIdx, (tr) => ({ ...tr, clips: { type: tr.clips?.type ?? vt, items: [...(tr.clips?.items ?? []), createPropertyClip(time, 0.5, tr.clips?.type ?? vt)] } }));
    setSel({ kind: 'propertyClip', slotIdx, trackIdx, itemIdx });
  } else if (track.kind === 'animation') {
    const itemIdx = (track.clips ?? []).length;
    mutateTrack<TimelineAnimationTrackData>(slotIdx, trackIdx, (tr) => ({ ...tr, clips: [...(tr.clips ?? []), createAnimationClip(time, 0.5, defaultAnimPath)] }));
    setSel({ kind: 'animationClip', slotIdx, trackIdx, itemIdx });
  } else if (track.kind === 'event') {
    const itemIdx = (track.events ?? []).length;
    mutateTrack(slotIdx, trackIdx, (tr) => (tr.kind === 'event' ? { ...tr, events: [...(tr.events ?? []), createEventNode(time)] } : tr));
    setSel({ kind: 'event', slotIdx, trackIdx, itemIdx });
  } else {
    const itemIdx = (track.windows ?? []).length;
    mutateTrack(slotIdx, trackIdx, (tr) => (tr.kind === 'window' ? { ...tr, windows: [...(tr.windows ?? []), createWindowNode(time, 0.4)] } : tr));
    setSel({ kind: 'window', slotIdx, trackIdx, itemIdx });
  }
}

export function deleteSelectedItem(): boolean {
  const sel = useTimelineStore.getState().selection;
  if (sel.kind !== 'propertyClip' && sel.kind !== 'animationClip' && sel.kind !== 'event' && sel.kind !== 'window') return false;
  mutateTrack(sel.slotIdx, sel.trackIdx, (tr) => {
    if (sel.kind === 'propertyClip' && tr.kind === 'property' && tr.clips) return { ...tr, clips: { ...tr.clips, items: tr.clips.items.filter((_, i) => i !== sel.itemIdx) } };
    if (sel.kind === 'animationClip' && tr.kind === 'animation') return { ...tr, clips: (tr.clips ?? []).filter((_, i) => i !== sel.itemIdx) };
    if (sel.kind === 'event' && tr.kind === 'event') return { ...tr, events: (tr.events ?? []).filter((_, i) => i !== sel.itemIdx) };
    if (sel.kind === 'window' && tr.kind === 'window') return { ...tr, windows: (tr.windows ?? []).filter((_, i) => i !== sel.itemIdx) };
    return tr;
  });
  useTimelineStore.getState().setSelection({ kind: 'track', slotIdx: sel.slotIdx, trackIdx: sel.trackIdx });
  return true;
}
