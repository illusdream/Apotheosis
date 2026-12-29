import { useEffect } from 'react';
import { create } from 'zustand';
import { assetsApi, type BuiltinSkeletonEntry } from '../../api/rpcClient';
import { canonicalDocKey, registerAnimKeysReindexedListener, useEditorStore } from '../../store/editorStore';
import type { AnimationClipData, AssetTreeNode, SkeletonData } from '../../types/assets';
import type { SetPreviewTimeParams } from '../../types/livelink';
import { frameToSec, quantizeAnimationClipTimes, secToFrame } from '../../utils/frameTime';
import { normalizeWrap, type KeyRef } from './animationEval';

export type AnimTool = 'select' | 'move' | 'rotate' | 'scale' | 'ik';
export type CoordSpace = 'world' | 'local';
export const MIN_ZOOM_PX = 10;
export const MAX_ZOOM_PX = 4200;

interface AnimationEditorState {
  currentTime: number; playing: boolean; speed: number;
  snapEnabled: boolean; snapFrames: number;
  workAreaEnabled: boolean; workStart: number; workEnd: number;
  showNormalizedCurves: boolean; zoomPxPerSec: number; scrollX: number;
  expandedTracks: Record<string, boolean>;
  selectedTrackIndex: number | null; selectedKeys: KeyRef[]; selectedBoneName: string | null; hoveredBoneName: string | null;
  mutedTracks: Record<string, boolean>; soloTrack: string | null; searchQuery: string;
  tool: AnimTool; coordSpace: CoordSpace; onionSkinEnabled: boolean; ikNotice: string | null;
  skelPath: string | null; skelData: SkeletonData | null; skelManual: boolean;
  builtinSkeletons: BuiltinSkeletonEntry[]; builtinSkeletonsLoaded: boolean;

  setCurrentTime: (t: number, fromScrub?: boolean) => void;
  stepFrame: (deltaFrames: number) => void;
  setPlaying: (playing: boolean) => void; togglePlay: () => void; resetToStart: () => void;
  setSpeed: (speed: number) => void;
  setSnapEnabled: (enabled: boolean) => void; setSnapFrames: (frames: number) => void;
  setWorkArea: (patch: Partial<{ workAreaEnabled: boolean; workStart: number; workEnd: number }>) => void;
  setShowNormalizedCurves: (show: boolean) => void;
  setZoomPxPerSec: (px: number) => void; setScrollX: (x: number) => void;
  toggleExpandTrack: (prop: string) => void;
  setSelectedTrackIndex: (idx: number | null) => void; setSelectedKeys: (keys: KeyRef[]) => void;
  setSelectedBoneName: (name: string | null) => void; setHoveredBoneName: (name: string | null) => void;
  toggleMuteTrack: (prop: string) => void; toggleSoloTrack: (prop: string) => void; setSearchQuery: (q: string) => void;
  setTool: (tool: AnimTool) => void; toggleCoordSpace: () => void; toggleOnionSkin: () => void;
  setIkNotice: (msg: string | null) => void;
  ensureBuiltinSkeletonsLoaded: () => Promise<BuiltinSkeletonEntry[]>;
  selectSkeleton: (path: string | null, manual?: boolean) => Promise<void>;
}

export const requestViewportRedraw = (): void => useEditorStore.getState().setViewport({});

export function collectSkelPaths(nodes: AssetTreeNode[]): string[] {
  const out: string[] = [];
  const walk = (list: AssetTreeNode[]) => {
    for (const n of list) {
      if (n.isDir && n.children) walk(n.children);
      else if (n.kind === 'skel' || n.path.toLowerCase().endsWith('.skel')) out.push(n.path);
    }
  };
  walk(nodes);
  return out;
}

const getActiveClip = (): AnimationClipData | null => {
  const s = useEditorStore.getState();
  return s.activeKind === 'anim' && s.document ? (s.document as AnimationClipData) : null;
};

const buildLoopPayload = (st: AnimationEditorState, allowClear = false): Partial<SetPreviewTimeParams> => {
  const startF = secToFrame(st.workStart);
  const endF = secToFrame(st.workEnd);
  return st.workAreaEnabled && endF > startF
    ? { loopStart: frameToSec(startF), loopEnd: frameToSec(endF) }
    : (allowClear ? { loopStart: null, loopEnd: null, clearLoopRange: true } : { loopStart: null, loopEnd: null });
};

