import type React from 'react';
import { memo, useEffect, useMemo, useRef, useState } from 'react';
import { Badge, Button, Group, SegmentedControl, Text, Tooltip } from '@mantine/core';
import { Maximize2 } from 'lucide-react';
import { create } from 'zustand';
import { canonicalDocKey, useEditorStore } from '../../store/editorStore';
import {
  COMPOSITE_ARM_STRETCH_VALUES,
  type AnimationClipData, type AnimationTrackData, type KeyframeData,
} from '../../types/assets';
import {
  applyUiInterpMode, evaluateTrack, getNumericChannels, quatToEulerRad, readChannelTangent,
  readChannelValue, toUiInterpMode, trackColor, upsertTrackKeyframe, writeChannelTangent,
  writeChannelValue, type KeyRef, type UiInterpMode,
} from './animationEval';
import { EDITOR_FPS, formatFrameWithSec, frameToSec, secToFrame, snapFrame } from '../../utils/frameTime';
import { remapRecordKeys } from '../../utils/reorder';

export const DRAWER_H = 216;
export const INLINE_DRAWER_H = 150;
export const MIN_DRAWER_H = 96;
export const MAX_DRAWER_H = 480;
const CURVE_PAD_Y = 20;
const COMPACT_CURVE_PAD_Y = 12;
const DISCRETE_PAD_Y = 22;
const COMPACT_DISCRETE_PAD_Y = 14;
const TANGENT_HANDLE_PX = 38;
const MIN_TANGENT_PX = 4;

interface DrawerUiStore {
  heights: Record<string, number>;
  resizingKey: string | null;
  visibleChannels: Record<string, boolean[]>;
  activeChannels: Record<string, number>;
  setHeight: (key: string, height: number) => void;
  setResizingKey: (key: string | null) => void;
  setVisibleChannels: (key: string, mask: boolean[]) => void;
  setActiveChannel: (key: string, ch: number) => void;
  remapDrawerKeys: (mapKey: (key: string) => string) => void;
}

export const useDrawerUiStore = create<DrawerUiStore>((set) => ({
  heights: {},
  resizingKey: null,
  visibleChannels: {},
  activeChannels: {},
  setHeight: (key, height) => {
    const clamped = Math.max(MIN_DRAWER_H, Math.min(MAX_DRAWER_H, Math.round(height)));
    set((s) => (s.heights[key] === clamped ? s : { heights: { ...s.heights, [key]: clamped } }));
  },
  setResizingKey: (resizingKey) => set({ resizingKey }),
  setVisibleChannels: (key, mask) => set((s) => ({ visibleChannels: { ...s.visibleChannels, [key]: mask } })),
  setActiveChannel: (key, ch) => set((s) => (s.activeChannels[key] === ch ? s : { activeChannels: { ...s.activeChannels, [key]: ch } })),
  remapDrawerKeys: (mapKey) => set((s) => {
    const heights = remapRecordKeys(s.heights, mapKey);
    const visibleChannels = remapRecordKeys(s.visibleChannels, mapKey);
    const activeChannels = remapRecordKeys(s.activeChannels, mapKey);
    const resizingKey = s.resizingKey !== null ? mapKey(s.resizingKey) : null;
    if (
      heights === s.heights
      && visibleChannels === s.visibleChannels
      && activeChannels === s.activeChannels
      && resizingKey === s.resizingKey
    ) {
      return s;
    }
    return { heights, visibleChannels, activeChannels, resizingKey };
  }),
}));

export function useDrawerHeights(): Readonly<Record<string, number>> {
  return useDrawerUiStore((s) => s.heights);
}

const INTERP_SEG_DATA: Array<{ value: UiInterpMode; label: string }> = [
  { value: 'Linear', label: 'Linear' },
  { value: 'Step', label: 'Step' },
  { value: 'Cubic', label: 'Cubic' },
  { value: 'Ease', label: 'Ease' },
];

export interface CurveYRange { min: number; max: number; }

export interface CurveTimeTransform {
  toDisplayTime: (animTime: number) => number;
  toAnimTime: (displayTime: number) => number;
  animFrameToDisplayFrame?: (animFrame: number) => number;
  displayFrameToAnimFrame?: (displayFrame: number) => number;
  speedScale: number;
}

export const IDENTITY_TIME_TRANSFORM: CurveTimeTransform = {
  toDisplayTime: (t) => t,
  toAnimTime: (t) => t,
  animFrameToDisplayFrame: (f) => f,
  displayFrameToAnimFrame: (f) => f,
  speedScale: 1,
};

export type MutateAnimDocFn = (
  updater: (prev: AnimationClipData) => AnimationClipData,
  opts?: { recordUndo?: boolean; ownerTabKey?: string },
) => boolean | void;

interface DiscreteLevel { label: string; value: unknown; }

function hasRef(list: KeyRef[], ti: number, ki: number): boolean {
  return list.some((r) => r.trackIndex === ti && r.keyIndex === ki);
}

