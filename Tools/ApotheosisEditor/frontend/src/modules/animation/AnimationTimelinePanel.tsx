import type React from 'react';
import { Fragment, memo, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  ActionIcon, Button, Divider, Group, Menu, Select, Switch, Text, Tooltip,
} from '@mantine/core';
import {
  ChevronDown, ChevronRight, Eraser, Eye, EyeOff, GripVertical, Magnet, Maximize2, Pause, Play, Plus, Repeat, RotateCcw,
  Search, SkipBack, StepBack, StepForward, Trash2, X, ZoomIn, ZoomOut,
} from 'lucide-react';
import { FrameNumberInput } from '../../components/FrameNumberInput';
import { useEditorStore } from '../../store/editorStore';
import type { AnimationClipData, AnimationTrackData, KnownValueType } from '../../types/assets';
import { shortPropertyTypeLabel } from '../../components/PropertyPickerTree';
import {
  EDITOR_FPS, FRAME_SEC, FRAME_SNAP_OPTIONS, formatFrame, formatFrameWithSec, formatSecShort,
  frameToSec, secToFrame, secToSnappedSec, snapFrame,
} from '../../utils/frameTime';
import { AnimationAddTrackModal, QUICK_MENU_PRESETS, type TrackAddRequest } from './AnimationAddTrackModal';
import {
  defaultValueForType, deleteKeyframes, evaluateTrack, getNumericChannels, moveKeyframesByDelta,
  normalizeWrap, readChannelValue, reorderAnimationTracks, toUiInterpMode, trackColor, upsertTrackKeyframe,
  type KeyRef,
} from './animationEval';
import {
  DRAWER_H, InlineCurveCanvas, InlineCurveHeader, useDrawerHeights, type CurveYRange,
} from './AnimationInlineCurveDrawer';
import {
  MAX_ZOOM_PX, MIN_ZOOM_PX, requestViewportRedraw, useAnimationLifecycle, useAnimationStore,
} from './animationStore';

const HEADER_W = 236;
const RULER_H = 26;
const ROW_H = 24;
const UNDERLAY_PAD_Y = 4;
const FPS = EDITOR_FPS;
const STRETCH_ORDER: Record<string, number> = { None: 0, Quarter: 1, ThreeQuarters: 2, Full: 3 };
const SNAP_FRAME_DATA = FRAME_SNAP_OPTIONS.map((f) => ({ value: String(f), label: `${f}f` }));

const SPEEDS = [
  { value: '0.25', label: '0.25x' },
  { value: '0.5', label: '0.5x' },
  { value: '1', label: '1x' },
  { value: '2', label: '2x' },
];

// 60fps integer-frame ruler ladder: never produces non-integer-frame decimals like 0.85s.
const RULER_LADDER: ReadonlyArray<{ majorFrames: number; minorFrames: number }> = [
  { majorFrames: 1, minorFrames: 0 },
  { majorFrames: 2, minorFrames: 1 },
  { majorFrames: 5, minorFrames: 1 },
  { majorFrames: 10, minorFrames: 2 },
  { majorFrames: 15, minorFrames: 5 },
  { majorFrames: 30, minorFrames: 5 },
  { majorFrames: 60, minorFrames: 10 },
  { majorFrames: 120, minorFrames: 30 },
  { majorFrames: 300, minorFrames: 60 },
  { majorFrames: 600, minorFrames: 120 },
];

function pickFrameStep(pxPerSec: number): { majorFrames: number; minorFrames: number } {
  for (const step of RULER_LADDER) {
    if ((step.majorFrames / FPS) * pxPerSec >= 58) return step;
  }
  return RULER_LADDER[RULER_LADDER.length - 1];
}

function formatFrameTick(frame: number, majorFrames: number): string {
  if (frame % FPS === 0) return `${frame / FPS}s`;
  if (majorFrames >= 30 && frame % 30 === 0) return `${(frame / FPS).toFixed(1)}s`;
  const sec = Math.floor(frame / FPS);
  const rem = frame % FPS;
  return `${sec}:${String(rem).padStart(2, '0')}f`;
}

const sameRef = (a: KeyRef, b: KeyRef) => a.trackIndex === b.trackIndex && a.keyIndex === b.keyIndex;
const hasRef = (list: KeyRef[], r: KeyRef) => list.some((x) => sameRef(x, r));

function bindDrag(onMove: (ev: PointerEvent) => void, onUp?: (ev: PointerEvent | null) => void): () => void {
  let settled = false;
  const teardown = () => {
    window.removeEventListener('pointermove', onMove);
    window.removeEventListener('pointerup', handleUp);
    window.removeEventListener('pointercancel', handleUp);
    window.removeEventListener('blur', handleAbort);
  };
  const handleUp = (ev: PointerEvent) => {
    if (settled) return;
    settled = true;
    teardown();
    onUp?.(ev);
  };
  const handleAbort = () => {
    if (settled) return;
    settled = true;
    teardown();
    onUp?.(null);
  };
  window.addEventListener('pointermove', onMove);
  window.addEventListener('pointerup', handleUp);
  window.addEventListener('pointercancel', handleUp);
  window.addEventListener('blur', handleAbort);
  return handleAbort;
}

const ANIM_REORDER_DRAG_THRESHOLD_PX = 4;

interface AnimTrackReorderState {
  fromIdx: number;
  insertSlot: number | null;
  indicatorY: number | null;
}

function computeAnimReorderPlacement(
  fromIdx: number,
  clientY: number,
  container: HTMLElement,
): { insertSlot: number | null; indicatorY: number | null } {
  const nodes = Array.from(container.querySelectorAll<HTMLElement>('[data-reorder-anim-track]'));
  if (nodes.length <= 1) return { insertSlot: null, indicatorY: null };
  const containerTop = container.getBoundingClientRect().top;
  const rects = nodes.map((el) => el.getBoundingClientRect());
  let slot = rects.length;
  for (let i = 0; i < rects.length; i++) {
    if (clientY < (rects[i].top + rects[i].bottom) * 0.5) {
      slot = i;
      break;
    }
  }
  if (slot === fromIdx || slot === fromIdx + 1) return { insertSlot: null, indicatorY: null };
  const rawY = slot === 0
    ? rects[0].top - containerTop
    : slot >= rects.length
      ? rects[rects.length - 1].bottom - containerTop
      : rects[slot].top - containerTop;
  return { insertSlot: slot, indicatorY: Math.max(0, Math.round(rawY) - 1) };
}

function initialTrackValue(property: string, type: KnownValueType): unknown {
  if (type === 'vec3' && property.endsWith('.Scale')) return [1, 1, 1];
  return defaultValueForType(type);
}

interface UnderlayChannelSpec { color: string; }
interface UnderlayTrackMeta {
  channels: UnderlayChannelSpec[];
  isDiscrete: boolean;
  isAngular: boolean;
  readValue: (val: unknown, ch: number) => number;
}

function getUnderlayTrackMeta(track: AnimationTrackData): UnderlayTrackMeta | null {
  const keys = track.curve?.keys ?? [];
  if (!keys.length) return null;

  const numericChannels = getNumericChannels(track.type);
  if (numericChannels.length > 0) {
    return {
      channels: numericChannels.length === 1
        ? [{ color: trackColor(track.type) }]
        : numericChannels.map((c) => ({ color: c.color })),
      isDiscrete: track.type === 'int',
      isAngular: track.type === 'angle' || track.type === 'quat',
      readValue: (val, ch) => readChannelValue(track.type, val, ch),
    };
  }
  if (track.type === 'bool') {
    return { channels: [{ color: trackColor('bool') }], isDiscrete: true, isAngular: false, readValue: (val) => (val ? 1 : 0) };
  }
  if (track.type === 'CompositeArmStretchAmount') {
    return {
      channels: [{ color: trackColor('CompositeArmStretchAmount') }],
      isDiscrete: true,
      isAngular: false,
      readValue: (val) => STRETCH_ORDER[String(val)] ?? 0,
    };
  }
  const distinct: string[] = [];
  for (const k of keys) {
    if (k.v !== null && typeof k.v === 'object') return null;
    const s = String(k.v ?? '');
    if (!distinct.includes(s)) distinct.push(s);
  }
  return {
    channels: [{ color: trackColor(track.type) }],
    isDiscrete: true,
    isAngular: false,
    readValue: (val) => {
      const idx = distinct.indexOf(String(val ?? ''));
      return idx >= 0 ? idx : 0;
    },
  };
}

interface TrackNormalizedCurveProps {
  track: AnimationTrackData;
  duration: number;
  zoomPxPerSec: number;
  scrollX: number;
  viewportWidth: number;
}