let previewPushed = false;
let pushSeq = 0;
let scrubTimer: number | null = null;
let pendingScrubTime: number | null = null;
let docPushTimer: number | null = null;
let builtinSkeletonsInflight: Promise<BuiltinSkeletonEntry[]> | null = null;
let skeletonLoadSeq = 0;
let autoLoadGen = 0;

function cancelPendingScrub(): void {
  if (scrubTimer !== null) { window.clearTimeout(scrubTimer); scrubTimer = null; }
  pendingScrubTime = null;
}

function canSyncAnim(ed = useEditorStore.getState()): boolean {
  if (ed.activeKind !== 'anim' || !ed.document) return false;
  const ll = ed.liveLink;
  if (ll.connectionState !== 'connected' || !ll.syncAnimEnabled || !ll.hello?.inWorld) return false;
  const targetId = ll.syncAnimTarget || 'player:anim';
  return ll.targets.some((t) => t.id === targetId);
}

async function pushFullAnimPreview(): Promise<void> {
  if (!canSyncAnim()) return;
  cancelPendingScrub();
  const ed = useEditorStore.getState(), clip = ed.document as AnimationClipData, st = useAnimationStore.getState();
  const quantizedClip = quantizeAnimationClipTimes(clip);
  const seq = ++pushSeq;
  const res = await ed.pushAnimPreview({
    target: ed.liveLink.syncAnimTarget || 'player:anim',
    anim: { ...quantizedClip, wrap: normalizeWrap(quantizedClip.wrap) },
    time: frameToSec(secToFrame(st.currentTime)), playing: st.playing, speed: st.speed, ...buildLoopPayload(st),
  });
  if (seq === pushSeq) previewPushed = res !== null && canSyncAnim();
}

function pushPlaybackEdge(): void {
  cancelPendingScrub();
  if (!canSyncAnim()) return;
  if (!previewPushed) { void pushFullAnimPreview(); return; }
  const st = useAnimationStore.getState();
  void useEditorStore.getState().pushPreviewTime({
    time: frameToSec(secToFrame(st.currentTime)), playing: st.playing, speed: st.speed, ...buildLoopPayload(st, true),
  });
}

function pushScrubThrottled(t: number): void {
  if (!canSyncAnim()) return;
  if (!previewPushed) { void pushFullAnimPreview(); return; }
  if (useAnimationStore.getState().playing) { pushPlaybackEdge(); return; }
  pendingScrubTime = frameToSec(secToFrame(t));
  if (scrubTimer !== null) return;
  scrubTimer = window.setTimeout(() => {
    scrubTimer = null;
    const cur = useAnimationStore.getState();
    if (pendingScrubTime === null || cur.playing || !previewPushed || !canSyncAnim()) { pendingScrubTime = null; return; }
    const targetTime = frameToSec(secToFrame(pendingScrubTime));
    pendingScrubTime = null;
    void useEditorStore.getState().pushPreviewTime({ time: targetTime, playing: false, speed: cur.speed, ...buildLoopPayload(cur, true) });
  }, 33);
}

function scheduleDocSync(): void {
  if (!canSyncAnim()) return;
  if (docPushTimer !== null) window.clearTimeout(docPushTimer);
  docPushTimer = window.setTimeout(() => { docPushTimer = null; void pushFullAnimPreview(); }, 50);
}

function stopSyncIfActive(sendRemoteStop = true): void {
  pushSeq++;
  cancelPendingScrub();
  if (docPushTimer !== null) { window.clearTimeout(docPushTimer); docPushTimer = null; }
  const ed = useEditorStore.getState();
  const hadPreview = previewPushed || ed.liveLink.activePreview?.mode === 'anim';
  previewPushed = false;
  if (sendRemoteStop && hadPreview && ed.liveLink.connectionState === 'connected' && ed.liveLink.hello?.inWorld) {
    void ed.stopLivePreview();
  }
}