function bindPointerDrag(onMove: (ev: PointerEvent) => void, onUp?: (ev: PointerEvent | null) => void): () => void {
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

function startDrawerHeightResize(e: React.PointerEvent, drawerKey: string, startH: number): void {
  if (e.button !== 0) return;
  e.stopPropagation();
  e.preventDefault();
  const startY = e.clientY;
  useDrawerUiStore.getState().setResizingKey(drawerKey);
  document.body.style.cursor = 'ns-resize';
  document.body.style.userSelect = 'none';
  bindPointerDrag(
    (ev) => useDrawerUiStore.getState().setHeight(drawerKey, startH + (ev.clientY - startY)),
    () => {
      document.body.style.cursor = '';
      document.body.style.userSelect = '';
      useDrawerUiStore.getState().setResizingKey(null);
    },
  );
}

function computeDefaultVisibleChannels(track: AnimationTrackData, channelCount: number): boolean[] {
  if (channelCount <= 1) return Array(channelCount).fill(true);
  if (track.type === 'quat') {
    let hasX = false;
    let hasY = false;
    for (const k of track.curve?.keys ?? []) {
      const [rx, ry] = quatToEulerRad(k.v);
      if (Math.abs(rx) > 1e-4) hasX = true;
      if (Math.abs(ry) > 1e-4) hasY = true;
    }
    return [hasX, hasY, true];
  }
  return Array(channelCount).fill(true);
}

function resolveVisibleChannels(stored: boolean[] | undefined, track: AnimationTrackData, channelCount: number): boolean[] {
  return stored && stored.length === channelCount ? stored : computeDefaultVisibleChannels(track, channelCount);
}

function resolveActiveChannel(storedActive: number | undefined, visible: readonly boolean[], trackType: AnimationTrackData['type']): number {
  if (storedActive !== undefined && visible[storedActive]) return storedActive;
  if (trackType === 'quat' && visible[2]) return 2;
  const firstVis = visible.findIndex(Boolean);
  return firstVis >= 0 ? firstVis : (trackType === 'quat' ? 2 : 0);
}

// Estimate natural secant slope for non-Hermite keys so handles preview smoothly before drag.
function estimateAutoSlope(tr: AnimationTrackData, keys: readonly KeyframeData[], ki: number, ch: number): number {
  const k = keys[ki];
  if (!k) return 0;
  const kv = readChannelValue(tr.type, k.v, ch);
  const prev = ki > 0 ? keys[ki - 1] : null;
  const next = ki < keys.length - 1 ? keys[ki + 1] : null;
  if (prev && next && next.t > prev.t) {
    return (readChannelValue(tr.type, next.v, ch) - readChannelValue(tr.type, prev.v, ch)) / (next.t - prev.t);
  }
  if (next && next.t > k.t) return (readChannelValue(tr.type, next.v, ch) - kv) / (next.t - k.t);
  if (prev && k.t > prev.t) return (kv - readChannelValue(tr.type, prev.v, ch)) / (k.t - prev.t);
  return 0;
}

function getDiscreteLevels(track: AnimationTrackData): DiscreteLevel[] {
  if (track.type === 'bool') {
    return [{ label: 'false', value: false }, { label: 'true', value: true }];
  }
  if (track.type === 'CompositeArmStretchAmount') {
    return COMPOSITE_ARM_STRETCH_VALUES.map((v) => ({ label: v, value: v }));
  }
  const seen = new Map<string, unknown>();
  for (const k of track.curve?.keys ?? []) {
    const s = String(k.v ?? '');
    if (!seen.has(s)) seen.set(s, k.v ?? '');
  }
  if (seen.size === 0) seen.set('', '');
  return Array.from(seen.entries()).map(([s, v]) => ({ label: s || '(空)', value: v }));
}

function matchDiscreteIndex(levels: DiscreteLevel[], value: unknown): number {
  const idx = levels.findIndex((lv) => lv.value === value || String(lv.value) === String(value));
  return idx >= 0 ? idx : 0;
}

function computeAutoYBounds(track: AnimationTrackData, visibleIndices: readonly number[]): CurveYRange {
  const chList = visibleIndices.length ? visibleIndices : [track.type === 'quat' ? 2 : 0];
  const keys = track.curve?.keys ?? [];
  const vals: number[] = [];
  const pushRaw = (raw: unknown) => {
    for (const c of chList) {
      const v = readChannelValue(track.type, raw, c);
      if (Number.isFinite(v)) vals.push(v);
    }
  };
  for (const k of keys) pushRaw(k.v);
  if (keys.length >= 2) {
    const t0 = keys[0].t;
    const t1 = keys[keys.length - 1].t;
    if (t1 > t0) {
      const probeSteps = 64;
      for (let i = 1; i < probeSteps; i++) {
        pushRaw(evaluateTrack(track, t0 + ((t1 - t0) * i) / probeSteps));
      }
    }
  }
  let minV = vals.length ? Math.min(...vals) : -1;
  let maxV = vals.length ? Math.max(...vals) : 1;
  if (Math.abs(maxV - minV) < 1e-3) {
    const half = track.type === 'color' ? 16 : (track.type === 'angle' || track.type === 'quat' ? 15 : 1);
    minV -= half;
    maxV += half;
  }
  const span = maxV - minV;
  const minPad = track.type === 'int' ? 1 : (track.type === 'color' ? 4 : (track.type === 'angle' || track.type === 'quat' ? 2 : 0.05));
  // ~25% top and bottom breathing room (combined with CURVE_PAD_Y) so points never clip against edges.
  const pad = Math.max(span * 0.35, minPad);
  return { min: minV - pad, max: maxV + pad };
}

export interface InlineCurveHeaderProps {
  clipKey: string;
  track: AnimationTrackData;
  trackIndex: number;
  currentTime: number;
  activeChannel: number;
  selectedKeys: KeyRef[];
  dimmed: boolean;
  defaultHeight?: number;
  onMutateDoc: MutateAnimDocFn;
  onAfterMutate?: () => void;
  timeTransform?: CurveTimeTransform;
  onSelectChannel: (ch: number) => void;
  onFitY: () => void;
}

export const InlineCurveHeader = memo(function InlineCurveHeader({
  clipKey, track, trackIndex, currentTime, activeChannel: _activeChannel, selectedKeys, dimmed, defaultHeight,
  onMutateDoc, onAfterMutate, timeTransform, onSelectChannel, onFitY,
}: InlineCurveHeaderProps) {
  const tx = timeTransform ?? IDENTITY_TIME_TRANSFORM;
  const drawerKey = `${clipKey}::${track.property}`;
  const fallbackH = defaultHeight ?? DRAWER_H;
  const drawerH = useDrawerUiStore((s) => s.heights[drawerKey] ?? fallbackH);
  const isCompactDrawer = drawerH < 132;
  const isResizing = useDrawerUiStore((s) => s.resizingKey === drawerKey);
  const storedVisible = useDrawerUiStore((s) => s.visibleChannels[drawerKey]);
  const storedActive = useDrawerUiStore((s) => s.activeChannels[drawerKey]);

  const channels = useMemo(() => getNumericChannels(track.type), [track.type]);
  const isNumeric = channels.length > 0;
  const visibleMask = useMemo(
    () => resolveVisibleChannels(storedVisible, track, channels.length),
    [storedVisible, track, channels.length],
  );
  const hasAnyVisible = visibleMask.some(Boolean);
  const ch = isNumeric ? resolveActiveChannel(storedActive, visibleMask, track.type) : 0;

  const keys = track.curve?.keys ?? [];
  const selOnTrack = useMemo(() => selectedKeys.filter((r) => r.trackIndex === trackIndex), [selectedKeys, trackIndex]);
  const activeUiMode: UiInterpMode | null = selOnTrack[0] && keys[selOnTrack[0].keyIndex]
    ? toUiInterpMode(keys[selOnTrack[0].keyIndex])
    : null;

  const liveRaw = evaluateTrack(track, tx.toAnimTime(currentTime));
  const liveLabel = isNumeric
    ? (!hasAnyVisible
      ? '—'
      : (track.type === 'int'
        ? String(Math.round(readChannelValue(track.type, liveRaw, ch)))
        : readChannelValue(track.type, liveRaw, ch).toFixed(2)))
    : String(liveRaw ?? '');

  const handleChannelPillClick = (e: React.MouseEvent, idx: number) => {
    if (channels.length <= 1) {
      onSelectChannel(idx);
      return;
    }
    const store = useDrawerUiStore.getState();
    let nextMask: boolean[];
    let nextActive: number;
    if (e.altKey) {
      nextMask = channels.map((_, i) => i === idx);
      nextActive = idx;
    } else {
      nextMask = [...visibleMask];
      nextMask[idx] = !nextMask[idx];
      nextActive = nextMask[idx]
        ? idx
        : resolveActiveChannel(storedActive === idx ? undefined : storedActive, nextMask, track.type);
    }
    store.setVisibleChannels(drawerKey, nextMask);
    store.setActiveChannel(drawerKey, nextActive);
    onSelectChannel(nextActive);
  };

  return (
    <div
      className="anim-drawer-header"
      style={{
        height: drawerH,
        borderLeftColor: trackColor(track.type),
        opacity: dimmed ? 0.45 : 1,
        ...(isCompactDrawer ? { padding: '5px 6px 7px 8px', gap: 4 } : undefined),
      }}
    >
      {/* Row 1: Channel toggle pills + live value */}
      <Group justify="space-between" align="center" gap={4} wrap="nowrap">
        {isNumeric ? (
          <Group gap={3} wrap="nowrap" style={{ minWidth: 0, overflow: 'hidden' }}>
            {channels.map((c, idx) => {
              const isMulti = channels.length > 1;
              const isVis = !isMulti || Boolean(visibleMask[idx]);
              const isActive = isVis && ch === idx;
              const pillCls = isMulti
                ? `anim-ch-pill${isVis ? (isActive ? ' on active' : ' on') : ' off'}`
                : 'anim-ch-pill on active';
              return (
                <button
                  key={c.label}
                  type="button"
                  className={pillCls}
                  onClick={(e) => handleChannelPillClick(e, idx)}
                  title={isMulti
                    ? `${c.label}：${isVis ? '已开启（点击隐藏 · Alt+点击独显）' : '已隐藏（点击开启并编辑）'}`
                    : `${c.label} 通道`}
                >
                  <span style={{ width: 5, height: 5, borderRadius: '50%', background: c.color, flexShrink: 0 }} />
                  <span>{c.label}</span>
                </button>
              );
            })}
          </Group>
        ) : (
          <Badge variant="light" color="blue" size="xs" styles={{ label: { textTransform: 'none', fontSize: 10 } }}>
            离散阶跃
          </Badge>
        )}
        <Text size="xs" ff="monospace" fw={600} c="dimmed" truncate style={{ fontSize: 10.5, fontVariantNumeric: 'tabular-nums' }}>
          {liveLabel}
        </Text>
      </Group>

      {/* Row 2: Quick interpolation mode or discrete hint */}
      {isNumeric ? (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
          <SegmentedControl
            size="xs"
            fullWidth
            className="anim-seg-compact"
            disabled={!selOnTrack.length}
            value={activeUiMode ?? 'Linear'}
            data={INTERP_SEG_DATA}
            onChange={(m) => {
              if (!selOnTrack.length) return;
              const idxSet = new Set(selOnTrack.map((r) => r.keyIndex));
              onMutateDoc((prev) => ({
                ...prev,
                tracks: prev.tracks.map((tItem, tIdx) => (
                  tIdx !== trackIndex
                    ? tItem
                    : { ...tItem, curve: { ...tItem.curve, keys: tItem.curve.keys.map((k, kIdx) => (idxSet.has(kIdx) ? applyUiInterpMode(k, m as UiInterpMode, tItem.type) : k)) } }
                )),
              }));
              onAfterMutate?.();
            }}
          />
          {!isCompactDrawer && (
            <Text size="xs" c="dimmed" style={{ fontSize: 10, lineHeight: 1.3 }}>
              {selOnTrack.length
                ? (track.type === 'int' || track.type === 'color'
                  ? `已选 ${selOnTrack.length} 帧 · 该类型不支持切线`
                  : `已选 ${selOnTrack.length} 帧 · 拖手柄调切线 (Alt 断尖角)`)
                : '拖圆点改时间与数值 · 选中可调切线'}
            </Text>
          )}
        </div>
      ) : (
        <Text size="xs" c="dimmed" style={{ fontSize: 10, lineHeight: 1.35 }}>
          {isCompactDrawer ? '离散阶跃，不支持连续切线。' : '离散枚举 / 布尔轨道按阶跃切换状态，不支持连续切线。'}
        </Text>
      )}

      {/* Row 3: Fit Y & quick interaction hint */}
      <Group justify="space-between" align="center" gap={4} wrap="nowrap" style={{ marginTop: 'auto' }}>
        {isNumeric ? (
          <>
            <Tooltip label="纵轴一键适配 (Alt+左键拖Y · Alt+滚轮缩Y)">
              <Button
                variant="default"
                h={20}
                px={6}
                leftSection={<Maximize2 size={10} />}
                styles={{ label: { fontSize: 10.5 } }}
                onClick={onFitY}
              >
                Fit Y
              </Button>
            </Tooltip>
            {!isCompactDrawer && (
              <Text size="xs" c="dimmed" style={{ fontSize: 9.5, whiteSpace: 'nowrap' }}>
                Alt+左键拖Y · Alt+滚轮缩Y
              </Text>
            )}
          </>
        ) : (
          <Text size="xs" c="dimmed" style={{ fontSize: 9.5 }}>
            双击加帧 · 拖点改时间与状态
          </Text>
        )}
      </Group>

      <div
        className="anim-drawer-resizer"
        data-dragging={isResizing ? 'true' : undefined}
        title="拖动调整曲线抽屉高度（双击恢复默认）"
        onPointerDown={(e) => startDrawerHeightResize(e, drawerKey, drawerH)}
        onDoubleClick={(e) => {
          e.stopPropagation();
          useDrawerUiStore.getState().setHeight(drawerKey, fallbackH);
        }}
      />
    </div>
  );
});

export interface InlineCurveCanvasProps {
  clipKey: string;
  doc: AnimationClipData;
  track: AnimationTrackData;
  trackIndex: number;
  duration: number;
  currentTime: number;
  zoomPxPerSec: number;
  scrollX: number;
  width: number;
  activeChannel: number;
  customYRange: CurveYRange | null;
  selectedKeys: KeyRef[];
  dimmed: boolean;
  defaultHeight?: number;
  snapFrames?: number;
  ownerTabKey?: string;
  onMutateDoc: MutateAnimDocFn;
  onAfterMutate?: () => void;
  timeTransform?: CurveTimeTransform;
  onChangeCustomYRange: (range: CurveYRange | null) => void;
  onSelectTrack: (ti: number) => void;
  onSelectKeys: (keys: KeyRef[]) => void;
}

export const InlineCurveCanvas = memo(function InlineCurveCanvas({
  clipKey, doc, track, trackIndex, duration, currentTime, zoomPxPerSec, scrollX, width,
  activeChannel: _activeChannel, customYRange, selectedKeys, dimmed, defaultHeight, snapFrames = 1, ownerTabKey,
  onMutateDoc, onAfterMutate, timeTransform,
  onChangeCustomYRange, onSelectTrack, onSelectKeys,
}: InlineCurveCanvasProps) {
  const tx = timeTransform ?? IDENTITY_TIME_TRANSFORM;
  const quantizeAnimFrame = (rawAnimFrame: number, altKey = false): number => (
    frameToSec(snapFrame(rawAnimFrame, altKey ? 1 : snapFrames, 0))
  );
  const isZeroSpeed = !Number.isFinite(tx.speedScale) || Math.abs(tx.speedScale) <= 1e-6;
  const speedScale = isZeroSpeed ? 0 : tx.speedScale;
  const speedSign: 1 | -1 = speedScale < 0 ? -1 : 1;
  const absSpeedScale = Math.abs(speedScale);
  const drawerKey = `${clipKey}::${track.property}`;
  const fallbackH = defaultHeight ?? DRAWER_H;
  const drawerH = useDrawerUiStore((s) => s.heights[drawerKey] ?? fallbackH);
  const curvePadY = drawerH < 120 ? COMPACT_CURVE_PAD_Y : CURVE_PAD_Y;
  const discretePadY = drawerH < 120 ? COMPACT_DISCRETE_PAD_Y : DISCRETE_PAD_Y;
  const isResizing = useDrawerUiStore((s) => s.resizingKey === drawerKey);
  const storedVisible = useDrawerUiStore((s) => s.visibleChannels[drawerKey]);
  const storedActive = useDrawerUiStore((s) => s.activeChannels[drawerKey]);

  const hostRef = useRef<HTMLDivElement>(null);
  const activeDragAbortRef = useRef<(() => void) | null>(null);
  const [frozenYRange, setFrozenYRange] = useState<CurveYRange | null>(null);
  const [dragHud, setDragHud] = useState<string | null>(null);
  const [isPanningY, setIsPanningY] = useState(false);

  useEffect(() => () => {
    activeDragAbortRef.current?.();
    activeDragAbortRef.current = null;
  }, []);

  const channels = useMemo(() => getNumericChannels(track.type), [track.type]);
  const isNumeric = channels.length > 0;
  const visibleMask = useMemo(
    () => resolveVisibleChannels(storedVisible, track, channels.length),
    [storedVisible, track, channels.length],
  );
  const visibleIndices = useMemo(
    () => visibleMask.reduce<number[]>((acc, on, idx) => { if (on) acc.push(idx); return acc; }, []),
    [visibleMask],
  );
  const ch = isNumeric ? resolveActiveChannel(storedActive, visibleMask, track.type) : 0;
  const orderedVisibleIndices = useMemo(
    () => [...visibleIndices.filter((idx) => idx !== ch), ...(visibleIndices.includes(ch) ? [ch] : [])],
    [visibleIndices, ch],
  );

  const keys = track.curve?.keys ?? [];
  const canEditTangents = isNumeric && track.type !== 'color' && track.type !== 'int' && !isZeroSpeed;

  const autoYBounds = useMemo(
    () => (isNumeric ? computeAutoYBounds(track, visibleIndices) : { min: 0, max: 1 }),
    [isNumeric, track, visibleIndices],
  );
  const yBounds = frozenYRange ?? customYRange ?? autoYBounds;

  const yWheelRef = useRef({ min: yBounds.min, max: yBounds.max, height: drawerH, padY: curvePadY, onChange: onChangeCustomYRange });
  yWheelRef.current = { min: yBounds.min, max: yBounds.max, height: drawerH, padY: curvePadY, onChange: onChangeCustomYRange };

  // Non-passive Alt+wheel handler zooms only this drawer's Y axis; regular/Ctrl/Shift wheel bubbles to parent scroll/zoom/pan.
  useEffect(() => {
    const el = hostRef.current;
    if (!el || !isNumeric) return;
    const onWheel = (e: WheelEvent) => {
      if (!e.altKey || e.ctrlKey || e.metaKey) return;
      e.preventDefault();
      e.stopPropagation();
      const rect = el.getBoundingClientRect();
      const { min: curMin, max: curMax, height: curHeight, padY: curPadY, onChange } = yWheelRef.current;
      const usableH = Math.max(1, curHeight - curPadY * 2);
      const ly = e.clientY - rect.top;
      const frac = Math.max(0, Math.min(1, (ly - curPadY) / usableH));
      const anchorV = curMax - frac * (curMax - curMin);
      const clampedDelta = Math.max(-180, Math.min(180, e.deltaY));
      const factor = Math.exp(clampedDelta * 0.0018);
      const nextSpan = Math.max(1e-3, Math.min(1e6, (curMax - curMin) * factor));
      const nextMax = anchorV + frac * nextSpan;
      onChange({ min: nextMax - nextSpan, max: nextMax });
    };
    el.addEventListener('wheel', onWheel, { passive: false });
    return () => el.removeEventListener('wheel', onWheel);
  }, [isNumeric]);

  const timeToX = (displayT: number) => displayT * zoomPxPerSec - scrollX + 12;
  const xToDisplayTimeRaw = (x: number) => (x - 12 + scrollX) / zoomPxPerSec;
  const xToDisplayFrameRaw = (x: number) => xToDisplayTimeRaw(x) * EDITOR_FPS;
  const animTimeToX = (animT: number) => timeToX(tx.toDisplayTime(animT));
  const xToAnimFrameRaw = (x: number) => (
    tx.displayFrameToAnimFrame
      ? tx.displayFrameToAnimFrame(xToDisplayFrameRaw(x))
      : tx.toAnimTime(xToDisplayTimeRaw(x)) * EDITOR_FPS
  );
  const svgW = Math.max(160, width);
  const visAnimA = isZeroSpeed ? 0 : tx.toAnimTime(xToDisplayTimeRaw(-12));
  const visAnimB = isZeroSpeed ? duration : tx.toAnimTime(xToDisplayTimeRaw(svgW + 24));
  const safeVisA = Number.isFinite(visAnimA) ? visAnimA : 0;
  const safeVisB = Number.isFinite(visAnimB) ? visAnimB : duration;
  const visibleStartT = Math.max(0, Math.min(safeVisA, safeVisB));
  const visibleEndT = Math.max(safeVisA, safeVisB);
  const rawLiveAnimTime = tx.toAnimTime(currentTime);
  const liveAnimTime = Number.isFinite(rawLiveAnimTime) ? rawLiveAnimTime : 0;

  const renderResizer = () => (
    <div
      className="anim-drawer-resizer"
      data-dragging={isResizing ? 'true' : undefined}
      title="拖动调整曲线抽屉高度（双击恢复默认）"
      onPointerDown={(e) => startDrawerHeightResize(e, drawerKey, drawerH)}
      onDoubleClick={(e) => {
        e.stopPropagation();
        useDrawerUiStore.getState().setHeight(drawerKey, fallbackH);
      }}
    />
  );

  if (!isNumeric) {
    const levels = getDiscreteLevels(track);
    const maxIdx = Math.max(1, levels.length - 1);
    const usableH = Math.max(1, drawerH - discretePadY * 2);
    const levelToY = (idx: number) => (levels.length <= 1 ? drawerH * 0.5 : discretePadY + (1 - idx / maxIdx) * usableH);
    const yToLevel = (y: number): DiscreteLevel => {
      if (levels.length <= 1) return levels[0];
      const frac = Math.max(0, Math.min(1, 1 - (y - discretePadY) / usableH));
      return levels[Math.round(frac * maxIdx)] ?? levels[0];
    };

    const drawEnd = Math.max(duration, keys.length ? keys[keys.length - 1].t : duration, 0.01);
    const stepPath = (() => {
      if (!keys.length) return '';
      const segs: string[] = [];
      let prevY = levelToY(matchDiscreteIndex(levels, keys[0].v));
      const startT = Math.min(0, keys[0].t);
      segs.push(`M${animTimeToX(startT).toFixed(1)},${prevY.toFixed(1)}`);
      for (let i = 0; i < keys.length; i++) {
        const k = keys[i];
        const nextY = levelToY(matchDiscreteIndex(levels, k.v));
        if (i > 0) {
          const prevK = keys[i - 1];
          const switchT = prevK.mode === 'Step' ? k.t : (prevK.t + k.t) * 0.5;
          const sx = animTimeToX(switchT).toFixed(1);
          segs.push(`L${sx},${prevY.toFixed(1)} L${sx},${nextY.toFixed(1)}`);
        }
        const kx = animTimeToX(k.t).toFixed(1);
        segs.push(`L${kx},${nextY.toFixed(1)}`);
        prevY = nextY;
      }
      if (drawEnd > keys[keys.length - 1].t) {
        segs.push(`L${animTimeToX(drawEnd).toFixed(1)},${prevY.toFixed(1)}`);
      }
      return segs.join(' ');
    })();

    const liveIdx = matchDiscreteIndex(levels, evaluateTrack(track, liveAnimTime));
    const liveY = levelToY(liveIdx);
    const color = trackColor(track.type);

    const startDiscreteDrag = (e: React.PointerEvent<SVGRectElement>, ki: number) => {
      if (e.button !== 0) return;
      e.stopPropagation();
      e.preventDefault();
      activeDragAbortRef.current?.();
      const svgRect = (e.currentTarget.ownerSVGElement ?? e.currentTarget).getBoundingClientRect();
      const baseClip = doc;
      const origKey = baseClip.tracks[trackIndex]?.curve?.keys?.[ki];
      if (!origKey) return;
      const initEditor = useEditorStore.getState();
      const lockedActivePath = initEditor.activeAssetPath;
      const lockedHistoryNonce = initEditor.historyNonce;
      const lockedOwnerTabKey = ownerTabKey ?? (lockedActivePath ? canonicalDocKey(lockedActivePath) : undefined);
      onSelectTrack(trackIndex);
      onSelectKeys([{ trackIndex, keyIndex: ki }]);
      document.body.style.cursor = isZeroSpeed ? 'ns-resize' : 'move';
      document.body.style.userSelect = 'none';
      let recorded = false;
      let abortDrag: () => void = () => {};
      abortDrag = bindPointerDrag(
        (ev) => {
          const liveEditor = useEditorStore.getState();
          if (liveEditor.historyNonce !== lockedHistoryNonce || liveEditor.activeAssetPath !== lockedActivePath) {
            abortDrag();
            return;
          }
          const rawAnimFrame = isZeroSpeed ? secToFrame(origKey.t) : xToAnimFrameRaw(ev.clientX - svgRect.left);
          const nextT = isZeroSpeed || !Number.isFinite(rawAnimFrame) ? origKey.t : quantizeAnimFrame(rawAnimFrame, ev.altKey);
          const targetFrame = secToFrame(nextT);
          const nextLv = yToLevel(ev.clientY - svgRect.top);
          let nextIdx = ki;
          const ok = onMutateDoc(() => {
            const nextTracks = [...baseClip.tracks];
            const updated: KeyframeData = { ...origKey, t: nextT, v: nextLv.value };
            // Overwrite any colliding key on targetFrame so tracks keep at most 1 key per frame.
            const nextKeys = nextTracks[trackIndex].curve.keys.filter((k, idx) => idx !== ki && secToFrame(k.t) !== targetFrame);
            nextKeys.push(updated);
            nextKeys.sort((a, b) => a.t - b.t);
            nextIdx = nextKeys.indexOf(updated);
            nextTracks[trackIndex] = { ...nextTracks[trackIndex], curve: { ...nextTracks[trackIndex].curve, keys: nextKeys } };
            return { ...baseClip, tracks: nextTracks };
          }, { recordUndo: !recorded, ownerTabKey: lockedOwnerTabKey });
          if (ok === false) return;
          recorded = true;
          onSelectKeys([{ trackIndex, keyIndex: nextIdx }]);
          onAfterMutate?.();
        },
        () => {
          if (activeDragAbortRef.current === abortDrag) activeDragAbortRef.current = null;
          document.body.style.cursor = '';
          document.body.style.userSelect = '';
        },
      );
      activeDragAbortRef.current = abortDrag;
    };

    return (
      <div
        ref={hostRef}
        className="anim-drawer-canvas"
        style={{ height: drawerH, opacity: dimmed ? 0.45 : 1 }}
        onContextMenu={(e) => e.preventDefault()}
        onMouseDown={(e) => { if (e.button === 1) e.preventDefault(); }}
      >
        <svg
          width={svgW}
          height={drawerH}
          style={{ display: 'block' }}
          onPointerDown={(e) => {
            if (e.button === 0) {
              e.stopPropagation();
              onSelectTrack(trackIndex);
            }
          }}
          onDoubleClick={(e) => {
            e.stopPropagation();
            if (isZeroSpeed) return;
            const rect = e.currentTarget.getBoundingClientRect();
            const rawFrame = xToAnimFrameRaw(e.clientX - rect.left);
            if (!Number.isFinite(rawFrame)) return;
            const t = quantizeAnimFrame(rawFrame, e.altKey);
            const lv = yToLevel(e.clientY - rect.top);
            onMutateDoc((prev) => {
              const res = upsertTrackKeyframe(prev, track.property, track.type, t, lv.value);
              onSelectTrack(res.trackIndex);
              onSelectKeys([{ trackIndex: res.trackIndex, keyIndex: res.keyIndex }]);
              return res.nextClip;
            });
            onAfterMutate?.();
          }}
        >
          {levels.map((lv, idx) => {
            const y = levelToY(idx);
            return (
              <g key={`${lv.label}-${idx}`} style={{ pointerEvents: 'none' }}>
                <line x1={0} y1={y} x2={svgW} y2={y} stroke="#E5E9F0" strokeDasharray="3 3" strokeWidth={1} />
                <text
                  x={6}
                  y={y - 4}
                  fill="#64748B"
                  fontSize={10}
                  fontFamily="Consolas, monospace"
                  style={{ paintOrder: 'stroke', stroke: '#FAFBFD', strokeWidth: 3 }}
                >
                  {lv.label}
                </text>
              </g>
            );
          })}

          {stepPath && <path d={stepPath} fill="none" stroke={color} strokeWidth={2} strokeLinejoin="miter" style={{ pointerEvents: 'none' }} />}

          {keys.length > 0 && (
            <circle cx={timeToX(currentTime)} cy={liveY} r={3.4} fill="#FFFFFF" stroke="#D32F2F" strokeWidth={1.6} style={{ pointerEvents: 'none' }} />
          )}

          {keys.map((k, ki) => {
            const sel = hasRef(selectedKeys, trackIndex, ki);
            const idx = matchDiscreteIndex(levels, k.v);
            const kx = animTimeToX(k.t);
            const ky = levelToY(idx);
            const label = levels[idx]?.label ?? String(k.v ?? '');
            return (
              <g key={ki}>
                <rect
                  x={kx - 4.5}
                  y={ky - 4.5}
                  width={9}
                  height={9}
                  rx={2}
                  fill={sel ? '#3F51B5' : color}
                  stroke={sel ? '#1A237E' : '#FFFFFF'}
                  strokeWidth={1.5}
                  style={{ cursor: isZeroSpeed ? 'ns-resize' : 'move' }}
                  onPointerDown={(e) => startDiscreteDrag(e, ki)}
                >
                  <title>{`${track.property} @ ${formatFrameWithSec(secToFrame(k.t))} = ${label}`}</title>
                </rect>
                <text
                  x={kx + 8}
                  y={ky + 3.5}
                  fill={sel ? '#1A237E' : '#475569'}
                  fontSize={9.5}
                  fontFamily="Consolas, monospace"
                  style={{ pointerEvents: 'none', paintOrder: 'stroke', stroke: '#FAFBFD', strokeWidth: 3 }}
                >
                  {label}
                </text>
              </g>
            );
          })}
        </svg>
        {renderResizer()}
      </div>
    );
  }

  // Continuous / numeric inline curve editor
  const { min: minV, max: maxV } = yBounds;
  const usableH = Math.max(1, drawerH - curvePadY * 2);
  const valSpan = Math.max(1e-6, maxV - minV);
  const valToY = (v: number) => curvePadY + (1 - (v - minV) / valSpan) * usableH;
  const yToVal = (y: number) => minV + (1 - (y - curvePadY) / usableH) * valSpan;

  const tangentHandleEnd = (kx: number, ky: number, slope: number, dir: -1 | 1): [number, number] => {
    // Flip horizontal handle direction when speedScale < 0 (reverse playback) while scaling vertical slope by |speedScale|.
    const dxPx = zoomPxPerSec * dir * speedSign;
    const dyPx = -(slope * absSpeedScale * dir) * (usableH / valSpan);
    const mag = Math.hypot(dxPx, dyPx) || 1;
    return [kx + (dxPx / mag) * TANGENT_HANDLE_PX, ky + (dyPx / mag) * TANGENT_HANDLE_PX];
  };

  const samplePath = (cIdx: number) => {
    if (!keys.length) return '';
    const t0 = Math.max(keys[0].t, visibleStartT);
    const t1 = Math.min(keys[keys.length - 1].t, visibleEndT);
    if (t1 < t0) return '';
    const displaySpan = Math.abs(tx.toDisplayTime(t1) - tx.toDisplayTime(t0));
    const steps = Math.max(40, Math.min(240, Math.floor((displaySpan * zoomPxPerSec) / 3)));
    const rawTimes: number[] = [];
    for (let i = 0; i <= steps; i++) rawTimes.push(t0 + ((t1 - t0) * i) / steps);
    for (let i = 0; i < keys.length; i++) {
      const kt = keys[i].t;
      if (kt > t0 && kt < t1) {
        if (i > 0 && keys[i - 1].mode === 'Step') rawTimes.push(Math.max(t0, kt - 1e-4));
        rawTimes.push(kt);
      }
    }
    rawTimes.sort((a, b) => a - b);
    const times: number[] = [];
    for (const t of rawTimes) {
      if (!times.length || t - times[times.length - 1] > 1e-5) times.push(t);
    }
    const isAngular = track.type === 'angle' || track.type === 'quat';
    const segs: string[] = [];
    let prevV: number | null = null;
    for (let i = 0; i < times.length; i++) {
      const t = times[i];
      const v = readChannelValue(track.type, evaluateTrack(track, t), cIdx);
      const breakPath = i === 0 || (isAngular && prevV !== null && Math.abs(v - prevV) > 180);
      segs.push(`${breakPath ? 'M' : 'L'}${animTimeToX(t).toFixed(1)},${valToY(v).toFixed(1)}`);
      prevV = v;
    }
    return segs.join(' ');
  };

  // Alt+left-drag vertically pans this drawer's Y range [min, max]; right/middle drag bubbles to parent horizontal time pan.
  const startPanY = (e: React.PointerEvent) => {
    e.preventDefault();
    e.stopPropagation();
    const startY = e.clientY;
    const startMin = minV;
    const startMax = maxV;
    const plotHeight = usableH;
    const span = valSpan;
    document.body.style.cursor = 'ns-resize';
    document.body.style.userSelect = 'none';
    setIsPanningY(true);
    let movedY = false;
    bindPointerDrag(
      (ev) => {
        const dy = ev.clientY - startY;
        if (dy === 0 && !movedY) return;
        movedY = true;
        // Dragging mouse down (dy > 0) shifts [yMin, yMax] upward so plotted curves follow mouse down 1:1.
        const deltaVal = (dy / plotHeight) * span;
        onChangeCustomYRange({ min: startMin + deltaVal, max: startMax + deltaVal });
      },
      () => {
        document.body.style.cursor = '';
        document.body.style.userSelect = '';
        setIsPanningY(false);
      },
    );
  };

  const startPointDrag = (e: React.PointerEvent<SVGCircleElement>, ki: number, cIdx: number) => {
    if (e.button !== 0 || e.altKey) return;
    e.stopPropagation();
    e.preventDefault();
    activeDragAbortRef.current?.();
    const svgRect = (e.currentTarget.ownerSVGElement ?? e.currentTarget).getBoundingClientRect();
    const baseClip = doc;
    const origKey = baseClip.tracks[trackIndex]?.curve?.keys?.[ki];
    if (!origKey) return;
    const initEditor = useEditorStore.getState();
    const lockedActivePath = initEditor.activeAssetPath;
    const lockedHistoryNonce = initEditor.historyNonce;
    const lockedOwnerTabKey = ownerTabKey ?? (lockedActivePath ? canonicalDocKey(lockedActivePath) : undefined);
    const dragMin = minV;
    const dragMax = maxV;
    const chLabel = channels[cIdx]?.label ?? 'V';
    useDrawerUiStore.getState().setActiveChannel(drawerKey, cIdx);
    setFrozenYRange({ min: dragMin, max: dragMax });
    onSelectTrack(trackIndex);
    onSelectKeys([{ trackIndex, keyIndex: ki }]);
    document.body.style.cursor = isZeroSpeed ? 'ns-resize' : 'move';
    document.body.style.userSelect = 'none';
    const yToValDrag = (y: number) => dragMin + (1 - (y - curvePadY) / usableH) * (dragMax - dragMin);
    let recorded = false;
    let abortDrag: () => void = () => {};
    abortDrag = bindPointerDrag(
      (ev) => {
        const liveEditor = useEditorStore.getState();
        if (liveEditor.historyNonce !== lockedHistoryNonce || liveEditor.activeAssetPath !== lockedActivePath) {
          abortDrag();
          return;
        }
        const rawAnimFrame = isZeroSpeed ? secToFrame(origKey.t) : xToAnimFrameRaw(ev.clientX - svgRect.left);
        const nextT = isZeroSpeed || !Number.isFinite(rawAnimFrame) ? origKey.t : quantizeAnimFrame(rawAnimFrame, ev.altKey);
        const targetFrame = secToFrame(nextT);
        const rawNum = yToValDrag(ev.clientY - svgRect.top);
        const roundedNum = track.type === 'int' ? Math.round(rawNum) : Number(rawNum.toFixed(3));
        const nextVal = writeChannelValue(track.type, origKey.v, cIdx, roundedNum);
        setDragHud(`${chLabel}: ${track.type === 'int' ? roundedNum : roundedNum.toFixed(2)} @ ${formatFrameWithSec(targetFrame)}`);
        let nextIdx = ki;
        const ok = onMutateDoc(() => {
          const nextTracks = [...baseClip.tracks];
          const updated: KeyframeData = { ...origKey, t: nextT, v: nextVal };
          // Overwrite any colliding key on targetFrame so tracks keep at most 1 key per frame.
          const nextKeys = nextTracks[trackIndex].curve.keys.filter((k, idx) => idx !== ki && secToFrame(k.t) !== targetFrame);
          nextKeys.push(updated);
          nextKeys.sort((a, b) => a.t - b.t);
          nextIdx = nextKeys.indexOf(updated);
          nextTracks[trackIndex] = { ...nextTracks[trackIndex], curve: { ...nextTracks[trackIndex].curve, keys: nextKeys } };
          return { ...baseClip, tracks: nextTracks };
        }, { recordUndo: !recorded, ownerTabKey: lockedOwnerTabKey });
        if (ok === false) return;
        recorded = true;
        onSelectKeys([{ trackIndex, keyIndex: nextIdx }]);
        onAfterMutate?.();
      },
      () => {
        if (activeDragAbortRef.current === abortDrag) activeDragAbortRef.current = null;
        document.body.style.cursor = '';
        document.body.style.userSelect = '';
        setFrozenYRange(null);
        setDragHud(null);
      },
    );
    activeDragAbortRef.current = abortDrag;
  };

  const startTangentDrag = (e: React.PointerEvent<SVGCircleElement>, ki: number, side: 'in' | 'out', cIdx: number) => {
    if (e.button !== 0 || isZeroSpeed) return;
    e.stopPropagation();
    e.preventDefault();
    activeDragAbortRef.current?.();
    const svgRect = (e.currentTarget.ownerSVGElement ?? e.currentTarget).getBoundingClientRect();
    const k = keys[ki];
    if (!k) return;
    const initEditor = useEditorStore.getState();
    const lockedActivePath = initEditor.activeAssetPath;
    const lockedHistoryNonce = initEditor.historyNonce;
    const lockedOwnerTabKey = ownerTabKey ?? (lockedActivePath ? canonicalDocKey(lockedActivePath) : undefined);
    const kv = readChannelValue(track.type, k.v, cIdx);
    const dragMin = minV;
    const dragMax = maxV;
    const initAutoPrev = ki > 0 ? estimateAutoSlope(track, keys, ki - 1, cIdx) : 0;
    const initAutoSelf = estimateAutoSlope(track, keys, ki, cIdx);
    const minDtAnim = Math.max(1e-5, (MIN_TANGENT_PX / Math.max(1, zoomPxPerSec)) * absSpeedScale);
    setFrozenYRange({ min: dragMin, max: dragMax });
    document.body.style.cursor = 'grabbing';
    document.body.style.userSelect = 'none';
    const yToValDrag = (y: number) => dragMin + (1 - (y - curvePadY) / usableH) * (dragMax - dragMin);
    let recorded = false;
    let abortDrag: () => void = () => {};
    abortDrag = bindPointerDrag(
      (ev) => {
        const liveEditor = useEditorStore.getState();
        if (liveEditor.historyNonce !== lockedHistoryNonce || liveEditor.activeAssetPath !== lockedActivePath) {
          abortDrag();
          return;
        }
        const dtDisplayRaw = xToDisplayTimeRaw(ev.clientX - svgRect.left) - tx.toDisplayTime(k.t);
        const dtRaw = dtDisplayRaw * speedScale;
        const dt = side === 'out' ? Math.max(minDtAnim, dtRaw) : Math.min(-minDtAnim, dtRaw);
        const rawSlope = (yToValDrag(ev.clientY - svgRect.top) - kv) / dt;
        if (!Number.isFinite(rawSlope)) return;
        const slope = Number(rawSlope.toFixed(3));
        const broken = ev.altKey;
        setDragHud(`${channels[cIdx]?.label ?? ''} ${side === 'in' ? '入切线' : '出切线'}: ${slope.toFixed(2)} ${broken ? '· Alt 已断开尖角' : '· 联动平滑 (Alt 断开)'}`);

        const ok = onMutateDoc((prev) => {
          const nextTracks = [...prev.tracks];
          const nextKeys = [...nextTracks[trackIndex].curve.keys];
          const cur = nextKeys[ki];
          if (!cur) return prev;
          const otherSide = side === 'in' ? 'out' : 'in';
          const updatedTan = writeChannelTangent(track.type, cur[side], cIdx, slope, cur.v);
          nextKeys[ki] = {
            ...cur,
            mode: 'Hermite',
            ease: undefined,
            [side]: updatedTan,
            ...(broken
              ? (cur[otherSide] === undefined ? { [otherSide]: writeChannelTangent(track.type, cur[otherSide], cIdx, initAutoSelf, cur.v) } : {})
              : { [otherSide]: writeChannelTangent(track.type, cur[otherSide], cIdx, slope, cur.v) }),
          };
          // Incoming segment [ki-1 -> ki] evaluates k[ki].in only when k[ki-1] is Hermite.
          if (ki > 0 && (side === 'in' || !broken)) {
            const prevK = nextKeys[ki - 1];
            if (prevK && prevK.mode !== 'Hermite' && prevK.mode !== 'Step') {
              nextKeys[ki - 1] = {
                ...prevK,
                mode: 'Hermite',
                ease: undefined,
                out: prevK.out !== undefined ? prevK.out : writeChannelTangent(track.type, prevK.out, cIdx, initAutoPrev, prevK.v),
              };
            }
          }
          nextTracks[trackIndex] = { ...nextTracks[trackIndex], curve: { ...nextTracks[trackIndex].curve, keys: nextKeys } };
          return { ...prev, tracks: nextTracks };
        }, { recordUndo: !recorded, ownerTabKey: lockedOwnerTabKey });
        if (ok === false) return;
        recorded = true;
        onAfterMutate?.();
      },
      () => {
        if (activeDragAbortRef.current === abortDrag) activeDragAbortRef.current = null;
        document.body.style.cursor = '';
        document.body.style.userSelect = '';
        setFrozenYRange(null);
        setDragHud(null);
      },
    );
    activeDragAbortRef.current = abortDrag;
  };

  const liveRaw = evaluateTrack(track, liveAnimTime);

  return (
    <div
      ref={hostRef}
      className="anim-drawer-canvas"
      style={{ height: drawerH, opacity: dimmed ? 0.45 : 1, cursor: isPanningY ? 'ns-resize' : undefined }}
      onContextMenu={(e) => e.preventDefault()}
      onMouseDown={(e) => { if (e.button === 1) e.preventDefault(); }}
    >
      <svg
        width={svgW}
        height={drawerH}
        style={{ display: 'block', cursor: isPanningY ? 'ns-resize' : undefined }}
        onPointerDown={(e) => {
          if (e.button === 0 && e.altKey) {
            startPanY(e);
            return;
          }
          if (e.button === 0) {
            e.stopPropagation();
            onSelectTrack(trackIndex);
          }
        }}
        onDoubleClick={(e) => {
          e.stopPropagation();
          if (e.altKey || !visibleIndices.length || isZeroSpeed) return;
          const rect = e.currentTarget.getBoundingClientRect();
          const rawFrame = xToAnimFrameRaw(e.clientX - rect.left);
          if (!Number.isFinite(rawFrame)) return;
          const t = quantizeAnimFrame(rawFrame, e.altKey);
          const rawNum = yToVal(e.clientY - rect.top);
          const nextVal = writeChannelValue(track.type, evaluateTrack(track, t), ch, track.type === 'int' ? Math.round(rawNum) : Number(rawNum.toFixed(3)));
          onMutateDoc((prev) => {
            const res = upsertTrackKeyframe(prev, track.property, track.type, t, nextVal);
            onSelectTrack(res.trackIndex);
            onSelectKeys([{ trackIndex: res.trackIndex, keyIndex: res.keyIndex }]);
            return res.nextClip;
          });
          onAfterMutate?.();
        }}
      >
        {[0, 0.25, 0.5, 0.75, 1].map((f) => {
          const v = minV + (maxV - minV) * f;
          const y = valToY(v);
          return (
            <g key={f} style={{ pointerEvents: 'none' }}>
              <line x1={0} y1={y} x2={svgW} y2={y} stroke="#E8ECF2" strokeWidth={1} />
              <text
                x={6}
                y={y - 3}
                fill="#757575"
                fontSize={9.5}
                fontFamily="Consolas, monospace"
                style={{ paintOrder: 'stroke', stroke: '#FAFBFD', strokeWidth: 3 }}
              >
                {track.type === 'int' ? Math.round(v) : v.toFixed(1)}
              </text>
            </g>
          );
        })}

        {minV < 0 && maxV > 0 && (
          <line x1={0} y1={valToY(0)} x2={svgW} y2={valToY(0)} stroke="rgba(63, 81, 181, 0.28)" strokeDasharray="5 4" strokeWidth={1} style={{ pointerEvents: 'none' }} />
        )}

        {orderedVisibleIndices.map((cIdx) => {
          const isPrimary = cIdx === ch;
          return (
            <path
              key={channels[cIdx].label}
              d={samplePath(cIdx)}
              fill="none"
              stroke={channels[cIdx].color}
              strokeWidth={isPrimary ? 2.1 : 1.5}
              strokeLinejoin="round"
              opacity={isPrimary ? 1 : 0.72}
              style={{ pointerEvents: 'none' }}
            />
          );
        })}

        {keys.length > 0 && orderedVisibleIndices.map((cIdx) => {
          const liveVal = readChannelValue(track.type, liveRaw, cIdx);
          const liveY = valToY(liveVal);
          if (!Number.isFinite(liveY)) return null;
          return (
            <circle
              key={`live-${cIdx}`}
              cx={timeToX(currentTime)}
              cy={liveY}
              r={cIdx === ch ? 3.3 : 2.6}
              fill="#FFFFFF"
              stroke={cIdx === ch ? '#D32F2F' : channels[cIdx].color}
              strokeWidth={1.5}
              style={{ pointerEvents: 'none' }}
            />
          );
        })}

        {orderedVisibleIndices.map((cIdx) => {
          const isPrimary = cIdx === ch;
          const chColor = channels[cIdx].color;
          const chLabel = channels[cIdx].label;
          return (
            <g key={`keys-${cIdx}`}>
              {keys.map((k, ki) => {
                const sel = hasRef(selectedKeys, trackIndex, ki);
                const kx = animTimeToX(k.t);
                const kv = readChannelValue(track.type, k.v, cIdx);
                const ky = valToY(kv);
                const showHandles = isPrimary && sel && canEditTangents && k.mode !== 'Step';
                const autoS = showHandles ? estimateAutoSlope(track, keys, ki, cIdx) : 0;
                const inS = k.mode === 'Hermite' && k.in !== undefined ? readChannelTangent(track.type, k.in, cIdx, k.v) : autoS;
                const outS = k.mode === 'Hermite' && k.out !== undefined ? readChannelTangent(track.type, k.out, cIdx, k.v) : autoS;
                const [inHx, inHy] = showHandles ? tangentHandleEnd(kx, ky, inS, -1) : [kx, ky];
                const [outHx, outHy] = showHandles ? tangentHandleEnd(kx, ky, outS, 1) : [kx, ky];
                const isBroken = showHandles && k.mode === 'Hermite' && Math.abs(inS - outS) > 1e-2;

                return (
                  <g key={`${cIdx}-${ki}`}>
                    {showHandles && (
                      <>
                        {ki > 0 && (
                          <>
                            <line
                              x1={kx} y1={ky} x2={inHx} y2={inHy}
                              stroke={isBroken ? '#00897B' : '#5C6BC0'}
                              strokeDasharray={k.mode === 'Hermite' ? undefined : '3 2'}
                              strokeWidth={1.3}
                              style={{ pointerEvents: 'none' }}
                            />
                            <circle
                              cx={inHx} cy={inHy} r={8}
                              fill="transparent"
                              style={{ cursor: 'grab' }}
                              onPointerDown={(e) => startTangentDrag(e, ki, 'in', cIdx)}
                            >
                              <title>{`入切线斜率：${inS.toFixed(2)}（拖动切换为 Cubic，按住 Alt 断开捏尖角）`}</title>
                            </circle>
                            <circle
                              cx={inHx} cy={inHy} r={4.3}
                              fill="#009688" stroke="#FFFFFF" strokeWidth={1.3}
                              style={{ pointerEvents: 'none' }}
                            />
                          </>
                        )}
                        {ki < keys.length - 1 && (
                          <>
                            <line
                              x1={kx} y1={ky} x2={outHx} y2={outHy}
                              stroke={isBroken ? '#EF6C00' : '#5C6BC0'}
                              strokeDasharray={k.mode === 'Hermite' ? undefined : '3 2'}
                              strokeWidth={1.3}
                              style={{ pointerEvents: 'none' }}
                            />
                            <circle
                              cx={outHx} cy={outHy} r={8}
                              fill="transparent"
                              style={{ cursor: 'grab' }}
                              onPointerDown={(e) => startTangentDrag(e, ki, 'out', cIdx)}
                            >
                              <title>{`出切线斜率：${outS.toFixed(2)}（拖动切换为 Cubic，按住 Alt 断开捏尖角）`}</title>
                            </circle>
                            <circle
                              cx={outHx} cy={outHy} r={4.3}
                              fill="#F57C00" stroke="#FFFFFF" strokeWidth={1.3}
                              style={{ pointerEvents: 'none' }}
                            />
                          </>
                        )}
                      </>
                    )}
                    <circle
                      cx={kx}
                      cy={ky}
                      r={9.5}
                      fill="transparent"
                      style={{ cursor: isZeroSpeed ? 'ns-resize' : 'move' }}
                      onPointerDown={(e) => startPointDrag(e, ki, cIdx)}
                    >
                      <title>{`${track.property}.${chLabel} @ ${formatFrameWithSec(secToFrame(k.t))} = ${track.type === 'int' ? Math.round(kv) : kv.toFixed(2)}`}</title>
                    </circle>
                    <circle
                      cx={kx}
                      cy={ky}
                      r={sel ? (isPrimary ? 5.2 : 4.4) : (isPrimary ? 4.2 : 3.6)}
                      fill={sel && isPrimary ? '#3F51B5' : chColor}
                      stroke={sel ? '#1A237E' : '#FFFFFF'}
                      strokeWidth={1.5}
                      opacity={isPrimary ? 1 : 0.88}
                      style={{ pointerEvents: 'none' }}
                    />
                  </g>
                );
              })}
            </g>
          );
        })}
      </svg>
      {visibleIndices.length === 0 && (
        <div
          style={{
            position: 'absolute', inset: 0, display: 'flex', alignItems: 'center', justifyContent: 'center',
            pointerEvents: 'none', color: '#94A3B8', fontSize: 11,
          }}
        >
          所有通道已隐藏，点击左侧通道胶囊开启显示
        </div>
      )}
      {dragHud && <div className="anim-tangent-hud">{dragHud}</div>}
      {renderResizer()}
    </div>
  );
});