const TrackNormalizedCurve = memo(function TrackNormalizedCurve({
  track, duration, zoomPxPerSec, scrollX, viewportWidth,
}: TrackNormalizedCurveProps) {
  const bounds = useMemo(() => {
    const keys = track.curve?.keys ?? [];
    if (!keys.length) return null;
    const meta = getUnderlayTrackMeta(track);
    if (!meta) return null;

    let firstT = keys[0].t;
    let lastT = keys[0].t;
    for (let i = 1; i < keys.length; i++) {
      if (keys[i].t < firstT) firstT = keys[i].t;
      if (keys[i].t > lastT) lastT = keys[i].t;
    }
    const maxTime = Math.max(duration, lastT, 0.01);

    let minV = Infinity;
    let maxV = -Infinity;
    const pushVal = (raw: unknown) => {
      for (let c = 0; c < meta.channels.length; c++) {
        const v = meta.readValue(raw, c);
        if (!Number.isFinite(v)) continue;
        if (v < minV) minV = v;
        if (v > maxV) maxV = v;
      }
    };

    for (const k of keys) pushVal(k.v);
    if (keys.length >= 2 && !meta.isDiscrete && lastT > firstT) {
      const probes = 96;
      for (let i = 1; i < probes; i++) pushVal(evaluateTrack(track, firstT + ((lastT - firstT) * i) / probes));
    }
    if (!Number.isFinite(minV) || !Number.isFinite(maxV)) { minV = 0; maxV = 0; }
    return { meta, maxTime, minV, maxV, isConstant: maxV - minV < 1e-5, keyCount: keys.length };
  }, [track, duration]);

  const paths = useMemo(() => {
    if (!bounds) return null;
    const { meta, maxTime, minV, maxV, isConstant, keyCount } = bounds;
    const toX = (t: number) => t * zoomPxPerSec - scrollX + 12;
    const fromX = (x: number) => Math.max(0, (x - 12 + scrollX) / zoomPxPerSec);
    const drawStart = Math.max(0, fromX(-8));
    const drawEnd = Math.min(maxTime, fromX(viewportWidth + 8));
    if (drawEnd <= drawStart) return null;

    const baseY = ROW_H - 1;
    const midY = ROW_H * 0.5;
    const singleChannel = meta.channels.length === 1;

    if (isConstant || keyCount === 1) {
      const x0 = toX(drawStart).toFixed(1);
      const x1 = toX(drawEnd).toFixed(1);
      const y = midY.toFixed(1);
      const strokeD = `M${x0},${y} L${x1},${y}`;
      const areaD = singleChannel ? `M${x0},${y} L${x1},${y} L${x1},${baseY} L${x0},${baseY} Z` : null;
      return [{ color: singleChannel ? meta.channels[0].color : trackColor(track.type), strokeD, areaD, isConstant: true }];
    }

    const span = maxV - minV;
    const usableH = ROW_H - UNDERLAY_PAD_Y * 2;
    const valToY = (v: number) => {
      const norm = Math.max(0, Math.min(1, (v - minV) / span));
      return ROW_H - UNDERLAY_PAD_Y - norm * usableH;
    };

    const spanPx = Math.max(1, (drawEnd - drawStart) * zoomPxPerSec);
    const steps = Math.max(24, Math.min(120, Math.ceil(spanPx / 4)));
    const rawTimes: number[] = [];
    for (let i = 0; i <= steps; i++) rawTimes.push(drawStart + ((drawEnd - drawStart) * i) / steps);

    const keys = track.curve?.keys ?? [];
    for (let i = 0; i < keys.length; i++) {
      const kt = keys[i].t;
      if (kt > drawStart && kt < drawEnd) {
        if (i > 0 && keys[i - 1].mode === 'Step') rawTimes.push(Math.max(drawStart, kt - 1e-4));
        rawTimes.push(kt);
      }
      if (meta.isDiscrete && i > 0 && keys[i - 1].mode !== 'Step') {
        const midT = (keys[i - 1].t + kt) * 0.5;
        if (midT > drawStart && midT < drawEnd) {
          rawTimes.push(Math.max(drawStart, midT - 1e-4));
          rawTimes.push(midT);
        }
      }
    }
    rawTimes.sort((a, b) => a - b);

    const times: number[] = [];
    for (const t of rawTimes) {
      if (!times.length || t - times[times.length - 1] > 1e-5) times.push(t);
    }

    const samples = times.map((t) => ({ x: toX(t), val: evaluateTrack(track, t) }));

    return meta.channels.map((ch, cIdx) => {
      const strokeSegs: string[] = [];
      const areaSegs: string[] = [];
      let curAreaPts: string[] = [];
      let segStartX = 0;
      let segEndX = 0;
      let prevV: number | null = null;
      let prevY = 0;

      const flushArea = () => {
        if (singleChannel && curAreaPts.length >= 2) {
          areaSegs.push(`${curAreaPts.join(' ')} L${segEndX.toFixed(1)},${baseY} L${segStartX.toFixed(1)},${baseY} Z`);
        }
        curAreaPts = [];
      };

      for (let i = 0; i < samples.length; i++) {
        const { x, val } = samples[i];
        const v = meta.readValue(val, cIdx);
        const y = valToY(v);
        const breakPath = i === 0 || (meta.isAngular && prevV !== null && Math.abs(v - prevV) > 180);
        const xStr = x.toFixed(1);
        const yStr = y.toFixed(1);

        if (breakPath) {
          flushArea();
          strokeSegs.push(`M${xStr},${yStr}`);
          if (singleChannel) { segStartX = x; curAreaPts = [`M${xStr},${yStr}`]; }
        } else if (meta.isDiscrete && Math.abs(y - prevY) > 0.05) {
          const prevYStr = prevY.toFixed(1);
          strokeSegs.push(`L${xStr},${prevYStr} L${xStr},${yStr}`);
          if (singleChannel) curAreaPts.push(`L${xStr},${prevYStr} L${xStr},${yStr}`);
        } else {
          strokeSegs.push(`L${xStr},${yStr}`);
          if (singleChannel) curAreaPts.push(`L${xStr},${yStr}`);
        }

        segEndX = x;
        prevV = v;
        prevY = y;
      }
      flushArea();

      return { color: ch.color, strokeD: strokeSegs.join(' '), areaD: areaSegs.length ? areaSegs.join(' ') : null, isConstant: false };
    });
  }, [bounds, track, zoomPxPerSec, scrollX, viewportWidth]);

  if (!paths?.length) return null;
  const singleChannel = paths.length === 1;

  return (
    <svg
      aria-hidden="true"
      style={{ position: 'absolute', inset: 0, width: '100%', height: ROW_H, pointerEvents: 'none', zIndex: 1, overflow: 'hidden' }}
    >
      {paths.map((p, idx) => (
        <g key={idx}>
          {p.areaD && <path d={p.areaD} fill={p.color} fillOpacity={p.isConstant ? 0.045 : 0.07} stroke="none" />}
          <path
            d={p.strokeD}
            fill="none"
            stroke={p.color}
            strokeWidth={1.25}
            strokeOpacity={p.isConstant ? 0.3 : (singleChannel ? 0.38 : 0.34)}
            strokeLinejoin="round"
            strokeLinecap="round"
          />
        </g>
      ))}
    </svg>
  );
});