export const useAnimationStore = create<AnimationEditorState>((set, get) => ({
  currentTime: 0, playing: false, speed: 1,
  snapEnabled: true, snapFrames: 1,
  workAreaEnabled: false, workStart: 0, workEnd: 1,
  showNormalizedCurves: true, zoomPxPerSec: 220, scrollX: 0, expandedTracks: {},
  selectedTrackIndex: null, selectedKeys: [], selectedBoneName: null, hoveredBoneName: null,
  mutedTracks: {}, soloTrack: null, searchQuery: '',
  tool: 'select', coordSpace: 'local', onionSkinEnabled: false, ikNotice: null,
  skelPath: null, skelData: null, skelManual: false,
  builtinSkeletons: [], builtinSkeletonsLoaded: false,

  setCurrentTime: (t, fromScrub = false) => {
    const next = Math.max(0, Number.isFinite(t) ? t : 0);
    set({ currentTime: next });
    requestViewportRedraw();
    if (fromScrub) pushScrubThrottled(next);
  },

  stepFrame: (deltaFrames) => {
    if (!deltaFrames) return;
    const st = get();
    const nextFrame = Math.max(0, secToFrame(st.currentTime) + Math.round(deltaFrames));
    set({ currentTime: frameToSec(nextFrame), playing: false });
    requestViewportRedraw();
    pushPlaybackEdge();
  },

  setPlaying: (playing) => {
    if (playing) cancelPendingScrub();
    const st = get(), clip = getActiveClip();
    const durFrame = Math.max(1, secToFrame(clip?.duration ?? 1));
    let nextTime = st.currentTime;
    if (playing) {
      const wsF = secToFrame(st.workStart);
      const weF = secToFrame(st.workEnd);
      const curF = secToFrame(nextTime);
      if (st.workAreaEnabled && weF > wsF) {
        if (curF < wsF || curF >= weF) nextTime = frameToSec(wsF);
      } else if (clip && normalizeWrap(clip.wrap) === 'Clamp' && curF >= durFrame) {
        nextTime = 0;
      }
    } else {
      // Snap playhead to the nearest integer frame when pausing.
      nextTime = frameToSec(secToFrame(nextTime));
    }
    set({ playing, currentTime: nextTime });
    requestViewportRedraw();
    pushPlaybackEdge();
  },

  togglePlay: () => get().setPlaying(!get().playing),
  resetToStart: () => {
    const st = get();
    const startF = st.workAreaEnabled && secToFrame(st.workEnd) > secToFrame(st.workStart) ? secToFrame(st.workStart) : 0;
    set({ currentTime: frameToSec(startF) });
    requestViewportRedraw();
    pushPlaybackEdge();
  },
  setSpeed: (speed) => { set({ speed }); pushPlaybackEdge(); },
  setSnapEnabled: (snapEnabled) => set({ snapEnabled }),
  setSnapFrames: (frames) => set({ snapFrames: Number.isFinite(frames) && frames >= 1 ? Math.round(frames) : 1 }),
  setWorkArea: (patch) => {
    set((s) => {
      const startF = secToFrame(patch.workStart ?? s.workStart);
      const endF = Math.max(startF + 1, secToFrame(patch.workEnd ?? s.workEnd));
      return { workAreaEnabled: patch.workAreaEnabled ?? s.workAreaEnabled, workStart: frameToSec(startF), workEnd: frameToSec(endF) };
    });
    pushPlaybackEdge();
  },

  setShowNormalizedCurves: (showNormalizedCurves) => set({ showNormalizedCurves }),
  setZoomPxPerSec: (px) => set({ zoomPxPerSec: Math.max(MIN_ZOOM_PX, Math.min(MAX_ZOOM_PX, px)) }),
  setScrollX: (x) => set({ scrollX: Math.max(0, x) }),
  toggleExpandTrack: (prop) => set((s) => ({ expandedTracks: { ...s.expandedTracks, [prop]: !s.expandedTracks[prop] } })),
  setSelectedTrackIndex: (idx) => {
    const tr = idx !== null ? getActiveClip()?.tracks?.[idx] : null;
    const m = tr?.property.match(/^([^.]+)\.(Position|Rotation|Scale)$/);
    set({ selectedTrackIndex: idx, ...(m ? { selectedBoneName: m[1] } : {}) });
    requestViewportRedraw();
  },
  setSelectedKeys: (selectedKeys) => set({ selectedKeys }),
  setSelectedBoneName: (selectedBoneName) => { set({ selectedBoneName }); requestViewportRedraw(); },
  setHoveredBoneName: (hoveredBoneName) => {
    if (get().hoveredBoneName === hoveredBoneName) return;
    set({ hoveredBoneName });
    requestViewportRedraw();
  },
  toggleMuteTrack: (prop) => { set((s) => ({ mutedTracks: { ...s.mutedTracks, [prop]: !s.mutedTracks[prop] } })); requestViewportRedraw(); },
  toggleSoloTrack: (prop) => { set((s) => ({ soloTrack: s.soloTrack === prop ? null : prop })); requestViewportRedraw(); },
  setSearchQuery: (searchQuery) => set({ searchQuery }),
  setTool: (tool) => {
    set({ tool, ikNotice: tool === 'ik' ? 'IK 求解占位：当前版本请使用平移 / 旋转 / 缩放工具直接 K 帧' : null });
    requestViewportRedraw();
  },
  toggleCoordSpace: () => { set((s) => ({ coordSpace: s.coordSpace === 'world' ? 'local' : 'world' })); requestViewportRedraw(); },
  toggleOnionSkin: () => { set((s) => ({ onionSkinEnabled: !s.onionSkinEnabled })); requestViewportRedraw(); },
  setIkNotice: (ikNotice) => set({ ikNotice }),

  ensureBuiltinSkeletonsLoaded: async () => {
    const cur = get();
    if (cur.builtinSkeletonsLoaded) return cur.builtinSkeletons;
    if (builtinSkeletonsInflight) return builtinSkeletonsInflight;

    const req = assetsApi.listBuiltinSkeletons().then(
      (list) => {
        set({ builtinSkeletons: list, builtinSkeletonsLoaded: true });
        return list;
      },
      () => get().builtinSkeletons,
    ).finally(() => {
      if (builtinSkeletonsInflight === req) builtinSkeletonsInflight = null;
    });
    builtinSkeletonsInflight = req;
    return req;
  },

  selectSkeleton: async (path, manual = true) => {
    const seq = ++skeletonLoadSeq;
    if (!path) {
      set({ skelPath: null, skelData: null, skelManual: manual });
      requestViewportRedraw();
      return;
    }

    const isBuiltin = path.startsWith('builtin:') || get().builtinSkeletons.some((b) => b.id === path);
    if (isBuiltin) {
      let list = get().builtinSkeletons;
      if (!get().builtinSkeletonsLoaded && !list.some((b) => b.id === path)) {
        // 先同步写入路径与手动标记，避免在途异步自动选择覆盖本次手动选择。
        set({ skelPath: path, skelData: null, skelManual: manual });
        requestViewportRedraw();
        list = await get().ensureBuiltinSkeletonsLoaded();
        if (seq !== skeletonLoadSeq) return;
      }
      const resolved = list.find((b) => b.id === path);
      set({ skelPath: resolved?.id ?? path, skelData: resolved?.data ?? null, skelManual: manual });
      requestViewportRedraw();
      return;
    }

    // 同步提交选中路径与手动标记，防止慢速磁盘读取期间被并发自动加载覆写。
    set((s) => ({ skelPath: path, skelData: s.skelPath === path ? s.skelData : null, skelManual: manual }));
    requestViewportRedraw();

    try {
      const data = await assetsApi.readFile<SkeletonData>(path);
      if (seq !== skeletonLoadSeq) return;
      set({ skelPath: path, skelData: data, skelManual: manual });
    } catch {
      if (seq !== skeletonLoadSeq) return;
      set({ skelPath: path, skelData: null, skelManual: manual });
    }
    requestViewportRedraw();
  },
}));

// Clear selectedKeys if save-time quantization merged or reordered keyframes on the active .anim document.
registerAnimKeysReindexedListener((animKey) => {
  const ed = useEditorStore.getState();
  if (ed.activeKind === 'anim' && ed.activeAssetPath && canonicalDocKey(ed.activeAssetPath) === animKey) {
    if (useAnimationStore.getState().selectedKeys.length > 0) {
      useAnimationStore.setState({ selectedKeys: [] });
    }
  }
});

let mountCount = 0;
let rafId: number | null = null;
let lastFrameMs = 0;
let unsubLifecycle: (() => void) | null = null;

function pickDiskSkeleton(skels: readonly string[], animPath: string): string | null {
  if (skels.length === 0) return null;
  const dir = animPath.includes('/') ? animPath.slice(0, animPath.lastIndexOf('/')) : '';
  const base = (animPath.split('/').pop() ?? '').replace(/\.anim$/i, '').split('_')[0].toLowerCase();
  const sameDir = skels.filter((p) => (p.includes('/') ? p.slice(0, p.lastIndexOf('/')) : '') === dir);
  return sameDir.find((p) => p.toLowerCase().includes(base)) ?? sameDir[0] ?? skels.find((p) => p.toLowerCase().includes(base)) ?? skels[0];
}