export function AnimationTimelinePanel() {
  useAnimationLifecycle();
  const doc = useEditorStore((s) => (s.activeKind === 'anim' ? (s.document as AnimationClipData | null) : null));
  const activeAssetPath = useEditorStore((s) => s.activeAssetPath);
  const updateDocument = useEditorStore((s) => s.updateDocument);
  const {
    currentTime, playing, speed, snapEnabled, snapFrames, workAreaEnabled, workStart, workEnd, showNormalizedCurves,
    zoomPxPerSec, scrollX, expandedTracks, selectedTrackIndex, selectedKeys,
    mutedTracks, soloTrack, searchQuery, skelData,
    setCurrentTime, stepFrame, togglePlay, resetToStart, setSpeed, setSnapEnabled, setSnapFrames, setWorkArea, setShowNormalizedCurves,
    setZoomPxPerSec, setScrollX, toggleExpandTrack, setSelectedTrackIndex, setSelectedKeys,
    setHoveredBoneName, toggleMuteTrack, toggleSoloTrack, setSearchQuery,
  } = useAnimationStore();

  const rulerHostRef = useRef<HTMLDivElement>(null);
  const dopeLanesRef = useRef<HTMLDivElement>(null);
  const scrollBodyRef = useRef<HTMLDivElement>(null);
  const scrollInnerRef = useRef<HTMLDivElement>(null);
  const activeReorderCleanupRef = useRef<(() => void) | null>(null);
  const isMountedRef = useRef(true);

  const [rulerWidth, setRulerWidth] = useState(800);
  const [lanesWidth, setLanesWidth] = useState(800);
  const [marquee, setMarquee] = useState<{ x0: number; y0: number; x1: number; y1: number } | null>(null);
  const [draggingKey, setDraggingKey] = useState(false);
  const [isPanning, setIsPanning] = useState(false);
  const [draftDuration, setDraftDuration] = useState<number | null>(null);
  const [addOpen, setAddOpen] = useState(false);
  const [trackChannels, setTrackChannels] = useState<Record<string, number>>({});
  const [customYRanges, setCustomYRanges] = useState<Record<string, CurveYRange | null>>({});
  const [reorderDrag, setReorderDrag] = useState<AnimTrackReorderState | null>(null);
  const drawerHeights = useDrawerHeights();

  useEffect(() => {
    isMountedRef.current = true;
    return () => {
      isMountedRef.current = false;
      activeReorderCleanupRef.current?.();
      activeReorderCleanupRef.current = null;
    };
  }, []);

  // Reset per-track local curve state when switching animation asset.
  useEffect(() => {
    activeReorderCleanupRef.current?.();
    activeReorderCleanupRef.current = null;
    setTrackChannels({});
    setCustomYRanges({});
    setDraftDuration(null);
    setReorderDrag(null);
  }, [activeAssetPath]);

  const tracks = doc?.tracks ?? [];
  const duration = Math.max(FRAME_SEC, doc?.duration || 1);
  const effectiveDuration = draftDuration ?? duration;
  const safeWrap = normalizeWrap(doc?.wrap);
  const hasDoc = doc !== null;

  const filteredTracks = useMemo(() => {
    const q = searchQuery.trim().toLowerCase();
    return tracks
      .map((tr, ti) => ({ tr, ti }))
      .filter(({ tr }) => !q || tr.property.toLowerCase().includes(q) || tr.type.toLowerCase().includes(q));
  }, [tracks, searchQuery]);

  const rowLayouts = useMemo(() => {
    let yCursor = 0;
    const clipPrefix = `${activeAssetPath ?? ''}::`;
    return filteredTracks.map(({ tr, ti }) => {
      const expanded = Boolean(expandedTracks[tr.property]);
      const rowTop = yCursor;
      const rowCenterY = rowTop + ROW_H * 0.5;
      const drawerH = drawerHeights[`${clipPrefix}${tr.property}`] ?? DRAWER_H;
      yCursor += ROW_H + (expanded ? drawerH : 0);
      return { tr, ti, expanded, rowTop, rowCenterY };
    });
  }, [filteredTracks, expandedTracks, activeAssetPath, drawerHeights]);

  const anyDisabled = useMemo(() => Object.values(mutedTracks).some(Boolean), [mutedTracks]);
  const emptyTrackCount = useMemo(
    () => tracks.reduce((acc, tr) => acc + ((tr.curve?.keys?.length ?? 0) === 0 ? 1 : 0), 0),
    [tracks],
  );

  useEffect(() => {
    const el = rulerHostRef.current;
    if (!el) return;
    setRulerWidth(Math.max(160, Math.floor(el.clientWidth)));
    const ro = new ResizeObserver((entries) => {
      const r = entries[0]?.contentRect;
      if (r && r.width > 0) setRulerWidth(Math.max(160, Math.floor(r.width)));
    });
    ro.observe(el);
    return () => ro.disconnect();
  }, [hasDoc]);

  useEffect(() => {
    const el = dopeLanesRef.current;
    if (!el) return;
    setLanesWidth(Math.max(160, Math.floor(el.clientWidth)));
    const ro = new ResizeObserver((entries) => {
      const r = entries[0]?.contentRect;
      if (r && r.width > 0) setLanesWidth(Math.max(160, Math.floor(r.width)));
    });
    ro.observe(el);
    return () => ro.disconnect();
  }, [hasDoc, filteredTracks.length]);

  const fitTimelineView = useCallback(() => {
    const usableW = Math.max(120, rulerWidth - 12);
    const targetDur = Math.max(FRAME_SEC, duration);
    const nextZoom = Math.max(MIN_ZOOM_PX, Math.min(MAX_ZOOM_PX, usableW / (targetDur * 1.08)));
    useAnimationStore.setState({ zoomPxPerSec: nextZoom, scrollX: 0 });
  }, [duration, rulerWidth]);

  const fitRef = useRef(fitTimelineView);
  fitRef.current = fitTimelineView;

  // Non-passive wheel listeners: Ctrl+wheel zooms time around cursor X, Shift+wheel / deltaX pans horizontally; regular vertical wheel scrolls tracks natively.
  useEffect(() => {
    const onTimeWheel = (e: WheelEvent) => {
      const target = e.currentTarget as HTMLElement | null;
      if (!target) return;
      const st = useAnimationStore.getState();

      if (e.ctrlKey || e.metaKey) {
        e.preventDefault();
        const rect = target.getBoundingClientRect();
        const lx = e.clientX - rect.left;
        const curZoom = st.zoomPxPerSec;
        const curScroll = st.scrollX;
        const anchorT = (lx - 12 + curScroll) / curZoom;
        const clampedDelta = Math.max(-180, Math.min(180, e.deltaY));
        const factor = Math.exp(-clampedDelta * 0.0018);
        const nextZoom = Math.max(MIN_ZOOM_PX, Math.min(MAX_ZOOM_PX, curZoom * factor));
        const nextScroll = Math.max(0, anchorT * nextZoom - lx + 12);
        useAnimationStore.setState({ zoomPxPerSec: nextZoom, scrollX: nextScroll });
        return;
      }

      if (e.shiftKey || Math.abs(e.deltaX) > Math.abs(e.deltaY)) {
        e.preventDefault();
        const delta = Math.abs(e.deltaX) > Math.abs(e.deltaY) ? e.deltaX : e.deltaY;
        st.setScrollX(st.scrollX + delta);
      }
    };

    const rulerEl = rulerHostRef.current;
    const lanesEl = dopeLanesRef.current;
    rulerEl?.addEventListener('wheel', onTimeWheel, { passive: false });
    lanesEl?.addEventListener('wheel', onTimeWheel, { passive: false });
    return () => {
      rulerEl?.removeEventListener('wheel', onTimeWheel);
      lanesEl?.removeEventListener('wheel', onTimeWheel);
    };
  }, [hasDoc, filteredTracks.length]);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.isComposing || e.keyCode === 229 || e.defaultPrevented) return;
      if (
        useEditorStore.getState().activeKind !== 'anim'
        || Boolean(window.document.querySelector('[role="dialog"][aria-modal="true"]'))
        || e.target instanceof HTMLInputElement
        || e.target instanceof HTMLTextAreaElement
        || e.target instanceof HTMLSelectElement
        || (e.target instanceof HTMLElement && e.target.isContentEditable)
      ) return;
      if (e.code === 'Space' && !e.repeat) {
        e.preventDefault();
        useAnimationStore.getState().togglePlay();
      } else if (e.altKey && !e.ctrlKey && !e.metaKey && (e.key === 'ArrowLeft' || e.key === 'ArrowRight')) {
        const keys = useAnimationStore.getState().selectedKeys;
        const curDoc = useEditorStore.getState().document as AnimationClipData | null;
        if (!keys.length || !curDoc) return;
        e.preventDefault();
        const deltaF = e.key === 'ArrowRight' ? 1 : -1;
        let minF = Infinity;
        for (const r of keys) {
          const k = curDoc.tracks?.[r.trackIndex]?.curve?.keys?.[r.keyIndex];
          if (k) minF = Math.min(minF, secToFrame(k.t));
        }
        if (deltaF < 0 && (!Number.isFinite(minF) || minF <= 0)) return;
        let nextSel = keys;
        useEditorStore.getState().updateDocument<AnimationClipData>((p) => {
          const res = moveKeyframesByDelta(p, keys, deltaF);
          nextSel = res.nextRefs;
          return res.nextClip;
        }, { recordUndo: true });
        useAnimationStore.getState().setSelectedKeys(nextSel);
        requestViewportRedraw();
      } else if (!e.ctrlKey && !e.metaKey && !e.altKey && (e.key === ',' || e.key === 'ArrowLeft')) {
        e.preventDefault();
        useAnimationStore.getState().stepFrame(-1);
      } else if (!e.ctrlKey && !e.metaKey && !e.altKey && (e.key === '.' || e.key === 'ArrowRight')) {
        e.preventDefault();
        useAnimationStore.getState().stepFrame(1);
      } else if (!e.ctrlKey && !e.metaKey && !e.altKey && e.key === 'Home') {
        e.preventDefault();
        useAnimationStore.getState().resetToStart();
      } else if (!e.ctrlKey && !e.metaKey && !e.altKey && (e.key === 'f' || e.key === 'F')) {
        e.preventDefault();
        fitRef.current();
      } else if (e.key === 'Delete' || e.key === 'Backspace') {
        const keys = useAnimationStore.getState().selectedKeys;
        if (!keys.length) return;
        e.preventDefault();
        useEditorStore.getState().updateDocument<AnimationClipData>((p) => deleteKeyframes(p, keys));
        useAnimationStore.getState().setSelectedKeys([]);
        requestViewportRedraw();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);

  const addTracks = useCallback((items: readonly TrackAddRequest[]): string | null => {
    const curDoc = useEditorStore.getState().document as AnimationClipData | null;
    const curTracks = curDoc?.tracks ?? [];
    const existing = new Set(curTracks.map((t) => t.property));
    const toAdd: TrackAddRequest[] = [];
    for (const item of items) {
      const clean = item.property.trim();
      if (!clean || existing.has(clean)) continue;
      existing.add(clean);
      toAdd.push({ property: clean, type: item.type });
    }
    if (toAdd.length === 0) {
      if (items.length === 1) {
        const clean = items[0].property.trim();
        return clean ? `轨道 ${clean} 已存在` : '请输入属性 ID';
      }
      return '没有可添加的新轨道';
    }
    const t0 = frameToSec(secToFrame(useAnimationStore.getState().currentTime));
    const firstIdx = curTracks.length;
    const newTracks: AnimationTrackData[] = toAdd.map(({ property: clean, type }) => {
      const discrete = type === 'bool' || type === 'int' || type === 'string' || type === 'CompositeArmStretchAmount';
      return {
        type,
        property: clean,
        curve: {
          keys: [{ t: t0, v: initialTrackValue(clean, type), mode: discrete ? 'Step' : 'Ease', ...(discrete ? {} : { ease: 'InOutQuad' as const }) }],
          preWrap: 'Clamp',
          postWrap: 'Clamp',
        },
      };
    });
    updateDocument<AnimationClipData>((prev) => ({
      ...prev,
      duration: typeof prev.duration === 'number' && prev.duration > 0 ? Math.max(prev.duration, t0) : prev.duration,
      tracks: [...(prev.tracks ?? []), ...newTracks],
    }), { recordUndo: true });
    setSelectedTrackIndex(firstIdx);
    setSelectedKeys(newTracks.map((_, offset) => ({ trackIndex: firstIdx + offset, keyIndex: 0 })));
    requestViewportRedraw();
    return null;
  }, [setSelectedKeys, setSelectedTrackIndex, updateDocument]);

  const addTrack = useCallback((property: string, type: KnownValueType): string | null => (
    addTracks([{ property, type }])
  ), [addTracks]);

  const cleanupEmptyTracks = useCallback(() => {
    const curDoc = useEditorStore.getState().document as AnimationClipData | null;
    const curTracks = curDoc?.tracks ?? [];
    if (!curTracks.some((tr) => (tr.curve?.keys?.length ?? 0) === 0)) return;
    const selectedProp = selectedTrackIndex !== null ? curTracks[selectedTrackIndex]?.property ?? null : null;
    const kept = curTracks.filter((tr) => (tr.curve?.keys?.length ?? 0) > 0);
    updateDocument<AnimationClipData>((prev) => ({
      ...prev,
      tracks: (prev.tracks ?? []).filter((tr) => (tr.curve?.keys?.length ?? 0) > 0),
    }), { recordUndo: true });
    setSelectedKeys([]);
    const nextIdx = selectedProp !== null ? kept.findIndex((tr) => tr.property === selectedProp) : -1;
    setSelectedTrackIndex(nextIdx >= 0 ? nextIdx : null);
    requestViewportRedraw();
  }, [selectedTrackIndex, setSelectedKeys, setSelectedTrackIndex, updateDocument]);

  const removeTrack = useCallback((idx: number) => {
    updateDocument<AnimationClipData>((prev) => ({ ...prev, tracks: (prev.tracks ?? []).filter((_, i) => i !== idx) }));
    setSelectedKeys([]);
    if (selectedTrackIndex === idx) setSelectedTrackIndex(null);
    else if (selectedTrackIndex !== null && selectedTrackIndex > idx) setSelectedTrackIndex(selectedTrackIndex - 1);
    requestViewportRedraw();
  }, [selectedTrackIndex, setSelectedKeys, setSelectedTrackIndex, updateDocument]);

  const clearDisableAndSolo = useCallback(() => {
    useAnimationStore.setState({ mutedTracks: {}, soloTrack: null });
    requestViewportRedraw();
  }, []);

  const handleSelectChannel = useCallback((prop: string, ch: number) => {
    setTrackChannels((prev) => ({ ...prev, [prop]: ch }));
    setCustomYRanges((prev) => ({ ...prev, [prop]: null }));
  }, []);

  const handleChangeCustomY = useCallback((prop: string, range: CurveYRange | null) => {
    setCustomYRanges((prev) => ({ ...prev, [prop]: range }));
  }, []);

  const startHorizontalPan = useCallback((e: React.PointerEvent) => {
    e.preventDefault();
    e.stopPropagation();
    const startX = e.clientX;
    const startScroll = useAnimationStore.getState().scrollX;
    const preventCtx = (ev: MouseEvent) => ev.preventDefault();
    window.addEventListener('contextmenu', preventCtx, true);
    document.body.style.cursor = 'grabbing';
    document.body.style.userSelect = 'none';
    setIsPanning(true);
    bindDrag(
      (ev) => setScrollX(startScroll - (ev.clientX - startX)),
      () => {
        document.body.style.cursor = '';
        document.body.style.userSelect = '';
        setIsPanning(false);
        window.setTimeout(() => window.removeEventListener('contextmenu', preventCtx, true), 0);
      },
    );
  }, [setScrollX]);

  const startTrackReorderDrag = useCallback((e: React.PointerEvent, fromIdx: number) => {
    if (e.button !== 0) return;
    e.stopPropagation();
    e.preventDefault();
    activeReorderCleanupRef.current?.();

    const initEd = useEditorStore.getState();
    const lockedActivePath = initEd.activeAssetPath;
    const lockedHistoryNonce = initEd.historyNonce;
    const startX = e.clientX;
    const startY = e.clientY;
    let latestClientY = startY;
    let activated = false;
    let cancelled = false;
    let latestInsertSlot: number | null = null;
    let hasRenderedDrag = false;
    let lastRenderedSlot: number | null = null;
    let lastRenderedIndicatorY: number | null = null;

    let abortDrag: () => void = () => {};
    const onEscKeyDown = (ev: KeyboardEvent) => {
      if (ev.key !== 'Escape') return;
      ev.preventDefault();
      ev.stopPropagation();
      cancelled = true;
      abortDrag();
    };
    window.addEventListener('keydown', onEscKeyDown, true);

    const recomputePlacement = (clientY: number) => {
      const container = scrollInnerRef.current;
      if (!container) return;
      const placement = computeAnimReorderPlacement(fromIdx, clientY, container);
      latestInsertSlot = placement.insertSlot;
      if (
        !hasRenderedDrag
        || placement.insertSlot !== lastRenderedSlot
        || placement.indicatorY !== lastRenderedIndicatorY
      ) {
        hasRenderedDrag = true;
        lastRenderedSlot = placement.insertSlot;
        lastRenderedIndicatorY = placement.indicatorY;
        if (isMountedRef.current) {
          setReorderDrag({ fromIdx, insertSlot: placement.insertSlot, indicatorY: placement.indicatorY });
        }
      }
    };

    const scrollEl = scrollBodyRef.current;
    const onScroll = () => {
      if (!activated || cancelled) return;
      recomputePlacement(latestClientY);
    };
    scrollEl?.addEventListener('scroll', onScroll, { passive: true });

    abortDrag = bindDrag(
      (ev) => {
        const liveEd = useEditorStore.getState();
        if (liveEd.historyNonce !== lockedHistoryNonce || liveEd.activeAssetPath !== lockedActivePath) {
          cancelled = true;
          abortDrag();
          return;
        }
        latestClientY = ev.clientY;
        if (!activated) {
          if (Math.hypot(ev.clientX - startX, ev.clientY - startY) <= ANIM_REORDER_DRAG_THRESHOLD_PX) return;
          activated = true;
          setAddOpen(false);
          document.body.style.cursor = 'grabbing';
          document.body.style.userSelect = 'none';
        }
        const curScrollEl = scrollBodyRef.current;
        if (curScrollEl) {
          const sr = curScrollEl.getBoundingClientRect();
          if (latestClientY < sr.top + 24) curScrollEl.scrollTop = Math.max(0, curScrollEl.scrollTop - 12);
          else if (latestClientY > sr.bottom - 24) curScrollEl.scrollTop += 12;
        }
        recomputePlacement(latestClientY);
      },
      (ev) => {
        window.removeEventListener('keydown', onEscKeyDown, true);
        scrollEl?.removeEventListener('scroll', onScroll);
        if (activeReorderCleanupRef.current === abortDrag) activeReorderCleanupRef.current = null;
        if (activated) {
          document.body.style.cursor = '';
          document.body.style.userSelect = '';
        }
        if (activated && !cancelled && ev !== null && ev.type === 'pointerup') {
          latestClientY = ev.clientY;
          const container = scrollInnerRef.current;
          if (container) {
            latestInsertSlot = computeAnimReorderPlacement(fromIdx, latestClientY, container).insertSlot;
          }
        }
        if (isMountedRef.current) setReorderDrag(null);
        if (activated && !cancelled && ev !== null && ev.type === 'pointerup' && latestInsertSlot !== null) {
          const curEd = useEditorStore.getState();
          if (curEd.historyNonce !== lockedHistoryNonce || curEd.activeAssetPath !== lockedActivePath) return;
          const curDoc = curEd.activeKind === 'anim' ? (curEd.document as AnimationClipData | null) : null;
          if (!curDoc) return;
          const res = reorderAnimationTracks(curDoc, fromIdx, latestInsertSlot);
          if (!res) return;
          useAnimationStore.getState().remapStateAfterTrackMove(res.indexMap, res.nextClip.tracks.map((t) => t.property));
          updateDocument<AnimationClipData>((prev) => {
            const r = reorderAnimationTracks(prev, fromIdx, latestInsertSlot!);
            return r ? r.nextClip : prev;
          }, { recordUndo: true });
          requestViewportRedraw();
        }
      },
    );
    activeReorderCleanupRef.current = abortDrag;
  }, [updateDocument]);

  if (!doc) {
    return (
      <div className="panel">
        <div className="panel-empty">
          <Text size="xs" c="dimmed">打开 .anim 资产后编辑关键帧与曲线</Text>
        </div>
      </div>
    );
  }

  const timeToX = (t: number) => t * zoomPxPerSec - scrollX + 12;
  const xToTime = (x: number) => Math.max(0, (x - 12 + scrollX) / zoomPxPerSec);
  const { majorFrames, minorFrames } = pickFrameStep(zoomPxPerSec);

  const visibleStartFrame = Math.max(0, Math.floor(xToTime(0) * FPS));
  const visibleEndFrame = Math.ceil(xToTime(Math.max(rulerWidth, lanesWidth) + 64) * FPS);
  const majorTicks: number[] = [];
  const firstMajor = Math.floor(visibleStartFrame / majorFrames) * majorFrames;
  for (let f = firstMajor; f <= visibleEndFrame + majorFrames; f += majorFrames) majorTicks.push(f);

  const minorTicks: number[] = [];
  if (minorFrames > 0) {
    const firstMinor = Math.floor(visibleStartFrame / minorFrames) * minorFrames;
    for (let f = firstMinor; f <= visibleEndFrame + minorFrames; f += minorFrames) {
      if (f % majorFrames !== 0) minorTicks.push(f);
    }
  }

  const getDragStepFrames = (altKey: boolean) => {
    const st = useAnimationStore.getState();
    return st.snapEnabled && !altKey ? st.snapFrames : 1;
  };

  const startScrub = (e: React.PointerEvent, rectLeft: number) => {
    if (e.button === 2 || e.button === 1) {
      startHorizontalPan(e);
      return;
    }
    if (e.button !== 0) return;
    e.preventDefault();
    const apply = (cx: number, altKey: boolean) => setCurrentTime(secToSnappedSec(xToTime(cx - rectLeft), getDragStepFrames(altKey), 0), true);
    apply(e.clientX, e.altKey);
    bindDrag((ev) => apply(ev.clientX, ev.altKey));
  };

  const startDurationDrag = (e: React.PointerEvent) => {
    if (e.button !== 0) return;
    e.stopPropagation();
    e.preventDefault();
    const rectLeft = rulerHostRef.current?.getBoundingClientRect().left ?? 0;
    const initialDur = frameToSec(Math.max(1, secToFrame(duration)));
    let latestDur = initialDur;
    document.body.style.cursor = 'ew-resize';
    document.body.style.userSelect = 'none';
    setDraftDuration(initialDur);

    bindDrag(
      (ev) => {
        const rawT = xToTime(ev.clientX - rectLeft);
        const stepF = getDragStepFrames(ev.altKey || ev.shiftKey);
        latestDur = frameToSec(snapFrame(rawT * FPS, stepF, 1));
        setDraftDuration(latestDur);
      },
      () => {
        document.body.style.cursor = '';
        document.body.style.userSelect = '';
        setDraftDuration(null);
        if (secToFrame(latestDur) !== secToFrame(initialDur)) {
          updateDocument<AnimationClipData>((prev) => ({ ...prev, duration: latestDur }), { recordUndo: true });
          requestViewportRedraw();
        }
      },
    );
  };

  const startWorkEdgeDrag = (e: React.PointerEvent, edge: 'start' | 'end', rectLeft: number) => {
    if (e.button !== 0) return;
    e.stopPropagation();
    e.preventDefault();
    bindDrag((ev) => {
      const f = snapFrame(xToTime(ev.clientX - rectLeft) * FPS, getDragStepFrames(ev.altKey), 0);
      const s = useAnimationStore.getState();
      setWorkArea(edge === 'start'
        ? { workStart: frameToSec(Math.min(f, Math.max(0, secToFrame(s.workEnd) - 1))) }
        : { workEnd: frameToSec(Math.max(f, secToFrame(s.workStart) + 1)) });
    });
  };

  const startKeyDrag = (e: React.PointerEvent, dragRefs: KeyRef[], primaryRef?: KeyRef) => {
    e.stopPropagation();
    e.preventDefault();
    const startX = e.clientX;
    const baseClip = useEditorStore.getState().document as AnimationClipData;
    const anchorRef = primaryRef ?? dragRefs[0];
    const anchorKey = anchorRef ? baseClip.tracks?.[anchorRef.trackIndex]?.curve?.keys?.[anchorRef.keyIndex] : undefined;
    const anchorStartFrame = anchorKey ? secToFrame(anchorKey.t) : 0;
    let minSelFrame = Infinity;
    for (const r of dragRefs) {
      const k = baseClip.tracks?.[r.trackIndex]?.curve?.keys?.[r.keyIndex];
      if (k) minSelFrame = Math.min(minSelFrame, secToFrame(k.t));
    }
    if (!Number.isFinite(minSelFrame)) minSelFrame = 0;
    let recorded = false;
    setDraggingKey(true);
    bindDrag(
      (ev) => {
        const dx = ev.clientX - startX;
        if (!recorded && Math.abs(dx) < 3) return;
        const stepF = getDragStepFrames(ev.altKey);
        const targetFrame = snapFrame(anchorStartFrame + (dx / zoomPxPerSec) * FPS, stepF, 0);
        const deltaFrames = Math.max(-minSelFrame, targetFrame - anchorStartFrame);
        const { nextClip, nextRefs } = moveKeyframesByDelta(baseClip, dragRefs, deltaFrames);
        updateDocument<AnimationClipData>(() => nextClip, { recordUndo: !recorded });
        recorded = true;
        setSelectedKeys(nextRefs);
        requestViewportRedraw();
      },
      () => setDraggingKey(false),
    );
  };

  const onLanePointerDown = (e: React.PointerEvent<HTMLDivElement>) => {
    if (e.button === 2 || e.button === 1) {
      startHorizontalPan(e);
      return;
    }
    if (e.button !== 0) return;
    const host = e.currentTarget;
    const rect = host.getBoundingClientRect();
    const x0 = e.clientX - rect.left;
    const y0 = e.clientY - rect.top;
    if (!e.shiftKey && !e.ctrlKey) setSelectedKeys([]);
    setMarquee({ x0, y0, x1: x0, y1: y0 });
    bindDrag(
      (ev) => {
        const r = host.getBoundingClientRect();
        setMarquee({ x0, y0, x1: ev.clientX - r.left, y1: ev.clientY - r.top });
      },
      (ev) => {
        setMarquee(null);
        if (!ev) return;
        const r = host.getBoundingClientRect();
        const x1 = ev.clientX - r.left;
        const y1 = ev.clientY - r.top;
        if (Math.hypot(x1 - x0, y1 - y0) < 4) return;
        const minX = Math.min(x0, x1);
        const maxX = Math.max(x0, x1);
        const minY = Math.min(y0, y1);
        const maxY = Math.max(y0, y1);
        const picked: KeyRef[] = [];
        for (const { tr, ti, rowCenterY } of rowLayouts) {
          if (rowCenterY >= minY && rowCenterY <= maxY) {
            (tr.curve?.keys ?? []).forEach((k, ki) => {
              const kx = timeToX(k.t);
              if (kx >= minX && kx <= maxX) picked.push({ trackIndex: ti, keyIndex: ki });
            });
          }
        }
        setSelectedKeys(picked);
      },
    );
  };

  const insertKeyOnRow = (e: React.MouseEvent<HTMLDivElement>, tr: AnimationTrackData) => {
    const t = secToSnappedSec(xToTime(e.clientX - e.currentTarget.getBoundingClientRect().left), snapEnabled ? snapFrames : 1, 0);
    updateDocument<AnimationClipData>((p) => {
      const r = upsertTrackKeyframe(p, tr.property, tr.type, t, evaluateTrack(tr, t));
      setSelectedTrackIndex(r.trackIndex);
      setSelectedKeys([{ trackIndex: r.trackIndex, keyIndex: r.keyIndex }]);
      return r.nextClip;
    });
    requestViewportRedraw();
  };

  return (
    <div className="panel">
      {/* Single-line Top Transport & View Toolbar */}
      <div className="panel-toolbar anim-toolbar-singleline">
        <Group gap={2} wrap="nowrap" style={{ flexShrink: 0 }}>
          <Tooltip label="回到起点 (Home)">
            <ActionIcon variant="default" onClick={resetToStart} aria-label="回到起点">
              <SkipBack size={13} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label="上一帧 (, / ←) · -1/60s">
            <ActionIcon variant="default" onClick={() => stepFrame(-1)} aria-label="上一帧">
              <StepBack size={13} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label={playing ? '暂停 (Space)' : '播放 (Space)'}>
            <ActionIcon
              variant={playing ? 'filled' : 'default'}
              color={playing ? 'indigo' : undefined}
              onClick={togglePlay}
              aria-label="播放 / 暂停"
            >
              {playing ? <Pause size={13} /> : <Play size={13} />}
            </ActionIcon>
          </Tooltip>
          <Tooltip label="下一帧 (. / →) · +1/60s">
            <ActionIcon variant="default" onClick={() => stepFrame(1)} aria-label="下一帧">
              <StepForward size={13} />
            </ActionIcon>
          </Tooltip>
        </Group>

        <Group gap={4} wrap="nowrap" style={{ flexShrink: 0 }}>
          <FrameNumberInput
            w={56}
            hideControls
            showSecHint={false}
            valueSec={currentTime}
            onChangeSec={(sec) => setCurrentTime(sec, true)}
            ariaLabel="当前时间帧"
          />
          <Text size="xs" ff="monospace" c="dimmed" style={{ whiteSpace: 'nowrap', fontSize: 11 }}>
            /{formatFrame(secToFrame(effectiveDuration))} ({formatSecShort(currentTime)}/{formatSecShort(effectiveDuration)})
          </Text>
        </Group>

        <Tooltip label="切换循环模式 (Clamp / Loop)">
          <Button
            variant={safeWrap === 'Loop' ? 'light' : 'default'}
            color={safeWrap === 'Loop' ? 'indigo' : undefined}
            px={6}
            style={{ flexShrink: 0 }}
            onClick={() => updateDocument<AnimationClipData>((p) => ({ ...p, wrap: safeWrap === 'Loop' ? 'Clamp' : 'Loop' }))}
          >
            {safeWrap}
          </Button>
        </Tooltip>

        <Select
          w={64}
          allowDeselect={false}
          withCheckIcon={false}
          rightSectionWidth={18}
          data={SPEEDS}
          value={String(speed)}
          style={{ flexShrink: 0 }}
          styles={{ input: { fontFamily: 'var(--font-mono)', paddingLeft: 6, paddingRight: 18 } }}
          comboboxProps={{ width: 80, zIndex: 1300, shadow: 'sm' }}
          onChange={(val) => { if (val) setSpeed(Number(val)); }}
          aria-label="播放倍速"
        />

        <Divider orientation="vertical" h={14} style={{ flexShrink: 0 }} />

        <Group gap={3} wrap="nowrap" style={{ flexShrink: 0 }}>
          <Tooltip label="帧网格吸附（拖动时按住 Alt 临时切回 1f）">
            <Button
              variant={snapEnabled ? 'light' : 'default'}
              color={snapEnabled ? 'indigo' : undefined}
              px={6}
              leftSection={<Magnet size={11} />}
              onClick={() => setSnapEnabled(!snapEnabled)}
            >
              吸附
            </Button>
          </Tooltip>
          <Tooltip label="吸附帧步长">
            <Select
              w={58}
              disabled={!snapEnabled}
              allowDeselect={false}
              withCheckIcon={false}
              rightSectionWidth={18}
              data={SNAP_FRAME_DATA}
              value={String(snapFrames)}
              styles={{ input: { fontFamily: 'var(--font-mono)', paddingLeft: 6, paddingRight: 18 } }}
              comboboxProps={{ width: 72, zIndex: 1300, shadow: 'sm' }}
              onChange={(val) => { if (val) setSnapFrames(Number(val)); }}
              aria-label="吸附帧步长"
            />
          </Tooltip>
        </Group>

        <Divider orientation="vertical" h={14} style={{ flexShrink: 0 }} />

        <Group gap={3} wrap="nowrap" style={{ flexShrink: 0 }}>
          <Tooltip label="局部循环：仅循环预览指定起止帧区间">
            <Button
              variant={workAreaEnabled ? 'light' : 'default'}
              color={workAreaEnabled ? 'indigo' : undefined}
              px={6}
              leftSection={<Repeat size={11} />}
              onClick={() => setWorkArea({ workAreaEnabled: !workAreaEnabled, workStart, workEnd: secToFrame(workEnd) > secToFrame(workStart) ? workEnd : duration })}
            >
              局部循环
            </Button>
          </Tooltip>
          {workAreaEnabled && (
            <>
              <FrameNumberInput
                w={50}
                minFrames={0}
                hideControls
                showSecHint={false}
                valueSec={workStart}
                onChangeSec={(sec) => setWorkArea({ workStart: sec })}
                ariaLabel="局部循环起点帧"
              />
              <Text size="xs" c="dimmed">-</Text>
              <FrameNumberInput
                w={50}
                minFrames={secToFrame(workStart) + 1}
                hideControls
                showSecHint={false}
                valueSec={workEnd}
                onChangeSec={(sec) => setWorkArea({ workEnd: sec })}
                ariaLabel="局部循环终点帧"
              />
              <Text size="xs" ff="monospace" c="dimmed" style={{ whiteSpace: 'nowrap', fontSize: 10.5 }}>
                ({formatSecShort(workStart)}-{formatSecShort(workEnd)})
              </Text>
            </>
          )}
        </Group>

        <div style={{ flex: 1, minWidth: 4 }} />

        <Tooltip label="收起态在轨道行内显示归一化走势底纹">
          <Switch
            size="xs"
            color="indigo"
            checked={showNormalizedCurves}
            onChange={(e) => setShowNormalizedCurves(e.currentTarget.checked)}
            label="归一曲线"
            style={{ flexShrink: 0 }}
            styles={{
              body: { alignItems: 'center' },
              label: { paddingLeft: 4, fontSize: 11, color: 'var(--text-muted)', whiteSpace: 'nowrap', cursor: 'pointer' },
              track: { cursor: 'pointer' },
            }}
          />
        </Tooltip>

        <Tooltip label="适配全部动画区域 (F)">
          <Button
            variant="default"
            px={6}
            style={{ flexShrink: 0 }}
            leftSection={<Maximize2 size={11} />}
            onClick={fitTimelineView}
          >
            适配
          </Button>
        </Tooltip>

        <Group gap={2} wrap="nowrap" style={{ flexShrink: 0 }}>
          <Tooltip label="水平缩小">
            <ActionIcon variant="default" onClick={() => setZoomPxPerSec(zoomPxPerSec / 1.25)} aria-label="水平缩小">
              <ZoomOut size={12} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label="水平放大">
            <ActionIcon variant="default" onClick={() => setZoomPxPerSec(zoomPxPerSec * 1.25)} aria-label="水平放大">
              <ZoomIn size={12} />
            </ActionIcon>
          </Tooltip>
        </Group>
      </div>

      {/* Unified Track + Inline Curve Workspace */}
      <div style={{ flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column', overflow: 'hidden', background: '#FFFFFF' }}>
        {/* Fixed Header Row: Track Search/+ Controls + 60fps Frame Ruler */}
        <div style={{ display: 'flex', flexShrink: 0, height: RULER_H }}>
          <div
            style={{
              width: HEADER_W,
              height: RULER_H,
              flexShrink: 0,
              display: 'flex',
              alignItems: 'center',
              gap: 3,
              padding: '0 5px',
              borderRight: '1px solid var(--border)',
              borderBottom: '1px solid var(--border)',
              background: '#F5F5F7',
            }}
          >
            <div style={{ position: 'relative', flex: 1, minWidth: 0, display: 'flex', alignItems: 'center' }}>
              <Search size={11} color="var(--text-dim)" style={{ position: 'absolute', left: 5, pointerEvents: 'none' }} />
              <input
                type="text"
                className="anim-track-search"
                placeholder="过滤轨道..."
                value={searchQuery}
                onChange={(e) => setSearchQuery(e.currentTarget.value)}
                aria-label="过滤轨道"
              />
              {searchQuery && (
                <button
                  type="button"
                  onClick={() => setSearchQuery('')}
                  aria-label="清除搜索"
                  style={{
                    position: 'absolute', right: 3, width: 15, height: 15, padding: 0, border: 'none',
                    background: 'transparent', color: 'var(--text-dim)', display: 'inline-flex',
                    alignItems: 'center', justifyContent: 'center', cursor: 'pointer',
                  }}
                >
                  <X size={10} />
                </button>
              )}
            </div>

            <Menu position="bottom-end" offset={4} width={220}>
              <Menu.Target>
                <Tooltip label="快捷预设与轨道管理">
                  <ActionIcon variant="default" w={20} h={20} aria-label="快捷预设与轨道管理">
                    <ChevronDown size={11} />
                  </ActionIcon>
                </Tooltip>
              </Menu.Target>
              <Menu.Dropdown>
                <Menu.Label>快捷添加常用轨道</Menu.Label>
                {QUICK_MENU_PRESETS.map((p) => {
                  const exists = tracks.some((t) => t.property === p.property);
                  return (
                    <Menu.Item
                      key={p.property}
                      disabled={exists}
                      leftSection={<span style={{ width: 7, height: 7, borderRadius: '50%', background: trackColor(p.type), display: 'inline-block' }} />}
                      rightSection={<Text size="xs" ff="monospace" c="dimmed" style={{ fontSize: 10 }}>{shortPropertyTypeLabel(p.type)}</Text>}
                      onClick={() => { addTrack(p.property, p.type); }}
                    >
                      <Text size="xs" ff="monospace">{p.property}</Text>
                    </Menu.Item>
                  );
                })}
                {(anyDisabled || soloTrack) && (
                  <>
                    <Menu.Divider />
                    <Menu.Item leftSection={<RotateCcw size={12} />} onClick={clearDisableAndSolo}>
                      重置全部禁用 / 独奏
                    </Menu.Item>
                  </>
                )}
              </Menu.Dropdown>
            </Menu>

            <Tooltip label={emptyTrackCount > 0 ? `清理无关键帧的空轨道 (${emptyTrackCount} 条)` : '清理无关键帧的空轨道'}>
              <ActionIcon
                variant="default"
                w={20}
                h={20}
                disabled={emptyTrackCount === 0}
                onClick={cleanupEmptyTracks}
                aria-label="清理无关键帧的空轨道"
              >
                <Eraser size={11} />
              </ActionIcon>
            </Tooltip>

            <Tooltip label="添加属性轨道">
              <ActionIcon variant="filled" color="indigo" w={20} h={20} onClick={() => setAddOpen(true)} aria-label="添加属性轨道">
                <Plus size={12} />
              </ActionIcon>
            </Tooltip>
          </div>

          <div style={{ flex: 1, minWidth: 0, overflow: 'hidden' }}>
            <div
              ref={rulerHostRef}
              style={{
                position: 'relative',
                width: '100%',
                height: RULER_H,
                flexShrink: 0,
                background: '#F5F5F7',
                borderBottom: '1px solid var(--border)',
                cursor: isPanning ? 'grabbing' : 'ew-resize',
                overflow: 'hidden',
              }}
              onContextMenu={(e) => e.preventDefault()}
              onPointerDown={(e) => startScrub(e, e.currentTarget.getBoundingClientRect().left)}
            >
              {/* Clip Duration Fill + Dashed End Edge */}
              <div
                style={{
                  position: 'absolute', top: 0, bottom: 0, left: timeToX(0),
                  width: Math.max(1, effectiveDuration * zoomPxPerSec),
                  background: 'rgba(63, 81, 181, 0.06)',
                  borderRight: '1px dashed rgba(63, 81, 181, 0.5)',
                  pointerEvents: 'none',
                }}
              />

              {/* Local Loop Range Overlay */}
              {workAreaEnabled && (
                <div
                  style={{
                    position: 'absolute', top: 0, bottom: 0, left: timeToX(workStart),
                    width: Math.max(4, (workEnd - workStart) * zoomPxPerSec),
                    background: 'rgba(63, 81, 181, 0.16)', borderTop: '2px solid #3F51B5',
                  }}
                >
                  <div
                    onPointerDown={(e) => startWorkEdgeDrag(e, 'start', e.currentTarget.parentElement!.parentElement!.getBoundingClientRect().left)}
                    style={{ position: 'absolute', left: -3, top: 0, bottom: 0, width: 7, cursor: 'ew-resize', background: '#3F51B5', opacity: 0.9 }}
                    title={`局部循环起点 ${formatFrameWithSec(secToFrame(workStart))}`}
                  />
                  <div
                    onPointerDown={(e) => startWorkEdgeDrag(e, 'end', e.currentTarget.parentElement!.parentElement!.getBoundingClientRect().left)}
                    style={{ position: 'absolute', right: -3, top: 0, bottom: 0, width: 7, cursor: 'ew-resize', background: '#3F51B5', opacity: 0.9 }}
                    title={`局部循环终点 ${formatFrameWithSec(secToFrame(workEnd))}`}
                  />
                </div>
              )}

              {/* 60fps Minor & Major Frame Ticks */}
              {minorTicks.map((f) => (
                <div
                  key={`m-${f}`}
                  style={{
                    position: 'absolute', left: timeToX(f / FPS), bottom: 0, width: 1, height: 4,
                    background: 'rgba(33, 33, 33, 0.14)', pointerEvents: 'none',
                  }}
                />
              ))}
              {majorTicks.map((f) => (
                <div key={f} style={{ position: 'absolute', left: timeToX(f / FPS), top: 0, bottom: 0, pointerEvents: 'none' }}>
                  <div style={{ position: 'absolute', bottom: 0, width: 1, height: 9, background: 'rgba(33, 33, 33, 0.28)' }} />
                  <span className="input-mono" style={{ position: 'absolute', left: 3, top: 3, fontSize: 10, color: '#616161', whiteSpace: 'nowrap' }}>
                    {formatFrameTick(f, majorFrames)}
                  </span>
                </div>
              ))}

              {/* Draggable Clip Duration End-Flag Handle */}
              <div
                className="anim-duration-handle"
                data-dragging={draftDuration !== null ? 'true' : undefined}
                style={{ left: timeToX(effectiveDuration) - 5 }}
                title={`拖动调整动画时长 (当前 ${formatFrameWithSec(secToFrame(effectiveDuration))})`}
                onPointerDown={startDurationDrag}
              />

              {draftDuration !== null && (
                <div
                  className="anim-duration-hud"
                  style={{ left: Math.max(8, Math.min(rulerWidth - 110, timeToX(effectiveDuration) + 10)) }}
                >
                  {formatFrameWithSec(secToFrame(effectiveDuration))}
                </div>
              )}

              {/* Red Playhead Triangle */}
              <div
                style={{
                  position: 'absolute', left: timeToX(currentTime) - 5, bottom: 0, width: 0, height: 0,
                  borderLeft: '5px solid transparent', borderRight: '5px solid transparent', borderTop: '8px solid #D32F2F',
                  pointerEvents: 'none', zIndex: 7,
                }}
              />
            </div>
          </div>
        </div>

        {/* Single Unified Vertical Scroll Area for Track Labels + Inline Curve Drawers */}
        <div ref={scrollBodyRef} style={{ flex: 1, minHeight: 0, overflowY: 'auto', overflowX: 'hidden', position: 'relative', background: '#FAFBFD' }}>
          {tracks.length === 0 ? (
            <div className="panel-empty" style={{ minHeight: 110 }}>
              <Text size="xs" c="dimmed">暂无属性轨道</Text>
              <Button variant="filled" color="indigo" leftSection={<Plus size={12} />} onClick={() => setAddOpen(true)}>
                添加第一条轨道
              </Button>
            </div>
          ) : filteredTracks.length === 0 ? (
            <div className="panel-empty" style={{ minHeight: 110 }}>
              <Text size="xs" c="dimmed">无匹配「{searchQuery}」的轨道</Text>
              <Button variant="default" onClick={() => setSearchQuery('')}>清除过滤</Button>
            </div>
          ) : (
            <div ref={scrollInnerRef} style={{ position: 'relative', display: 'flex', minHeight: '100%' }}>
              {/* Left Column: Track Header Rows + Expanded Inline Curve Headers */}
              <div style={{ width: HEADER_W, flexShrink: 0, borderRight: '1px solid var(--border)', background: '#FFFFFF' }}>
                {rowLayouts.map(({ tr, ti, expanded }) => {
                  const disabled = Boolean(mutedTracks[tr.property]);
                  const solo = soloTrack === tr.property;
                  const active = selectedTrackIndex === ti;
                  const boneMatch = tr.property.match(/^([^.]+)\.(Position|Rotation|Scale)$/);
                  const dimmed = soloTrack ? !solo : disabled;
                  const activeCh = trackChannels[tr.property] ?? 0;
                  const isAnimReorderBlocked = searchQuery.trim().length > 0;
                  const showAnimGrip = tracks.length > 1;
                  const isAnimDragSource = reorderDrag?.fromIdx === ti;

                  return (
                    <div key={`${tr.property}-${ti}`} data-reorder-anim-track={ti}>
                      <div
                        className={`tree-row anim-track-row${active ? ' active' : ''}${isAnimDragSource ? ' anim-reorder-source' : ''}`}
                        style={{
                          height: ROW_H,
                          paddingLeft: showAnimGrip ? 2 : 3,
                          paddingRight: 4,
                          gap: 3,
                          borderBottom: '1px solid var(--border-subtle)',
                          opacity: dimmed ? 0.45 : 1,
                          transition: 'opacity 120ms ease',
                        }}
                        onClick={() => setSelectedTrackIndex(ti)}
                        onDoubleClick={() => toggleExpandTrack(tr.property)}
                        onMouseEnter={() => { if (boneMatch) setHoveredBoneName(boneMatch[1]); }}
                        onMouseLeave={() => { if (boneMatch) setHoveredBoneName(null); }}
                      >
                        {showAnimGrip && (
                          <span
                            className={`anim-drag-handle${isAnimReorderBlocked ? ' disabled' : ''}${isAnimDragSource ? ' dragging' : ''}`}
                            title={isAnimReorderBlocked ? '清空搜索过滤后可拖拽排序' : '上下拖拽调整属性轨顺序'}
                            onClick={(e) => e.stopPropagation()}
                            onDoubleClick={(e) => e.stopPropagation()}
                            onPointerDown={(e) => {
                              e.stopPropagation();
                              if (!isAnimReorderBlocked) startTrackReorderDrag(e, ti);
                            }}
                          >
                            <GripVertical size={10.5} />
                          </span>
                        )}
                        <Tooltip label={expanded ? '收起内联曲线' : '展开内联曲线 (双击轨道头)'}>
                          <ActionIcon
                            variant="subtle"
                            color={expanded ? 'indigo' : 'gray'}
                            w={16}
                            h={16}
                            style={{ flexShrink: 0 }}
                            onClick={(e) => { e.stopPropagation(); toggleExpandTrack(tr.property); }}
                            onDoubleClick={(e) => e.stopPropagation()}
                            aria-label={expanded ? '收起内联曲线' : '展开内联曲线'}
                          >
                            {expanded ? <ChevronDown size={11} /> : <ChevronRight size={11} />}
                          </ActionIcon>
                        </Tooltip>
                        <span style={{ width: 6, height: 6, borderRadius: '50%', background: trackColor(tr.type), flexShrink: 0 }} />
                        <span
                          className="tree-label input-mono"
                          style={{ fontSize: 11 }}
                          title={`${tr.property} (${tr.type}) · ${tr.curve?.keys?.length ?? 0} 帧 · 双击展开曲线`}
                        >
                          {tr.property}
                        </span>
                        <Group
                          gap={1}
                          wrap="nowrap"
                          style={{ flexShrink: 0 }}
                          onClick={(e) => e.stopPropagation()}
                          onDoubleClick={(e) => e.stopPropagation()}
                        >
                          <Tooltip label={disabled ? '启用轨道' : '禁用轨道'}>
                            <ActionIcon
                              variant={disabled ? 'light' : 'subtle'}
                              color={disabled ? 'red' : 'gray'}
                              w={17}
                              h={17}
                              onClick={() => toggleMuteTrack(tr.property)}
                              aria-label={disabled ? '启用轨道' : '禁用轨道'}
                            >
                              {disabled ? <EyeOff size={10.5} /> : <Eye size={10.5} />}
                            </ActionIcon>
                          </Tooltip>
                          <Tooltip label={solo ? '取消独奏' : '独奏 (Solo)'}>
                            <ActionIcon
                              variant={solo ? 'light' : 'subtle'}
                              color={solo ? 'indigo' : 'gray'}
                              w={17}
                              h={17}
                              className="input-mono"
                              style={{ fontSize: 9.5, fontWeight: 700 }}
                              onClick={() => toggleSoloTrack(tr.property)}
                              aria-label={solo ? '取消独奏' : '独奏'}
                            >
                              S
                            </ActionIcon>
                          </Tooltip>
                          <Tooltip label="删除轨道">
                            <ActionIcon
                              variant="subtle"
                              color="red"
                              w={17}
                              h={17}
                              className="anim-track-del"
                              onClick={() => removeTrack(ti)}
                              aria-label="删除轨道"
                            >
                              <Trash2 size={10.5} />
                            </ActionIcon>
                          </Tooltip>
                        </Group>
                      </div>

                      {expanded && (
                        <InlineCurveHeader
                          clipKey={activeAssetPath ?? ''}
                          track={tr}
                          trackIndex={ti}
                          currentTime={currentTime}
                          activeChannel={activeCh}
                          selectedKeys={selectedKeys}
                          dimmed={dimmed}
                          onMutateDoc={updateDocument}
                          onAfterMutate={requestViewportRedraw}
                          onSelectChannel={(ch) => handleSelectChannel(tr.property, ch)}
                          onFitY={() => handleChangeCustomY(tr.property, null)}
                        />
                      )}
                    </div>
                  );
                })}
              </div>

              {/* Right Column: Shared Time Grid + Keyframe Lanes + Inline Curve Canvases */}
              <div
                ref={dopeLanesRef}
                style={{
                  flex: 1,
                  minWidth: 0,
                  position: 'relative',
                  overflow: 'hidden',
                  background: '#FAFBFD',
                  cursor: isPanning ? 'grabbing' : undefined,
                }}
                onContextMenu={(e) => e.preventDefault()}
                onPointerDown={onLanePointerDown}
              >
                {/* Shared Vertical 60fps Frame Gridlines */}
                {majorTicks.map((f) => (
                  <div
                    key={f}
                    style={{
                      position: 'absolute', left: timeToX(f / FPS), top: 0, bottom: 0, width: 1,
                      background: 'rgba(15, 23, 42, 0.055)', pointerEvents: 'none', zIndex: 0,
                    }}
                  />
                ))}

                {/* Shared Local Loop Tint */}
                {workAreaEnabled && (
                  <div
                    style={{
                      position: 'absolute', left: timeToX(workStart),
                      width: Math.max(2, (workEnd - workStart) * zoomPxPerSec),
                      top: 0, bottom: 0, background: 'rgba(63, 81, 181, 0.045)', pointerEvents: 'none', zIndex: 0,
                    }}
                  />
                )}

                {/* Shared Clip Duration Dashed Line */}
                <div
                  style={{
                    position: 'absolute', left: timeToX(effectiveDuration), top: 0, bottom: 0,
                    borderLeft: '1px dashed rgba(63, 81, 181, 0.4)', pointerEvents: 'none', zIndex: 2,
                  }}
                />

                {rowLayouts.map(({ tr, ti, expanded }, rowIdx) => {
                  const disabled = Boolean(mutedTracks[tr.property]);
                  const solo = soloTrack === tr.property;
                  const dimmed = soloTrack ? !solo : disabled;
                  const activeCh = trackChannels[tr.property] ?? 0;
                  const isAnimLaneDragSource = reorderDrag?.fromIdx === ti;

                  return (
                    <Fragment key={`${tr.property}-${ti}`}>
                      <div
                        className={isAnimLaneDragSource ? 'anim-reorder-source' : undefined}
                        onDoubleClick={(e) => insertKeyOnRow(e, tr)}
                        style={{
                          position: 'relative',
                          height: ROW_H,
                          borderBottom: '1px solid var(--border-subtle)',
                          background: selectedTrackIndex === ti
                            ? 'rgba(63, 81, 181, 0.08)'
                            : (rowIdx % 2 === 0 ? 'rgba(255, 255, 255, 0.68)' : 'transparent'),
                          opacity: dimmed ? 0.45 : 1,
                          transition: 'opacity 120ms ease',
                          zIndex: 1,
                        }}
                      >
                        {showNormalizedCurves && !expanded && (
                          <TrackNormalizedCurve
                            track={tr}
                            duration={effectiveDuration}
                            zoomPxPerSec={zoomPxPerSec}
                            scrollX={scrollX}
                            viewportWidth={lanesWidth}
                          />
                        )}
                        {(tr.curve?.keys ?? []).map((k, ki) => {
                          const ref: KeyRef = { trackIndex: ti, keyIndex: ki };
                          const sel = hasRef(selectedKeys, ref);
                          return (
                            <div
                              key={ki}
                              className="anim-key-diamond"
                              data-dragging={sel && draggingKey ? 'true' : undefined}
                              title={`${tr.property} @ ${formatFrameWithSec(secToFrame(k.t))} (${toUiInterpMode(k)})`}
                              onPointerDown={(e) => {
                                if (e.button !== 0) return;
                                setSelectedTrackIndex(ti);
                                const s = e.shiftKey || e.ctrlKey
                                  ? (sel ? selectedKeys.filter((r) => !sameRef(r, ref)) : [...selectedKeys, ref])
                                  : (sel ? selectedKeys : [ref]);
                                setSelectedKeys(s);
                                if (s.length) startKeyDrag(e, s, ref);
                              }}
                              style={{
                                left: timeToX(k.t) - 4.5,
                                top: ROW_H / 2 - 4.5,
                                background: sel ? '#3F51B5' : trackColor(tr.type),
                                border: sel ? '1.5px solid #1A237E' : '1px solid rgba(255, 255, 255, 0.92)',
                                boxShadow: sel ? '0 0 6px rgba(63, 81, 181, 0.55)' : '0 1px 2px rgba(0, 0, 0, 0.22)',
                              }}
                            />
                          );
                        })}
                      </div>

                      {expanded && (
                        <InlineCurveCanvas
                          clipKey={activeAssetPath ?? ''}
                          doc={doc}
                          track={tr}
                          trackIndex={ti}
                          duration={effectiveDuration}
                          currentTime={currentTime}
                          zoomPxPerSec={zoomPxPerSec}
                          scrollX={scrollX}
                          width={lanesWidth}
                          activeChannel={activeCh}
                          customYRange={customYRanges[tr.property] ?? null}
                          selectedKeys={selectedKeys}
                          dimmed={dimmed}
                          snapFrames={snapEnabled ? snapFrames : 1}
                          onMutateDoc={updateDocument}
                          onAfterMutate={requestViewportRedraw}
                          onChangeCustomYRange={(range) => handleChangeCustomY(tr.property, range)}
                          onSelectTrack={setSelectedTrackIndex}
                          onSelectKeys={setSelectedKeys}
                        />
                      )}
                    </Fragment>
                  );
                })}

                {marquee && (
                  <div
                    style={{
                      position: 'absolute', zIndex: 4, pointerEvents: 'none',
                      left: Math.min(marquee.x0, marquee.x1), top: Math.min(marquee.y0, marquee.y1),
                      width: Math.abs(marquee.x1 - marquee.x0), height: Math.abs(marquee.y1 - marquee.y0),
                      background: 'rgba(63, 81, 181, 0.14)', border: '1px solid #3F51B5',
                    }}
                  />
                )}

                {/* Shared Red Playhead Line across all rows and inline drawers */}
                <div
                  style={{
                    position: 'absolute', left: timeToX(currentTime), top: 0, bottom: 0, width: 1.5,
                    background: '#D32F2F', pointerEvents: 'none', zIndex: 5,
                  }}
                />
              </div>

              {reorderDrag !== null && reorderDrag.indicatorY !== null && (
                <div className="anim-reorder-indicator" style={{ top: reorderDrag.indicatorY }} />
              )}
            </div>
          )}
        </div>
      </div>

      <AnimationAddTrackModal
        opened={addOpen}
        tracks={tracks}
        skelData={skelData}
        onClose={() => setAddOpen(false)}
        onAddTracks={addTracks}
      />
    </div>
  );
}