async function autoLoadSkeletonForAnim(animPath: string | null): Promise<void> {
  if (!animPath) return;
  const gen = ++autoLoadGen;
  const startSeq = skeletonLoadSeq;

  const commitAutoPick = async (pick: string | null): Promise<void> => {
    if (!pick) return;
    const cur = useAnimationStore.getState();
    if (pick === cur.skelPath && cur.skelData) {
      // 目标与当前已加载骨架一致时也递增 seq，作废先前仍在途的其他异步读取（防 A→B→A 竞态）。
      ++skeletonLoadSeq;
      return;
    }
    await cur.selectSkeleton(pick, false);
  };

  const ed0 = useEditorStore.getState();
  if (ed0.activeKind !== 'anim' || ed0.activeAssetPath !== animPath) return;

  const st0 = useAnimationStore.getState();
  const skels0 = collectSkelPaths(ed0.assetTree);
  const needsBuiltinForManual = Boolean(st0.skelManual && st0.skelPath?.startsWith('builtin:') && !st0.builtinSkeletonsLoaded);

  if (st0.skelManual && !needsBuiltinForManual) {
    if (!st0.builtinSkeletonsLoaded) void st0.ensureBuiltinSkeletonsLoaded();
    if (st0.skelPath === null) return;
    if (skels0.includes(st0.skelPath) || st0.builtinSkeletons.some((b) => b.id === st0.skelPath)) return;
  }

  if (skels0.length > 0 && !needsBuiltinForManual) {
    // 已有工作区磁盘 .skel 时不阻塞等待内置骨架拉取，后台预加载供下拉选择即可。
    if (!st0.builtinSkeletonsLoaded) void st0.ensureBuiltinSkeletonsLoaded();
    await commitAutoPick(pickDiskSkeleton(skels0, animPath));
    return;
  }

  const builtins = await st0.ensureBuiltinSkeletonsLoaded();
  if (gen !== autoLoadGen || startSeq !== skeletonLoadSeq) return;

  const ed = useEditorStore.getState();
  if (ed.activeKind !== 'anim' || ed.activeAssetPath !== animPath) return;

  const st = useAnimationStore.getState();
  const skels = collectSkelPaths(ed.assetTree);
  const hasBuiltin = (id: string) => builtins.some((b) => b.id === id);

  if (st.skelManual) {
    if (st.skelPath === null) return;
    if (skels.includes(st.skelPath) || hasBuiltin(st.skelPath)) return;
  }

  const pick = pickDiskSkeleton(skels, animPath) ?? (builtins.length > 0 ? builtins[0].id : null);
  await commitAutoPick(pick);
}

function tickPlayback(now: number): void {
  const st = useAnimationStore.getState(), clip = getActiveClip();
  if (!st.playing || !clip) { if (st.playing) st.setPlaying(false); rafId = null; return; }
  const dt = lastFrameMs > 0 ? Math.min(0.1, (now - lastFrameMs) / 1000) * st.speed : 0;
  lastFrameMs = now;
  const dur = frameToSec(Math.max(1, secToFrame(clip.duration || 1)));
  let next = st.currentTime + dt;

  if (st.workAreaEnabled && st.workEnd > st.workStart) {
    const span = st.workEnd - st.workStart;
    next = next >= st.workEnd ? st.workStart + ((next - st.workStart) % span) : Math.max(st.workStart, next);
  } else if (normalizeWrap(clip.wrap) === 'Loop') {
    if (next >= dur) next %= dur;
  } else if (next >= dur) {
    useAnimationStore.setState({ currentTime: dur, playing: false });
    requestViewportRedraw(); rafId = null; return;
  }
  useAnimationStore.setState({ currentTime: next });
  requestViewportRedraw();
  rafId = window.requestAnimationFrame(tickPlayback);
}

export function useAnimationLifecycle(): void {
  useEffect(() => {
    if (++mountCount === 1) {
      const initEd = useEditorStore.getState();
      if (initEd.activeKind === 'anim' && initEd.document) {
        useAnimationStore.setState({ workStart: 0, workEnd: frameToSec(Math.max(1, secToFrame((initEd.document as AnimationClipData).duration || 1))) });
        void autoLoadSkeletonForAnim(initEd.activeAssetPath);
        if (canSyncAnim()) void pushFullAnimPreview();
      }
      const unsubPlay = useAnimationStore.subscribe((st, prev) => {
        if (st.playing && !prev.playing && rafId === null) { lastFrameMs = performance.now(); rafId = window.requestAnimationFrame(tickPlayback); }
      });
      const unsubEd = useEditorStore.subscribe((ed, prev) => {
        if (ed.activeAssetPath !== prev.activeAssetPath || ed.activeKind !== prev.activeKind) {
          if (ed.activeKind !== 'anim') { useAnimationStore.setState({ playing: false, hoveredBoneName: null, ikNotice: null }); stopSyncIfActive(true); }
          else if (ed.document) {
            const clip = ed.document as AnimationClipData;
            useAnimationStore.setState({
              currentTime: 0, playing: false, selectedKeys: [], hoveredBoneName: null, ikNotice: null, expandedTracks: {},
              selectedTrackIndex: clip.tracks?.length ? 0 : null,
              workAreaEnabled: false, workStart: 0, workEnd: frameToSec(Math.max(1, secToFrame(clip.duration || 1))),
            });
            pushSeq++;
            cancelPendingScrub();
            previewPushed = false;
            void autoLoadSkeletonForAnim(ed.activeAssetPath);
            if (canSyncAnim(ed)) void pushFullAnimPreview();
          }
          return;
        }
        if ((ed.assetTree !== prev.assetTree || (ed.rpcConnected && !prev.rpcConnected)) && ed.activeKind === 'anim') {
          void autoLoadSkeletonForAnim(ed.activeAssetPath);
        }
        const wasSync = canSyncAnim(prev);
        const isSync = canSyncAnim(ed);
        if (!wasSync && isSync) void pushFullAnimPreview();
        else if (wasSync && !isSync) {
          const canRemoteStop = ed.liveLink.connectionState === 'connected' && Boolean(ed.liveLink.hello?.inWorld) && !ed.liveLink.syncAnimEnabled;
          stopSyncIfActive(canRemoteStop);
        } else if (!isSync && (ed.liveLink.connectionState !== 'connected' || !ed.liveLink.hello?.inWorld)) {
          if (previewPushed) stopSyncIfActive(false);
        } else if (isSync) {
          const worldChanged = (ed.liveLink.hello?.worldName ?? '') !== (prev.liveLink.hello?.worldName ?? '');
          if (worldChanged || ed.liveLink.syncAnimTarget !== prev.liveLink.syncAnimTarget) {
            previewPushed = false;
            void pushFullAnimPreview();
          } else if (ed.document !== prev.document) {
            scheduleDocSync();
          } else if (!previewPushed && ed.liveLink.targets !== prev.liveLink.targets) {
            void pushFullAnimPreview();
          }
        }
      });
      unsubLifecycle = () => { unsubEd(); unsubPlay(); };
    }
    return () => {
      if (--mountCount === 0) {
        if (rafId !== null) { window.cancelAnimationFrame(rafId); rafId = null; }
        unsubLifecycle?.(); unsubLifecycle = null;
        stopSyncIfActive();
      }
    };
  }, []);
}
