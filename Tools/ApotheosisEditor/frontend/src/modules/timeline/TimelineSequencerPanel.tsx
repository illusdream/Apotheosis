import type React from 'react';
import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  ActionIcon, Alert, Badge, Button, Divider, Group, Menu, Portal, Select, Text, TextInput, Tooltip,
} from '@mantine/core';
import {
  AlertTriangle, ChevronDown, ChevronRight, ChevronUp, ChevronsDownUp, ChevronsUpDown, ExternalLink, Eye, EyeOff, Globe, GripVertical, Layers, Magnet, Maximize2, Pause, Pencil, Pin, Play, Plus, RefreshCw, Repeat,
  Save, Search, SkipBack, StepBack, StepForward, Trash2, X, ZoomIn, ZoomOut,
} from 'lucide-react';
import { FrameNumberInput } from '../../components/FrameNumberInput';
import { canonicalDocKey, useEditorStore, type SharedDocumentEntry } from '../../store/editorStore';
import type {
  AnimationClipData, AnimationTrackData, BlendEnvelopeData, KnownValueType, TimelineAnimationClipData,
  TimelineAnimationTrackData, TimelineData, TimelineEventNodeData, TimelineInputData, TimelineInputSchema,
  TimelineTrackData, TimelineWindowNodeData,
} from '../../types/assets';
import {
  EDITOR_FPS, FRAME_SNAP_OPTIONS, formatFrame, formatFrameWithSec, formatSecShort, frameToSec, secToFrame, secToSignedFrame, snapFrame,
} from '../../utils/frameTime';
import { AnimationAddTrackModal, type TrackAddRequest } from '../animation/AnimationAddTrackModal';
import {
  defaultValueForType as animDefaultValueForType, evaluateTrack, moveKeyframesByDelta,
  toUiInterpMode, trackColor, upsertTrackKeyframe, type KeyRef,
} from '../animation/animationEval';
import {
  INLINE_DRAWER_H, InlineCurveCanvas, InlineCurveHeader, type CurveTimeTransform,
} from '../animation/AnimationInlineCurveDrawer';
import { TimelineAddInputModal } from './TimelineAddInputModal';
import { TimelineAddNodeModal } from './TimelineAddNodeModal';
import {
  addAnimationClip, addItemToTrack, copySelectedItem, DEFAULT_TIMELINE_HEADER_WIDTH, deleteInlineAnimTrack, deleteSelectedItem, deleteTrackItem,
  MAX_TIMELINE_HEADER_WIDTH, MAX_TIMELINE_ZOOM_PX, MIN_TIMELINE_HEADER_WIDTH, MIN_TIMELINE_ZOOM_PX, mutateInlineAnimDoc, mutateInput, mutateTrack,
  pasteClipboardAtPlayhead, preserveOrphanDirtyLinkedAnims, reorderInlineAnimTracks, reorderTimelineInputs, reorderTimelineTracks,
  TIMELINE_FPS, TIMELINE_FRAME_SEC, updateTimelineDoc, useTimelineStore, type TimelineViewFilter,
} from './timelineStore';
import {
  basenameOf, collectAnimNodes, computeTimelineDuration,
  createInlineClipTimeTransform, createInput, createTrack, ensureEnvelope, findInputSchema,
  getInputValidationIssue, getNodeTypeId, getTrackAtScope, getTrackHashColor, getTrackTargetIssue,
  getWindowHashColor, isDisplayTimeInsideClip, makeInlineClipKey, makeInlineCurveKey, makePinnedTrackKey, normalizeWrapMode,
  PLAYBACK_SPEEDS, resolveInlineClipDuration, resolveVisibleReorderSlot, snapTime, toCanonicalAssetPath,
  TRACK_META, type TimelineHashColor, type TrackKind, type TrackScope,
} from './timelineTypes';
import { resolveInputLiveTargetId, useTimelineLiveLink } from './useTimelineLiveLink';

const RULER_H = 32;
const NORMAL_ROW_H = 32;
const NORMAL_INLINE_HEADER_H = 28;
const NORMAL_INLINE_ROW_H = 26;
const COMPACT_ROW_H = 26;
const COMPACT_INLINE_HEADER_H = 24;
const COMPACT_INLINE_ROW_H = 22;
const PINNED_BAR_H_NORMAL = 24;
const PINNED_BAR_H_COMPACT = 22;
const START_LEFT = 12;

type TimelineCssVars = React.CSSProperties & {
  '--tl-track-color'?: string;
  '--tl-track-border'?: string;
  '--tl-track-soft'?: string;
  '--tl-track-text'?: string;
  '--tl-win-color'?: string;
  '--tl-win-border'?: string;
};

function makeTrackColorVars(color: TimelineHashColor, height: number): TimelineCssVars {
  return {
    height,
    '--tl-track-color': color.solid,
    '--tl-track-border': color.border,
    '--tl-track-soft': color.softBg,
    '--tl-track-text': color.text,
  };
}

function makeWindowColorVars(color: TimelineHashColor): TimelineCssVars {
  return {
    '--tl-win-color': color.solid,
    '--tl-win-border': color.border,
  };
}

function initialInlineAnimTrackValue(property: string, type: KnownValueType): unknown {
  if (type === 'vec3' && property.endsWith('.Scale')) return [1, 1, 1];
  return animDefaultValueForType(type);
}

interface ExpandedInlineClipInfo {
  inputIdx: number;
  trackIdx: number;
  itemIdx: number;
  clipKey: string;
  clip: TimelineAnimationClipData;
  animPath: string;
  animKey: string;
  entry: SharedDocumentEntry | null;
  animDoc: AnimationClipData | null;
  isDirty: boolean;
  loadError?: string;
  isShared: boolean;
  timeTransform: CurveTimeTransform;
  activeStart: number;
  activeDur: number;
  activeEnd: number;
  effectiveAnimDur: number;
}

interface VisibleInlineClipFilter {
  itemIdx: number;
  /** Null keeps all animation property sub-tracks; array restricts to matched original track indices. */
  animTrackIndices: number[] | null;
}

interface VisibleTrackPlan {
  scope: TrackScope;
  scopeKey: string;
  originLabel: string;
  originTitle: string;
  inputSchema: TimelineInputSchema | null;
  trackIdx: number;
  track: TimelineTrackData;
  pinKey: string;
  isPinned: boolean;
  visibleInlineClips: VisibleInlineClipFilter[];
}

interface VisibleGroupPlan {
  kind: 'global' | 'input';
  scope: TrackScope;
  inputIdx?: number;
  input?: TimelineInputData;
  inputSchema: TimelineInputSchema | null;
  collapsed: boolean;
  tracks: VisibleTrackPlan[];
}

const SPEED_OPTIONS = PLAYBACK_SPEEDS.map((sp) => ({ value: String(sp), label: `${sp}x` }));
const SNAP_OPTIONS = FRAME_SNAP_OPTIONS.map((f) => ({ value: String(f), label: `${f}f` }));

// 60fps integer-frame ruler ladder (aligned with AnimationTimelinePanel).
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
    if ((step.majorFrames / TIMELINE_FPS) * pxPerSec >= 58) return step;
  }
  return RULER_LADDER[RULER_LADDER.length - 1];
}

function formatFrameTick(frame: number, majorFrames: number): string {
  if (frame % TIMELINE_FPS === 0) return `${frame / TIMELINE_FPS}s`;
  if (majorFrames >= 30 && frame % 30 === 0) return `${(frame / TIMELINE_FPS).toFixed(1)}s`;
  const sec = Math.floor(frame / TIMELINE_FPS);
  const rem = frame % TIMELINE_FPS;
  return `${sec}:${String(rem).padStart(2, '0')}f`;
}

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

type DragItemKind = 'animationClip' | 'window' | 'event';
type DragMode = 'move' | 'resize-left' | 'resize-right';
type LaneItemRef = TimelineAnimationClipData | TimelineWindowNodeData | TimelineEventNodeData;

type LaneContextTarget =
  | { kind: 'item'; itemKind: DragItemKind; scope: TrackScope; trackIdx: number; itemIdx: number; itemRef: LaneItemRef }
  | { kind: 'track'; scope: TrackScope; trackIdx: number; clickTime: number };

interface LaneContextMenuState {
  x: number;
  y: number;
  target: LaneContextTarget;
}

const RIGHT_DRAG_THRESHOLD_PX = 4;
const REORDER_DRAG_THRESHOLD_PX = 4;
const CTX_MENU_LIST_MAX_HEIGHT = 'min(60vh, 360px)';

type ReorderDragTarget =
  | { kind: 'track'; scope: TrackScope; fromRawIdx: number }
  | { kind: 'input'; fromInputIdx: number }
  | { kind: 'inlineAnimTrack'; inputIdx: number; trackIdx: number; itemIdx: number; clipKey: string; animPath: string; fromAnimIdx: number };

interface ReorderDragState {
  target: ReorderDragTarget;
  rawInsertSlot: number | null;
  indicatorY: number | null;
}

function computeReorderPlacement(
  target: ReorderDragTarget,
  clientY: number,
  container: HTMLElement,
): { rawInsertSlot: number | null; indicatorY: number | null } {
  const selector = target.kind === 'input'
    ? '[data-reorder-input]'
    : target.kind === 'track'
      ? `[data-reorder-track-scope="${String(target.scope)}"]`
      : `[data-reorder-inline-clip="${target.clipKey}"]`;
  const nodes = Array.from(container.querySelectorAll<HTMLElement>(selector));
  if (nodes.length <= 1) return { rawInsertSlot: null, indicatorY: null };

  const containerTop = container.getBoundingClientRect().top;
  const rects = nodes.map((el) => el.getBoundingClientRect());
  let visualSlot = rects.length;
  for (let i = 0; i < rects.length; i++) {
    if (clientY < (rects[i].top + rects[i].bottom) * 0.5) {
      visualSlot = i;
      break;
    }
  }

  let rawInsertSlot: number | null = null;
  if (target.kind === 'track') {
    const liveRawIndices = nodes.map((el) => Number(el.dataset.reorderTrackRaw));
    rawInsertSlot = resolveVisibleReorderSlot(liveRawIndices, target.fromRawIdx, visualSlot);
  } else if (target.kind === 'input') {
    if (visualSlot !== target.fromInputIdx && visualSlot !== target.fromInputIdx + 1) rawInsertSlot = visualSlot;
  } else if (visualSlot !== target.fromAnimIdx && visualSlot !== target.fromAnimIdx + 1) {
    rawInsertSlot = visualSlot;
  }

  if (rawInsertSlot === null) return { rawInsertSlot: null, indicatorY: null };
  const rawY = visualSlot === 0
    ? rects[0].top - containerTop
    : visualSlot >= rects.length
      ? rects[rects.length - 1].bottom - containerTop
      : rects[visualSlot].top - containerTop;
  return { rawInsertSlot, indicatorY: Math.max(0, Math.round(rawY) - 1) };
}

interface DragPreview {
  kind: DragItemKind;
  scope: TrackScope;
  trackIdx: number;
  itemIdx: number;
  start: number;
  end: number;
}

function EnvelopeOverlay({ env, duration }: { env: BlendEnvelopeData; duration: number }) {
  if (duration <= 0 || (env.easeIn <= 0 && env.easeOut <= 0)) return null;
  let eIn = Math.max(0, env.easeIn);
  let eOut = Math.max(0, env.easeOut);
  if (eIn + eOut > duration) {
    const s = duration / (eIn + eOut);
    eIn *= s;
    eOut *= s;
  }
  const inX = (eIn / duration) * 100;
  const outX = 100 - (eOut / duration) * 100;
  return (
    <svg viewBox="0 0 100 100" preserveAspectRatio="none" style={{ position: 'absolute', inset: 0, width: '100%', height: '100%', pointerEvents: 'none' }}>
      {inX > 0.2 && <polygon points={`0,0 ${inX},0 0,100`} fill="rgba(15,23,42,0.28)" />}
      {outX < 99.8 && <polygon points={`${outX},0 100,0 100,100`} fill="rgba(15,23,42,0.28)" />}
      <polyline points={`0,100 ${inX},0 ${outX},0 100,100`} fill="none" stroke="rgba(255,255,255,0.55)" strokeWidth="1.5" vectorEffect="non-scaling-stroke" />
    </svg>
  );
}

export function TimelineSequencerPanel() {
  useTimelineLiveLink();

  const activeAssetPath = useEditorStore((s) => s.activeAssetPath);
  const activeKind = useEditorStore((s) => s.activeKind);
  const document = useEditorStore((s) => s.document);
  const openTabs = useEditorStore((s) => s.openTabs);
  const linkedDocs = useEditorStore((s) => s.linkedDocs);
  const assetTree = useEditorStore((s) => s.assetTree);
  const liveLink = useEditorStore((s) => s.liveLink);
  const timelineSchema = useEditorStore((s) => s.timelineSchema);
  const refreshTimelineSchema = useEditorStore((s) => s.refreshTimelineSchema);
  const tl = useTimelineStore();

  const seqHostRef = useRef<HTMLDivElement | null>(null);
  const rulerHostRef = useRef<HTMLDivElement | null>(null);
  const lanesHostRef = useRef<HTMLDivElement | null>(null);
  const scrollBodyRef = useRef<HTMLDivElement | null>(null);
  const scrollInnerRef = useRef<HTMLDivElement | null>(null);
  const activeDragCleanupRef = useRef<(() => void) | null>(null);
  const isMountedRef = useRef(true);

  const [seqWidth, setSeqWidth] = useState(0);
  const [rulerWidth, setRulerWidth] = useState(800);
  const [lanesWidth, setLanesWidth] = useState(800);
  const [isPanning, setIsPanning] = useState(false);
  const [isResizingHeader, setIsResizingHeader] = useState(false);
  const [draftDuration, setDraftDuration] = useState<number | null>(null);
  const [dragPreview, setDragPreview] = useState<DragPreview | null>(null);
  const [snapGuide, setSnapGuide] = useState<number | null>(null);

  const [renamingInput, setRenamingInput] = useState<{ idx: number; value: string } | null>(null);
  const renamingInputRef = useRef(renamingInput);
  renamingInputRef.current = renamingInput;
  const inputRenameDoneRef = useRef(false);
  const [renamingTrack, setRenamingTrack] = useState<{ scope: TrackScope; trackIdx: number; value: string } | null>(null);
  const renamingTrackRef = useRef(renamingTrack);
  renamingTrackRef.current = renamingTrack;
  const trackRenameDoneRef = useRef(false);
  const [addMenuScope, setAddMenuScope] = useState<TrackScope | null>(null);
  const [addInputPopup, setAddInputPopup] = useState<{ anchor: { x: number; y: number } | null } | null>(null);
  const [ctxMenu, setCtxMenu] = useState<LaneContextMenuState | null>(null);
  const ctxMenuRef = useRef(ctxMenu);
  ctxMenuRef.current = ctxMenu;
  const [inlineAddTrackTarget, setInlineAddTrackTarget] = useState<{ inputIdx: number; trackIdx: number; itemIdx: number; animPath: string } | null>(null);
  const [draggingInlineKey, setDraggingInlineKey] = useState(false);
  const [reorderDrag, setReorderDrag] = useState<ReorderDragState | null>(null);

  const doc = activeKind === 'timeline' && document ? (document as TimelineData) : null;
  const hasDoc = doc !== null;
  const globalTracks = doc?.tracks ?? [];
  const inputs = doc?.inputs ?? [];
  const animNodes = useMemo(() => collectAnimNodes(assetTree), [assetTree]);
  const firstAnimPath = animNodes[0]?.path ?? '';
  const isLive = liveLink.connectionState === 'connected';
  const schemaSnap = timelineSchema.snapshot;
  const editorSchema = schemaSnap?.status === 'ready' ? schemaSnap.schema : null;
  const liveTargetsByInputIdx = useMemo(
    () => inputs.map((inp) => (isLive ? resolveInputLiveTargetId(inp, liveLink.timelineInputMappings, liveLink.targets, editorSchema) : null)),
    [inputs, isLive, liveLink.timelineInputMappings, liveLink.targets, editorSchema],
  );

  const animRefCounts = useMemo(() => {
    const counts = new Map<string, number>();
    const scan = (tracks?: readonly TimelineTrackData[]) => {
      for (const tr of tracks ?? []) {
        if (tr.kind !== 'animation') continue;
        for (const c of tr.clips ?? []) {
          const k = canonicalDocKey(c.clip ?? '');
          if (k) counts.set(k, (counts.get(k) ?? 0) + 1);
        }
      }
    };
    scan(globalTracks);
    for (const inp of inputs) scan(inp.tracks);
    return counts;
  }, [globalTracks, inputs]);

  const resolveSharedAnimEntry = useCallback((animPath: string): SharedDocumentEntry | null => {
    const key = canonicalDocKey(animPath);
    if (!key) return null;
    const tab = openTabs.find((t) => canonicalDocKey(t.path) === key);
    if (tab) return tab;
    return linkedDocs[key] ?? null;
  }, [openTabs, linkedDocs]);

  const maxAllowedHeaderWidth = seqWidth > 0
    ? Math.max(MIN_TIMELINE_HEADER_WIDTH, Math.min(MAX_TIMELINE_HEADER_WIDTH, seqWidth - 220))
    : MAX_TIMELINE_HEADER_WIDTH;
  const headerWidth = Math.min(tl.headerWidth, maxAllowedHeaderWidth);
  const maxAllowedHeaderWidthRef = useRef(maxAllowedHeaderWidth);
  maxAllowedHeaderWidthRef.current = maxAllowedHeaderWidth;
  const isGroupExpandForced = tl.searchQuery.trim().length > 0 || tl.viewFilter === 'expandedInline';
  const rowH = tl.compactMode ? COMPACT_ROW_H : NORMAL_ROW_H;
  const inlineHeaderH = tl.compactMode ? COMPACT_INLINE_HEADER_H : NORMAL_INLINE_HEADER_H;
  const inlineRowH = tl.compactMode ? COMPACT_INLINE_ROW_H : NORMAL_INLINE_ROW_H;
  const pinnedBarH = tl.compactMode ? PINNED_BAR_H_COMPACT : PINNED_BAR_H_NORMAL;

  // Single precomputed view plan shared 1:1 by left headers and right lanes (guarantees single-instance mounting & alignment).
  const viewPlan = useMemo(() => {
    const pinnedTracks: VisibleTrackPlan[] = [];
    const groups: VisibleGroupPlan[] = [];
    let pinnedCount = 0;
    let expandedInlineTrackCount = 0;

    if (!doc) {
      return { pinnedTracks, groups, pinnedCount, expandedInlineTrackCount, isEmptyView: false, hasPinnedAndMain: false };
    }

    const q = tl.searchQuery.trim().toLowerCase();
    const hasSearch = q.length > 0;
    const viewFilter = tl.viewFilter;

    const evalTrack = (
      scope: TrackScope,
      scopeKey: string,
      originLabel: string,
      originTitle: string,
      inputSchema: TimelineInputSchema | null,
      trackIdx: number,
      track: TimelineTrackData,
      groupMatched: boolean,
    ): VisibleTrackPlan | null => {
      const pinKey = makePinnedTrackKey(scope, trackIdx);
      const isPinned = Boolean(tl.pinnedTrackKeys[pinKey]);
      if (isPinned) pinnedCount++;

      // Gather expanded inline clips on this animation track.
      const expandedItems: Array<{ itemIdx: number; animPath: string; animDoc: AnimationClipData | null }> = [];
      if (scope !== 'global' && track.kind === 'animation') {
        (track.clips ?? []).forEach((clip, itemIdx) => {
          const clipKey = makeInlineClipKey(scope, trackIdx, itemIdx);
          if (!tl.expandedInlineClips[clipKey]) return;
          const animPath = toCanonicalAssetPath(clip.clip ?? '');
          if (!animPath) return;
          const entry = resolveSharedAnimEntry(animPath);
          const animDoc = entry && entry.kind === 'anim' && entry.document !== null ? (entry.document as AnimationClipData) : null;
          expandedItems.push({ itemIdx, animPath, animDoc });
        });
      }
      const hasExpanded = expandedItems.length > 0;
      if (hasExpanded) expandedInlineTrackCount++;

      // Apply viewFilter eligibility.
      const filterEligible = viewFilter === 'all'
        || (viewFilter === 'pinned' && isPinned)
        || (viewFilter === 'expandedInline' && (hasExpanded || isPinned));
      if (!filterEligible) return null;

      if (!hasSearch) {
        return {
          scope,
          scopeKey,
          originLabel,
          originTitle,
          inputSchema,
          trackIdx,
          track,
          pinKey,
          isPinned,
          visibleInlineClips: expandedItems.map((it) => ({ itemIdx: it.itemIdx, animTrackIndices: null })),
        };
      }

      const meta = TRACK_META[track.kind];
      const trackSelfMatched = (track.name ?? '').toLowerCase().includes(q)
        || meta.label.toLowerCase().includes(q)
        || track.kind.toLowerCase().includes(q)
        || (track.target ?? '').toLowerCase().includes(q)
        || (track.kind === 'animation' && (track.clips ?? []).some((c) => {
          const p = toCanonicalAssetPath(c.clip ?? '');
          return p.toLowerCase().includes(q) || basenameOf(p).toLowerCase().includes(q);
        }));

      const visibleInlineClips: VisibleInlineClipFilter[] = [];
      for (const it of expandedItems) {
        const clipPathMatched = it.animPath.toLowerCase().includes(q) || basenameOf(it.animPath).toLowerCase().includes(q);
        if (groupMatched || trackSelfMatched || clipPathMatched) {
          visibleInlineClips.push({ itemIdx: it.itemIdx, animTrackIndices: null });
          continue;
        }
        const matchedSubIndices: number[] = [];
        (it.animDoc?.tracks ?? []).forEach((animTrack, animTrackIdx) => {
          if (animTrack.property.toLowerCase().includes(q) || animTrack.type.toLowerCase().includes(q)) {
            matchedSubIndices.push(animTrackIdx);
          }
        });
        if (matchedSubIndices.length > 0) {
          visibleInlineClips.push({ itemIdx: it.itemIdx, animTrackIndices: matchedSubIndices });
        }
      }

      if (!groupMatched && !trackSelfMatched && visibleInlineClips.length === 0) return null;

      return {
        scope,
        scopeKey,
        originLabel,
        originTitle,
        inputSchema,
        trackIdx,
        track,
        pinKey,
        isPinned,
        visibleInlineClips,
      };
    };

    // Global group
    const globalMatched = hasSearch && ('global'.includes(q) || 'timelinecontext'.includes(q) || '全局'.includes(q));
    const globalUnpinned: VisibleTrackPlan[] = [];
    globalTracks.forEach((track, trackIdx) => {
      const plan = evalTrack('global', 'global', 'Global', '来源：Global (TimelineContext)', null, trackIdx, track, globalMatched);
      if (!plan) return;
      if (plan.isPinned) pinnedTracks.push(plan);
      else globalUnpinned.push(plan);
    });
    if (
      (viewFilter === 'all' && (!hasSearch || globalMatched || globalUnpinned.length > 0))
      || (viewFilter === 'expandedInline' && globalUnpinned.length > 0)
    ) {
      groups.push({
        kind: 'global',
        scope: 'global',
        inputSchema: null,
        collapsed: hasSearch || viewFilter === 'expandedInline' ? false : tl.globalCollapsed,
        tracks: globalUnpinned,
      });
    }

    // Input groups
    inputs.forEach((input, inputIdx) => {
      const inputSchema = findInputSchema(editorSchema, input.type);
      const inputMatched = hasSearch && (
        (input.id ?? '').toLowerCase().includes(q)
        || (input.type ?? '').toLowerCase().includes(q)
      );
      const originLabel = input.id || '<未命名>';
      const originTitle = `来源：${originLabel} (${input.type})`;
      const inputUnpinned: VisibleTrackPlan[] = [];
      (input.tracks ?? []).forEach((track, trackIdx) => {
        const plan = evalTrack(inputIdx, input.id ?? '', originLabel, originTitle, inputSchema, trackIdx, track, inputMatched);
        if (!plan) return;
        if (plan.isPinned) pinnedTracks.push(plan);
        else inputUnpinned.push(plan);
      });

      if (
        (viewFilter === 'all' && (!hasSearch || inputMatched || inputUnpinned.length > 0))
        || (viewFilter === 'expandedInline' && inputUnpinned.length > 0)
      ) {
        groups.push({
          kind: 'input',
          scope: inputIdx,
          inputIdx,
          input,
          inputSchema,
          collapsed: hasSearch || viewFilter === 'expandedInline' ? false : Boolean(tl.collapsedInputs[input.id]),
          tracks: inputUnpinned,
        });
      }
    });

    const isEmptyView = pinnedTracks.length === 0 && groups.length === 0;
    const hasPinnedAndMain = pinnedTracks.length > 0 && groups.length > 0;
    return { pinnedTracks, groups, pinnedCount, expandedInlineTrackCount, isEmptyView, hasPinnedAndMain };
  }, [
    doc, globalTracks, inputs, editorSchema, tl.viewFilter, tl.searchQuery, tl.pinnedTrackKeys,
    tl.expandedInlineClips, tl.globalCollapsed, tl.collapsedInputs, resolveSharedAnimEntry,
  ]);
  const isEmptyView = viewPlan.isEmptyView;

  // Verify whether current selection is actually visible under active viewFilter, searchQuery, pin & collapse state.
  const isSelectionVisible = useMemo(() => {
    const s = tl.selection;
    if (s.kind === 'timeline') return true;
    if (s.kind === 'globalGroup') return viewPlan.groups.some((g) => g.kind === 'global');
    if (s.kind === 'input') return viewPlan.groups.some((g) => g.kind === 'input' && g.inputIdx === s.inputIdx);
    const findVisibleTrack = (scope: TrackScope, trackIdx: number): VisibleTrackPlan | null => {
      const pinnedHit = viewPlan.pinnedTracks.find((p) => p.scope === scope && p.trackIdx === trackIdx);
      if (pinnedHit) return pinnedHit;
      for (const g of viewPlan.groups) {
        if (g.collapsed || g.scope !== scope) continue;
        const hit = g.tracks.find((p) => p.trackIdx === trackIdx);
        if (hit) return hit;
      }
      return null;
    };
    if (s.kind === 'track' || s.kind === 'event' || s.kind === 'window') {
      return findVisibleTrack(s.scope, s.trackIdx) !== null;
    }
    const trPlan = findVisibleTrack(s.inputIdx, s.trackIdx);
    if (!trPlan) return false;
    if (s.kind === 'animationClip') return true;
    const clipFilter = trPlan.visibleInlineClips.find((c) => c.itemIdx === s.itemIdx);
    if (!clipFilter) return false;
    if (s.kind === 'inlineAnimTrack') {
      return clipFilter.animTrackIndices === null || clipFilter.animTrackIndices.includes(s.animTrackIdx);
    }
    if (clipFilter.animTrackIndices === null) return s.selectedKeys.length > 0;
    return s.selectedKeys.length > 0 && s.selectedKeys.every((r) => clipFilter.animTrackIndices!.includes(r.trackIndex));
  }, [tl.selection, viewPlan]);
  const isSelectionVisibleRef = useRef(isSelectionVisible);
  isSelectionVisibleRef.current = isSelectionVisible;

  useEffect(() => {
    activeDragCleanupRef.current?.();
    activeDragCleanupRef.current = null;
    useTimelineStore.getState().resetForDocument();
    setDraftDuration(null);
    setDragPreview(null);
    setSnapGuide(null);
    setRenamingInput(null);
    setRenamingTrack(null);
    setAddMenuScope(null);
    setAddInputPopup(null);
    setCtxMenu(null);
    setInlineAddTrackTarget(null);
    setDraggingInlineKey(false);
    setReorderDrag(null);
  }, [activeAssetPath]);

  // Keep expanded inline clips synced with shared document store; react to deletions/renames so deleted files never stick on loading.
  useEffect(() => {
    if (!doc) return;
    const expandedKeys = Object.keys(tl.expandedInlineClips);
    if (expandedKeys.length === 0) return;
    const ed = useEditorStore.getState();
    for (const ck of expandedKeys) {
      const parts = ck.split(':');
      const iIdx = Number(parts[0]);
      const tIdx = Number(parts[1]);
      const cIdx = Number(parts[2]);
      const tr = doc.inputs?.[iIdx]?.tracks?.[tIdx];
      const clip = tr?.kind === 'animation' ? tr.clips?.[cIdx] : undefined;
      const animPath = clip ? toCanonicalAssetPath(clip.clip ?? '') : '';
      if (!clip || !animPath) {
        useTimelineStore.getState().collapseInlineClip(ck);
        continue;
      }
      const existing = ed.getDocumentEntry(animPath);
      if (!existing) {
        void ed.ensureDocumentLoaded(animPath);
      }
    }
  }, [doc, tl.expandedInlineClips, linkedDocs, openTabs]);

  useEffect(() => {
    isMountedRef.current = true;
    return () => {
      isMountedRef.current = false;
      activeDragCleanupRef.current?.();
      activeDragCleanupRef.current = null;
    };
  }, []);

  useEffect(() => {
    setCtxMenu(null);
  }, [doc]);

  useEffect(() => {
    if (!ctxMenu) return;
    const onEsc = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setCtxMenu(null);
    };
    window.addEventListener('keydown', onEsc);
    return () => window.removeEventListener('keydown', onEsc);
  }, [ctxMenu]);

  useEffect(() => {
    const el = seqHostRef.current;
    if (!el) return;
    setSeqWidth(Math.floor(el.clientWidth));
    const ro = new ResizeObserver((entries) => {
      const r = entries[0]?.contentRect;
      if (r && r.width > 0) setSeqWidth(Math.floor(r.width));
    });
    ro.observe(el);
    return () => ro.disconnect();
  }, [hasDoc]);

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
    const el = lanesHostRef.current;
    if (!el) return;
    setLanesWidth(Math.max(160, Math.floor(el.clientWidth)));
    const ro = new ResizeObserver((entries) => {
      const r = entries[0]?.contentRect;
      if (r && r.width > 0) setLanesWidth(Math.max(160, Math.floor(r.width)));
    });
    ro.observe(el);
    return () => ro.disconnect();
  }, [hasDoc, isEmptyView]);

  const totalDuration = useMemo(() => {
    if (!doc) return 1;
    const docDur = typeof doc.duration === 'number' && Number.isFinite(doc.duration) && doc.duration > 0 ? doc.duration : 0;
    return Math.max(docDur, computeTimelineDuration(doc, tl.animDurations));
  }, [doc, tl.animDurations]);
  const explicitDuration = doc && typeof doc.duration === 'number' && Number.isFinite(doc.duration) && doc.duration > 0 ? doc.duration : totalDuration;
  const effectiveDuration = draftDuration ?? explicitDuration;

  const fitTimelineView = useCallback(() => {
    const usableW = Math.max(120, rulerWidth - START_LEFT);
    const targetDur = Math.max(TIMELINE_FRAME_SEC, explicitDuration);
    const nextZoom = Math.max(MIN_TIMELINE_ZOOM_PX, Math.min(MAX_TIMELINE_ZOOM_PX, usableW / (targetDur * 1.08)));
    useTimelineStore.getState().setView(nextZoom, 0);
  }, [explicitDuration, rulerWidth]);

  const fitRef = useRef(fitTimelineView);
  fitRef.current = fitTimelineView;

  // Non-passive wheel listeners: Ctrl+wheel zooms around cursor X, Shift+wheel / deltaX pans horizontally; regular vertical wheel scrolls tracks natively.
  useEffect(() => {
    const onTimeWheel = (e: WheelEvent) => {
      const target = e.currentTarget as HTMLElement | null;
      if (!target) return;
      const st = useTimelineStore.getState();

      if (e.ctrlKey || e.metaKey) {
        e.preventDefault();
        setCtxMenu(null);
        const rect = target.getBoundingClientRect();
        const lx = e.clientX - rect.left;
        const curZoom = st.pxPerSec;
        const curScroll = st.scrollX;
        const anchorT = (lx - START_LEFT + curScroll) / curZoom;
        const clampedDelta = Math.max(-180, Math.min(180, e.deltaY));
        const factor = Math.exp(-clampedDelta * 0.0018);
        const nextZoom = Math.max(MIN_TIMELINE_ZOOM_PX, Math.min(MAX_TIMELINE_ZOOM_PX, curZoom * factor));
        const nextScroll = Math.max(0, anchorT * nextZoom - lx + START_LEFT);
        st.setView(nextZoom, nextScroll);
        return;
      }

      if (e.shiftKey || Math.abs(e.deltaX) > Math.abs(e.deltaY)) {
        e.preventDefault();
        setCtxMenu(null);
        const delta = Math.abs(e.deltaX) > Math.abs(e.deltaY) ? e.deltaX : e.deltaY;
        st.setScrollX(st.scrollX + delta);
      }
    };

    const rulerEl = rulerHostRef.current;
    const lanesEl = lanesHostRef.current;
    rulerEl?.addEventListener('wheel', onTimeWheel, { passive: false });
    lanesEl?.addEventListener('wheel', onTimeWheel, { passive: false });
    return () => {
      rulerEl?.removeEventListener('wheel', onTimeWheel);
      lanesEl?.removeEventListener('wheel', onTimeWheel);
    };
  }, [hasDoc, isEmptyView]);

  useEffect(() => {
    if (!tl.playing || !doc) return;
    let raf = 0;
    let last = performance.now();
    const tick = (now: number) => {
      const dt = Math.min(0.1, (now - last) / 1000);
      last = now;
      const st = useTimelineStore.getState();
      const curDoc = useEditorStore.getState().document as TimelineData | null;
      if (!curDoc || !st.playing) return;
      const curDur = typeof curDoc.duration === 'number' && Number.isFinite(curDoc.duration) && curDoc.duration > 0 ? curDoc.duration : 0;
      const totalDur = frameToSec(Math.max(1, secToFrame(curDur || computeTimelineDuration(curDoc, st.animDurations))));
      let next = st.currentTime + dt * st.speed;
      if (next >= totalDur) {
        if (normalizeWrapMode(curDoc.wrap) === 'Loop') {
          next %= totalDur;
        } else {
          st.finishPlaybackAt(totalDur);
          return;
        }
      }
      useTimelineStore.setState({ currentTime: next });
      if (useTimelineStore.getState().playing) raf = requestAnimationFrame(tick);
    };
    raf = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(raf);
  }, [tl.playing, doc]);

  useEffect(() => {
    if (!doc) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.isComposing || e.keyCode === 229 || e.defaultPrevented) return;
      if (useEditorStore.getState().activeKind !== 'timeline') return;
      if (ctxMenuRef.current) {
        if (e.key === 'Escape') {
          e.preventDefault();
          setCtxMenu(null);
        }
        return;
      }
      if (renamingTrackRef.current || renamingInputRef.current) return;
      if (
        useTimelineStore.getState().pendingNodeCreate !== null
        || Boolean(window.document.querySelector('[role="dialog"][aria-modal="true"]'))
      ) {
        return;
      }
      const el = e.target as HTMLElement | null;
      if (el && (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.tagName === 'SELECT' || el.isContentEditable)) return;
      if (e.target instanceof Element && Boolean(e.target.closest('[role="menu"], [role="menuitem"]'))) return;

      if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey) {
        const hasTextSel = Boolean(window.getSelection()?.toString());
        if (!hasTextSel && (e.code === 'KeyC' || e.code === 'KeyV')) {
          const curSel = useTimelineStore.getState().selection;
          if (curSel.kind === 'inlineAnimTrack' || curSel.kind === 'inlineAnimKeys') {
            e.preventDefault();
            return;
          }
        }
        if (!hasTextSel && e.code === 'KeyC') {
          if (copySelectedItem()) e.preventDefault();
          return;
        }
        if (!hasTextSel && e.code === 'KeyV') {
          if (pasteClipboardAtPlayhead()) e.preventDefault();
          return;
        }
      }

      if (e.code === 'Space' && !e.repeat) {
        e.preventDefault();
        if (el?.tagName === 'BUTTON') el.blur();
        useTimelineStore.getState().togglePlaying();
      } else if (e.altKey && !e.ctrlKey && !e.metaKey && (e.key === 'ArrowLeft' || e.key === 'ArrowRight')) {
        if (!isSelectionVisibleRef.current) return;
        const curDoc = useEditorStore.getState().document as TimelineData | null;
        const curSel = useTimelineStore.getState().selection;
        if (!curDoc) return;
        const deltaF = e.key === 'ArrowRight' ? 1 : -1;
        if (curSel.kind === 'event') {
          const tr = getTrackAtScope(curDoc, curSel.scope, curSel.trackIdx);
          const ev = tr?.kind === 'event' ? tr.events?.[curSel.itemIdx] : undefined;
          if (!ev) return;
          e.preventDefault();
          const curF = secToFrame(ev.t);
          const nextF = Math.max(0, curF + deltaF);
          if (nextF === curF) return;
          mutateTrack(curSel.scope, curSel.trackIdx, (track) => {
            if (track.kind !== 'event' || !track.events?.[curSel.itemIdx]) return track;
            const events = track.events.slice();
            events[curSel.itemIdx] = { ...events[curSel.itemIdx], t: frameToSec(nextF) };
            return { ...track, events };
          }, true);
        } else if (curSel.kind === 'window') {
          const tr = getTrackAtScope(curDoc, curSel.scope, curSel.trackIdx);
          const win = tr?.kind === 'window' ? tr.windows?.[curSel.itemIdx] : undefined;
          if (!win) return;
          e.preventDefault();
          const startF = secToFrame(win.start);
          const endF = Math.max(startF, secToFrame(win.end));
          const durF = endF - startF;
          const nextStartF = Math.max(0, startF + deltaF);
          if (nextStartF === startF) return;
          mutateTrack(curSel.scope, curSel.trackIdx, (track) => {
            if (track.kind !== 'window' || !track.windows?.[curSel.itemIdx]) return track;
            const windows = track.windows.slice();
            windows[curSel.itemIdx] = { ...windows[curSel.itemIdx], start: frameToSec(nextStartF), end: frameToSec(nextStartF + durF) };
            return { ...track, windows };
          }, true);
        } else if (curSel.kind === 'animationClip') {
          const tr = getTrackAtScope(curDoc, curSel.inputIdx, curSel.trackIdx);
          const clip = tr?.kind === 'animation' ? tr.clips?.[curSel.itemIdx] : undefined;
          if (!clip) return;
          e.preventDefault();
          const startF = secToFrame(clip.start);
          const nextStartF = Math.max(0, startF + deltaF);
          if (nextStartF === startF) return;
          mutateTrack<TimelineAnimationTrackData>(curSel.inputIdx, curSel.trackIdx, (track) => {
            const clips = (track.clips ?? []).slice();
            if (!clips[curSel.itemIdx]) return track;
            clips[curSel.itemIdx] = { ...clips[curSel.itemIdx], start: frameToSec(nextStartF) };
            return { ...track, clips };
          }, true);
        } else if (curSel.kind === 'inlineAnimKeys') {
          const entry = useEditorStore.getState().getDocumentEntry(curSel.animPath);
          const animDoc = entry?.kind === 'anim' ? (entry.document as AnimationClipData | null) : null;
          if (!animDoc || curSel.selectedKeys.length === 0) return;
          e.preventDefault();
          let minF = Infinity;
          for (const r of curSel.selectedKeys) {
            const k = animDoc.tracks?.[r.trackIndex]?.curve?.keys?.[r.keyIndex];
            if (k) minF = Math.min(minF, secToFrame(k.t));
          }
          if (deltaF < 0 && (!Number.isFinite(minF) || minF <= 0)) return;
          let nextRefs = curSel.selectedKeys;
          const ok = mutateInlineAnimDoc(curSel.animPath, (prev) => {
            const res = moveKeyframesByDelta(prev, curSel.selectedKeys, deltaF);
            nextRefs = res.nextRefs;
            return res.nextClip;
          }, { recordUndo: true });
          if (ok) {
            useTimelineStore.getState().setSelection({ ...curSel, selectedKeys: nextRefs });
          }
        }
      } else if (!e.ctrlKey && !e.metaKey && !e.altKey && (e.key === ',' || e.key === 'ArrowLeft')) {
        e.preventDefault();
        useTimelineStore.getState().stepFrame(-1);
      } else if (!e.ctrlKey && !e.metaKey && !e.altKey && (e.key === '.' || e.key === 'ArrowRight')) {
        e.preventDefault();
        useTimelineStore.getState().stepFrame(1);
      } else if (!e.ctrlKey && !e.metaKey && !e.altKey && e.key === 'Home') {
        e.preventDefault();
        useTimelineStore.getState().resetToStart();
      } else if (!e.ctrlKey && !e.metaKey && !e.altKey && (e.key === 'f' || e.key === 'F')) {
        e.preventDefault();
        fitRef.current();
      } else if (e.key === 'Delete' || e.key === 'Backspace') {
        if (isSelectionVisibleRef.current && deleteSelectedItem()) e.preventDefault();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [doc]);

  const blurActiveEditable = useCallback((eventTarget?: EventTarget | null) => {
    const active = window.document.activeElement;
    if (!(active instanceof HTMLElement)) return;
    if (eventTarget instanceof Node && active.contains(eventTarget)) return;
    if (active.tagName === 'INPUT' || active.tagName === 'TEXTAREA' || active.tagName === 'SELECT' || active.isContentEditable) {
      active.blur();
    }
  }, []);

  const startHeaderResize = useCallback((e: React.PointerEvent) => {
    if (e.button !== 0) return;
    blurActiveEditable(e.target);
    e.preventDefault();
    e.stopPropagation();
    activeDragCleanupRef.current?.();
    setCtxMenu(null);
    const startX = e.clientX;
    const maxW = maxAllowedHeaderWidthRef.current;
    const startW = Math.min(useTimelineStore.getState().headerWidth, maxW);
    let latestW = startW;
    let moved = false;
    window.document.body.style.cursor = 'col-resize';
    window.document.body.style.userSelect = 'none';
    setIsResizingHeader(true);
    let cleanup: () => void = () => {};
    cleanup = bindDrag(
      (ev) => {
        moved = true;
        latestW = Math.max(MIN_TIMELINE_HEADER_WIDTH, Math.min(maxAllowedHeaderWidthRef.current, Math.round(startW + (ev.clientX - startX))));
        useTimelineStore.getState().setHeaderWidth(latestW, false);
      },
      () => {
        if (activeDragCleanupRef.current === cleanup) activeDragCleanupRef.current = null;
        window.document.body.style.cursor = '';
        window.document.body.style.userSelect = '';
        if (moved) useTimelineStore.getState().setHeaderWidth(latestW, true);
        if (isMountedRef.current) setIsResizingHeader(false);
      },
    );
    activeDragCleanupRef.current = cleanup;
  }, [blurActiveEditable]);

  const startHorizontalPan = useCallback((e: React.PointerEvent) => {
    blurActiveEditable(e.target);
    e.preventDefault();
    e.stopPropagation();
    activeDragCleanupRef.current?.();
    setCtxMenu(null);
    const startX = e.clientX;
    const startScroll = useTimelineStore.getState().scrollX;
    const preventCtx = (ev: MouseEvent) => ev.preventDefault();
    let ctxRemoveTimer: number | null = null;
    window.addEventListener('contextmenu', preventCtx, true);
    window.document.body.style.cursor = 'grabbing';
    window.document.body.style.userSelect = 'none';
    setIsPanning(true);
    const cleanup = bindDrag(
      (ev) => useTimelineStore.getState().setScrollX(startScroll - (ev.clientX - startX)),
      (ev) => {
        if (activeDragCleanupRef.current === cleanup) activeDragCleanupRef.current = null;
        window.document.body.style.cursor = '';
        window.document.body.style.userSelect = '';
        if (isMountedRef.current) setIsPanning(false);
        if (ev === null) {
          if (ctxRemoveTimer !== null) window.clearTimeout(ctxRemoveTimer);
          window.removeEventListener('contextmenu', preventCtx, true);
        } else {
          ctxRemoveTimer = window.setTimeout(() => window.removeEventListener('contextmenu', preventCtx, true), 0);
        }
      },
    );
    activeDragCleanupRef.current = cleanup;
  }, [blurActiveEditable]);

  const startRightPanOrContextMenu = useCallback((e: React.PointerEvent, target: LaneContextTarget | null) => {
    blurActiveEditable(e.target);
    e.preventDefault();
    e.stopPropagation();
    activeDragCleanupRef.current?.();
    setCtxMenu(null);
    const startX = e.clientX;
    const startY = e.clientY;
    const startScroll = useTimelineStore.getState().scrollX;
    let panning = false;
    let ctxRemoveTimer: number | null = null;

    const preventCtx = (ev: MouseEvent) => ev.preventDefault();
    window.addEventListener('contextmenu', preventCtx, true);

    const cleanup = bindDrag(
      (ev) => {
        const dx = ev.clientX - startX;
        const dy = ev.clientY - startY;
        if (!panning) {
          if (Math.hypot(dx, dy) <= RIGHT_DRAG_THRESHOLD_PX) return;
          panning = true;
          window.document.body.style.cursor = 'grabbing';
          window.document.body.style.userSelect = 'none';
          if (isMountedRef.current) setIsPanning(true);
        }
        useTimelineStore.getState().setScrollX(startScroll - dx);
      },
      (ev) => {
        if (activeDragCleanupRef.current === cleanup) activeDragCleanupRef.current = null;
        if (panning) {
          window.document.body.style.cursor = '';
          window.document.body.style.userSelect = '';
          if (isMountedRef.current) setIsPanning(false);
        }
        if (ev === null) {
          if (ctxRemoveTimer !== null) window.clearTimeout(ctxRemoveTimer);
          window.removeEventListener('contextmenu', preventCtx, true);
          return;
        }
        ctxRemoveTimer = window.setTimeout(() => window.removeEventListener('contextmenu', preventCtx, true), 0);
        const dragged = panning || Math.hypot(ev.clientX - startX, ev.clientY - startY) > RIGHT_DRAG_THRESHOLD_PX;
        if (!dragged && ev.type === 'pointerup' && target && isMountedRef.current) {
          if (target.kind === 'item') {
            if (target.itemKind === 'animationClip' && target.scope !== 'global') {
              useTimelineStore.getState().setSelection({
                kind: 'animationClip', inputIdx: target.scope, trackIdx: target.trackIdx, itemIdx: target.itemIdx,
              });
            } else if (target.itemKind === 'event' || target.itemKind === 'window') {
              useTimelineStore.getState().setSelection({
                kind: target.itemKind, scope: target.scope, trackIdx: target.trackIdx, itemIdx: target.itemIdx,
              });
            }
          }
          const x = Math.max(8, Math.min(window.innerWidth - 8, ev.clientX));
          const y = Math.max(8, Math.min(window.innerHeight - 8, ev.clientY));
          setCtxMenu({ x, y, target });
        }
      },
    );
    activeDragCleanupRef.current = cleanup;
  }, [blurActiveEditable]);

  const collectSnapTargets = useCallback((exclude?: { kind: DragItemKind; scope: TrackScope; trackIdx: number; itemIdx: number }): number[] => {
    const targets: number[] = [0, frameToSec(secToFrame(explicitDuration)), frameToSec(secToFrame(useTimelineStore.getState().currentTime))];
    const curDoc = useEditorStore.getState().document as TimelineData | null;
    const animDurs = useTimelineStore.getState().animDurations;
    if (!curDoc) return targets;

    const scanTracks = (scope: TrackScope, tracks?: readonly TimelineTrackData[]) => {
      (tracks ?? []).forEach((tr, tIdx) => {
        if (tr.kind === 'animation') {
          (tr.clips ?? []).forEach((c, iIdx) => {
            if (exclude?.kind === 'animationClip' && exclude.scope === scope && exclude.trackIdx === tIdx && exclude.itemIdx === iIdx) return;
            const sF = secToFrame(c.start);
            const durF = Math.max(1, secToFrame(c.duration > 0 ? c.duration : (animDurs[toCanonicalAssetPath(c.clip)] ?? 0.5)));
            targets.push(frameToSec(sF), frameToSec(sF + durF));
          });
        } else if (tr.kind === 'window') {
          (tr.windows ?? []).forEach((w, iIdx) => {
            if (exclude?.kind === 'window' && exclude.scope === scope && exclude.trackIdx === tIdx && exclude.itemIdx === iIdx) return;
            const sF = secToFrame(w.start);
            const eF = Math.max(sF, secToFrame(w.end));
            targets.push(frameToSec(sF), frameToSec(eF));
          });
        } else {
          (tr.events ?? []).forEach((ev, iIdx) => {
            if (exclude?.kind === 'event' && exclude.scope === scope && exclude.trackIdx === tIdx && exclude.itemIdx === iIdx) return;
            targets.push(frameToSec(secToFrame(ev.t)));
          });
        }
      });
    };

    scanTracks('global', curDoc.tracks);
    (curDoc.inputs ?? []).forEach((inp, idx) => scanTracks(idx, inp.tracks));
    return targets;
  }, [explicitDuration]);

  const commitItemBounds = useCallback((
    kind: DragItemKind, scope: TrackScope, trackIdx: number, itemIdx: number, rawStart: number, rawEnd: number, isResize: boolean,
  ) => {
    const startF = secToFrame(rawStart);
    const nextStart = frameToSec(startF);
    if (kind === 'event') {
      mutateTrack(scope, trackIdx, (tr) => {
        if (tr.kind !== 'event' || !tr.events?.[itemIdx]) return tr;
        if (secToFrame(tr.events[itemIdx].t) === startF) return tr;
        const events = tr.events.slice();
        events[itemIdx] = { ...events[itemIdx], t: nextStart };
        return { ...tr, events };
      }, true);
      return;
    }

    if (kind === 'animationClip') {
      mutateTrack<TimelineAnimationTrackData>(scope, trackIdx, (tr) => {
        const clips = (tr.clips ?? []).slice();
        const c = clips[itemIdx];
        if (!c) return tr;
        const nextDurF = Math.max(1, secToFrame(rawEnd) - startF);
        const nextDur = isResize ? frameToSec(nextDurF) : c.duration;
        if (secToFrame(c.start) === startF && (!isResize || secToFrame(c.duration) === nextDurF)) return tr;
        clips[itemIdx] = { ...c, start: nextStart, duration: nextDur };
        return { ...tr, clips };
      }, true);
      return;
    }

    const endF = Math.max(startF, secToFrame(rawEnd));
    const nextEnd = frameToSec(endF);
    mutateTrack(scope, trackIdx, (tr) => {
      if (tr.kind !== 'window' || !tr.windows?.[itemIdx]) return tr;
      const w = tr.windows[itemIdx];
      if (secToFrame(w.start) === startF && secToFrame(w.end) === endF) return tr;
      const windows = tr.windows.slice();
      windows[itemIdx] = { ...w, start: nextStart, end: nextEnd };
      return { ...tr, windows };
    }, true);
  }, []);

  const startItemDrag = useCallback((
    e: React.PointerEvent,
    item: { kind: DragItemKind; scope: TrackScope; trackIdx: number; itemIdx: number; start: number; end: number },
    mode: DragMode,
  ) => {
    if (e.button === 1 || e.button === 2) return;
    if (e.button !== 0) return;
    blurActiveEditable(e.target);
    e.stopPropagation();
    e.preventDefault();

    if (item.kind === 'animationClip' && item.scope !== 'global') {
      useTimelineStore.getState().setSelection({
        kind: 'animationClip', inputIdx: item.scope, trackIdx: item.trackIdx, itemIdx: item.itemIdx,
      });
    } else if (item.kind === 'event' || item.kind === 'window') {
      useTimelineStore.getState().setSelection({
        kind: item.kind, scope: item.scope, trackIdx: item.trackIdx, itemIdx: item.itemIdx,
      });
    }

    const startClientX = e.clientX;
    const origStartF = secToFrame(item.start);
    const minDurF = item.kind === 'window' ? 0 : 1;
    const origEndF = Math.max(origStartF + minDurF, secToFrame(item.end));
    const origDurF = origEndF - origStartF;
    const origStartSec = frameToSec(origStartF);
    const origEndSec = frameToSec(origEndF);
    const snapTargets = collectSnapTargets(item);

    let moved = false;
    let latestStart = origStartSec;
    let latestEnd = origEndSec;

    activeDragCleanupRef.current?.();
    window.document.body.style.cursor = mode === 'move' ? 'grabbing' : 'ew-resize';
    window.document.body.style.userSelect = 'none';

    let cleanup: () => void = () => {};
    cleanup = bindDrag(
      (ev) => {
        const dx = ev.clientX - startClientX;
        if (!moved && Math.abs(dx) < 3) return;
        moved = true;

        const st = useTimelineStore.getState();
        const dt = dx / st.pxPerSec;
        const useSnap = st.snapEnabled && !ev.altKey;
        const thresholdSec = 8 / st.pxPerSec;

        if (item.kind === 'event') {
          const snapped = snapTime(Math.max(0, origStartSec + dt), useSnap, st.snapFrames, snapTargets, thresholdSec);
          latestStart = snapped.time;
          latestEnd = snapped.time;
          setSnapGuide(snapped.guide);
        } else if (mode === 'move') {
          const rawStart = Math.max(0, origStartSec + dt);
          const rawEnd = rawStart + origDurF / EDITOR_FPS;
          const leadSnap = snapTime(rawStart, useSnap, st.snapFrames, snapTargets, thresholdSec);
          const trailSnap = snapTime(rawEnd, useSnap, st.snapFrames, snapTargets, thresholdSec);
          if (trailSnap.guide !== null && (leadSnap.guide === null || Math.abs(trailSnap.time - rawEnd) < Math.abs(leadSnap.time - rawStart))) {
            const nextStartF = Math.max(0, secToFrame(trailSnap.time) - origDurF);
            latestStart = frameToSec(nextStartF);
            latestEnd = frameToSec(nextStartF + origDurF);
            setSnapGuide(trailSnap.guide);
          } else {
            const nextStartF = secToFrame(leadSnap.time);
            latestStart = frameToSec(nextStartF);
            latestEnd = frameToSec(nextStartF + origDurF);
            setSnapGuide(leadSnap.guide);
          }
        } else if (mode === 'resize-left') {
          const maxStartF = Math.max(0, origEndF - minDurF);
          const rawStart = Math.max(0, Math.min(frameToSec(maxStartF), origStartSec + dt));
          const snapped = snapTime(rawStart, useSnap, st.snapFrames, snapTargets, thresholdSec);
          const nextStartF = Math.min(maxStartF, secToFrame(snapped.time));
          latestStart = frameToSec(nextStartF);
          latestEnd = origEndSec;
          setSnapGuide(snapped.guide);
        } else {
          const minEndF = origStartF + minDurF;
          const rawEnd = Math.max(frameToSec(minEndF), origEndSec + dt);
          const snapped = snapTime(rawEnd, useSnap, st.snapFrames, snapTargets, thresholdSec);
          const nextEndF = Math.max(minEndF, secToFrame(snapped.time));
          latestStart = origStartSec;
          latestEnd = frameToSec(nextEndF);
          setSnapGuide(snapped.guide);
        }

        setDragPreview({
          kind: item.kind, scope: item.scope, trackIdx: item.trackIdx, itemIdx: item.itemIdx,
          start: latestStart, end: latestEnd,
        });
      },
      (ev) => {
        if (activeDragCleanupRef.current === cleanup) activeDragCleanupRef.current = null;
        window.document.body.style.cursor = '';
        window.document.body.style.userSelect = '';
        if (isMountedRef.current) {
          setDragPreview(null);
          setSnapGuide(null);
        }
        if (moved && ev !== null) {
          commitItemBounds(item.kind, item.scope, item.trackIdx, item.itemIdx, latestStart, latestEnd, mode !== 'move');
        }
      },
    );
    activeDragCleanupRef.current = cleanup;
  }, [blurActiveEditable, collectSnapTargets, commitItemBounds]);

  const startReorderDrag = useCallback((e: React.PointerEvent, target: ReorderDragTarget) => {
    if (e.button !== 0) return;
    blurActiveEditable(e.target);
    e.stopPropagation();
    e.preventDefault();
    activeDragCleanupRef.current?.();

    const initEd = useEditorStore.getState();
    const lockedActivePath = initEd.activeAssetPath;
    const lockedHistoryNonce = initEd.historyNonce;
    const lockedOwnerTabKey = lockedActivePath ? canonicalDocKey(lockedActivePath) : undefined;
    const startX = e.clientX;
    const startY = e.clientY;
    let latestClientY = startY;
    let activated = false;
    let cancelled = false;
    let latestRawInsertSlot: number | null = null;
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
      const placement = computeReorderPlacement(target, clientY, container);
      latestRawInsertSlot = placement.rawInsertSlot;
      if (
        !hasRenderedDrag
        || placement.rawInsertSlot !== lastRenderedSlot
        || placement.indicatorY !== lastRenderedIndicatorY
      ) {
        hasRenderedDrag = true;
        lastRenderedSlot = placement.rawInsertSlot;
        lastRenderedIndicatorY = placement.indicatorY;
        if (isMountedRef.current) {
          setReorderDrag({ target, rawInsertSlot: placement.rawInsertSlot, indicatorY: placement.indicatorY });
        }
      }
    };

    const scrollEl = scrollBodyRef.current;
    const onScroll = () => {
      if (!activated || cancelled) return;
      recomputePlacement(latestClientY);
    };
    scrollEl?.addEventListener('scroll', onScroll, { passive: true });

    const commitReorder = (insertSlot: number) => {
      const curEd = useEditorStore.getState();
      if (curEd.historyNonce !== lockedHistoryNonce || curEd.activeAssetPath !== lockedActivePath) return;

      if (target.kind === 'track') {
        reorderTimelineTracks(target.scope, target.fromRawIdx, insertSlot);
        return;
      }

      if (target.kind === 'input') {
        reorderTimelineInputs(target.fromInputIdx, insertSlot);
        return;
      }

      reorderInlineAnimTracks(
        target.inputIdx, target.trackIdx, target.itemIdx, target.animPath, target.fromAnimIdx, insertSlot, lockedOwnerTabKey,
      );
    };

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
          if (Math.hypot(ev.clientX - startX, ev.clientY - startY) <= REORDER_DRAG_THRESHOLD_PX) return;
          activated = true;
          setRenamingInput(null);
          setRenamingTrack(null);
          setAddMenuScope(null);
          setAddInputPopup(null);
          setCtxMenu(null);
          setInlineAddTrackTarget(null);
          useTimelineStore.getState().setPendingNodeCreate(null);
          window.document.body.style.cursor = 'grabbing';
          window.document.body.style.userSelect = 'none';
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
        if (activeDragCleanupRef.current === abortDrag) activeDragCleanupRef.current = null;
        if (activated) {
          window.document.body.style.cursor = '';
          window.document.body.style.userSelect = '';
        }
        if (activated && !cancelled && ev !== null && ev.type === 'pointerup') {
          latestClientY = ev.clientY;
          const container = scrollInnerRef.current;
          if (container) {
            latestRawInsertSlot = computeReorderPlacement(target, latestClientY, container).rawInsertSlot;
          }
        }
        if (isMountedRef.current) setReorderDrag(null);
        if (activated && !cancelled && ev !== null && ev.type === 'pointerup' && latestRawInsertSlot !== null) {
          commitReorder(latestRawInsertSlot);
        }
      },
    );
    activeDragCleanupRef.current = abortDrag;
  }, [blurActiveEditable]);

  // Input & Track CRUD handlers
  const handleAddInput = (schema: TimelineInputSchema) => {
    const newInput = createInput(schema, inputs);
    const nextIdx = inputs.length;
    updateTimelineDoc((prev) => ({ ...prev, inputs: [...(prev.inputs ?? []), newInput] }));
    tl.setInputCollapsed(newInput.id, false);
    tl.setSelection({ kind: 'input', inputIdx: nextIdx });
  };

  const openAddInputPicker = (e: React.MouseEvent<HTMLElement>) => {
    const rect = e.currentTarget.getBoundingClientRect();
    setAddInputPopup({ anchor: { x: rect.left, y: rect.bottom + 4 } });
  };

  const startRenameInput = (idx: number, currentId: string) => {
    inputRenameDoneRef.current = false;
    setRenamingInput({ idx, value: currentId });
  };

  const commitRenameInput = () => {
    if (inputRenameDoneRef.current || !renamingInput) return;
    inputRenameDoneRef.current = true;
    const nextId = renamingInput.value.trim();
    const { idx } = renamingInput;
    setRenamingInput(null);
    const oldId = inputs[idx]?.id ?? '';
    if (!nextId || oldId === nextId || inputs.some((inp, i) => i !== idx && inp.id === nextId)) return;
    const oldIdStillUsed = oldId.length > 0 && inputs.some((inp, i) => i !== idx && inp.id === oldId);
    const wasCollapsed = oldId ? Boolean(tl.collapsedInputs[oldId]) : false;
    mutateInput(idx, (inp) => ({ ...inp, id: nextId }));
    if (oldId) tl.setInputCollapsed(nextId, wasCollapsed);
    if (oldId) {
      const ed = useEditorStore.getState();
      const mapped = ed.liveLink.timelineInputMappings[oldId];
      if (mapped && !ed.liveLink.timelineInputMappings[nextId]) {
        if (!oldIdStillUsed) ed.setTimelineInputMapping(oldId, '');
        ed.setTimelineInputMapping(nextId, mapped);
      }
    }
  };

  const cancelRenameInput = () => {
    inputRenameDoneRef.current = true;
    setRenamingInput(null);
  };

  const startRenameTrack = (scope: TrackScope, trackIdx: number, currentName: string) => {
    trackRenameDoneRef.current = false;
    setRenamingTrack({ scope, trackIdx, value: currentName });
  };

  const commitRenameTrack = () => {
    if (trackRenameDoneRef.current || !renamingTrack) return;
    trackRenameDoneRef.current = true;
    const { scope, trackIdx, value } = renamingTrack;
    setRenamingTrack(null);
    const curTrack = getTrackAtScope(doc, scope, trackIdx);
    if (!curTrack) return;
    const nextName = value.trim();
    if (nextName === (curTrack.name ?? '')) return;
    mutateTrack(scope, trackIdx, (tr) => ({ ...tr, name: nextName }));
  };

  const cancelRenameTrack = () => {
    trackRenameDoneRef.current = true;
    setRenamingTrack(null);
  };

  const handleDeleteInput = (inputIdx: number) => {
    const sel = useTimelineStore.getState().selection;
    const removedAnims: string[] = [];
    for (const tr of inputs[inputIdx]?.tracks ?? []) {
      if (tr.kind === 'animation') {
        for (const c of tr.clips ?? []) if (c.clip?.trim()) removedAnims.push(c.clip.trim());
      }
    }
    updateTimelineDoc((prev) => ({ ...prev, inputs: (prev.inputs ?? []).filter((_, i) => i !== inputIdx) }));
    tl.pruneInlineAfterInputDelete(inputIdx);
    if (removedAnims.length > 0) preserveOrphanDirtyLinkedAnims(removedAnims);
    if (addMenuScope === inputIdx) setAddMenuScope(null);
    setRenamingTrack(null);
    setCtxMenu(null);
    if ('inputIdx' in sel) {
      if (sel.inputIdx === inputIdx) tl.setSelection({ kind: 'timeline' });
      else if (sel.inputIdx > inputIdx) tl.setSelection({ ...sel, inputIdx: sel.inputIdx - 1 });
    } else if ('scope' in sel && typeof sel.scope === 'number') {
      if (sel.scope === inputIdx) tl.setSelection({ kind: 'timeline' });
      else if (sel.scope > inputIdx) tl.setSelection({ ...sel, scope: sel.scope - 1 });
    }
  };

  const handleAddGlobalTrack = (kind: 'event' | 'window') => {
    const tr = createTrack(kind);
    const nextIdx = globalTracks.length;
    updateTimelineDoc((prev) => ({ ...prev, tracks: [...(prev.tracks ?? []), tr] }));
    tl.setGlobalCollapsed(false);
    tl.setSelection({ kind: 'track', scope: 'global', trackIdx: nextIdx });
    setAddMenuScope(null);
  };

  const handleAddInputTrack = (inputIdx: number, targetKey: string, kind: TrackKind) => {
    const inp = inputs[inputIdx];
    if (!inp) return;
    const defaultName = kind === 'animation' ? targetKey : `${targetKey} ${TRACK_META[kind].label}`;
    const tr = createTrack(kind, { name: defaultName, target: targetKey });
    const nextIdx = (inp.tracks ?? []).length;
    mutateInput(inputIdx, (cur) => ({ ...cur, tracks: [...(cur.tracks ?? []), tr] }));
    tl.setInputCollapsed(inp.id, false);
    tl.setSelection({ kind: 'track', scope: inputIdx, trackIdx: nextIdx });
    setAddMenuScope(null);
  };

  const handleDeleteTrack = (scope: TrackScope, trackIdx: number) => {
    const sel = useTimelineStore.getState().selection;
    const targetTrack = getTrackAtScope(doc, scope, trackIdx);
    const removedAnims = targetTrack?.kind === 'animation'
      ? (targetTrack.clips ?? []).map((c) => c.clip?.trim() ?? '').filter(Boolean)
      : [];

    if (scope === 'global') {
      updateTimelineDoc((prev) => ({ ...prev, tracks: (prev.tracks ?? []).filter((_, i) => i !== trackIdx) }));
    } else {
      mutateInput(scope, (inp) => ({ ...inp, tracks: (inp.tracks ?? []).filter((_, i) => i !== trackIdx) }));
    }
    tl.pruneInlineAfterTrackDelete(scope, trackIdx);
    if (removedAnims.length > 0) preserveOrphanDirtyLinkedAnims(removedAnims);
    setRenamingTrack(null);
    setCtxMenu(null);

    if ('scope' in sel && sel.scope === scope && 'trackIdx' in sel) {
      if (sel.trackIdx === trackIdx) {
        tl.setSelection(scope === 'global' ? { kind: 'globalGroup' } : { kind: 'input', inputIdx: scope });
      } else if (sel.trackIdx > trackIdx) {
        tl.setSelection({ ...sel, trackIdx: sel.trackIdx - 1 });
      }
    } else if ('inputIdx' in sel && typeof scope === 'number' && sel.inputIdx === scope && 'trackIdx' in sel) {
      if (sel.trackIdx === trackIdx) tl.setSelection({ kind: 'input', inputIdx: scope });
      else if (sel.trackIdx > trackIdx) tl.setSelection({ ...sel, trackIdx: sel.trackIdx - 1 });
    }
  };

  const handleToggleInlineClip = (inputIdx: number, trackIdx: number, itemIdx: number, animPath: string) => {
    if (!animPath) return;
    const clipKey = makeInlineClipKey(inputIdx, trackIdx, itemIdx);
    if (useTimelineStore.getState().expandedInlineClips[clipKey]) {
      useTimelineStore.getState().collapseInlineClip(clipKey);
    } else {
      useTimelineStore.getState().setInlineClipExpanded(clipKey, true, animPath);
      void useEditorStore.getState().ensureDocumentLoaded(animPath);
    }
  };

  const handleAddInlineAnimTracks = (items: readonly TrackAddRequest[]): string | null => {
    if (!inlineAddTrackTarget) return '目标动画未就绪';
    const { inputIdx, trackIdx, itemIdx, animPath } = inlineAddTrackTarget;
    const entry = useEditorStore.getState().getDocumentEntry(animPath);
    const curDoc = entry?.kind === 'anim' ? (entry.document as AnimationClipData | null) : null;
    if (!curDoc) return '动画文档未加载';

    const curTracks = curDoc.tracks ?? [];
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

    const tr = doc?.inputs?.[inputIdx]?.tracks?.[trackIdx];
    const clip = tr?.kind === 'animation' ? tr.clips?.[itemIdx] : undefined;
    const tx = clip ? createInlineClipTimeTransform(clip) : null;
    const playheadFrame = secToFrame(useTimelineStore.getState().currentTime);
    const t0 = tx && Math.abs(tx.speedScale) > 1e-6
      ? frameToSec(Math.max(0, Math.round(tx.displayFrameToAnimFrame!(playheadFrame))))
      : frameToSec(secToFrame(clip?.clipIn ?? 0));

    const firstIdx = curTracks.length;
    const newTracks: AnimationTrackData[] = toAdd.map(({ property: clean, type }) => {
      const discrete = type === 'bool' || type === 'int' || type === 'string' || type === 'CompositeArmStretchAmount';
      return {
        type,
        property: clean,
        curve: {
          keys: [{ t: t0, v: initialInlineAnimTrackValue(clean, type), mode: discrete ? 'Step' : 'Ease', ...(discrete ? {} : { ease: 'InOutQuad' as const }) }],
          preWrap: 'Clamp',
          postWrap: 'Clamp',
        },
      };
    });

    mutateInlineAnimDoc(animPath, (prev) => ({
      ...prev,
      duration: typeof prev.duration === 'number' && prev.duration > 0 ? Math.max(prev.duration, t0) : prev.duration,
      tracks: [...(prev.tracks ?? []), ...newTracks],
    }), { recordUndo: true });

    useTimelineStore.getState().setSelection({
      kind: 'inlineAnimKeys',
      inputIdx,
      trackIdx,
      itemIdx,
      animPath,
      selectedKeys: newTracks.map((_, offset) => ({ trackIndex: firstIdx + offset, keyIndex: 0 })),
    });
    return null;
  };

  if (!doc) {
    return (
      <div className="panel">
        <div className="panel-empty">
          <Text size="xs" c="dimmed">打开 .timeline 资产后显示多轨时间轴</Text>
        </div>
      </div>
    );
  }

  const wrapMode = normalizeWrapMode(doc.wrap);
  const toggleWrap = () => updateTimelineDoc((prev) => ({ ...prev, wrap: wrapMode === 'Loop' ? 'Clamp' : 'Loop' }));
  const sel = tl.selection;
  const canDelete = isSelectionVisible && (
    sel.kind === 'animationClip'
    || sel.kind === 'event'
    || sel.kind === 'window'
    || sel.kind === 'inlineAnimKeys'
  );

  const timeToX = (t: number) => t * tl.pxPerSec - tl.scrollX + START_LEFT;
  const xToTime = (x: number) => Math.max(0, (x - START_LEFT + tl.scrollX) / tl.pxPerSec);
  const { majorFrames, minorFrames } = pickFrameStep(tl.pxPerSec);

  const visibleStartFrame = Math.max(0, Math.floor(xToTime(0) * TIMELINE_FPS));
  const visibleEndFrame = Math.ceil(xToTime(Math.max(rulerWidth, lanesWidth) + 64) * TIMELINE_FPS);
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

  const startScrub = (e: React.PointerEvent, rectLeft: number) => {
    if (e.button === 2 || e.button === 1) {
      startHorizontalPan(e);
      return;
    }
    if (e.button !== 0) return;
    blurActiveEditable(e.target);
    e.preventDefault();
    activeDragCleanupRef.current?.();
    tl.setPlaying(false);
    const apply = (cx: number, altKey: boolean) => {
      const raw = xToTime(cx - rectLeft);
      const st = useTimelineStore.getState();
      const next = snapTime(raw, st.snapEnabled && !altKey, st.snapFrames, [], 0).time;
      st.setCurrentTime(next);
    };
    apply(e.clientX, e.altKey);
    let cleanup: () => void = () => {};
    cleanup = bindDrag(
      (ev) => apply(ev.clientX, ev.altKey),
      () => {
        if (activeDragCleanupRef.current === cleanup) activeDragCleanupRef.current = null;
      },
    );
    activeDragCleanupRef.current = cleanup;
  };

  const startDurationDrag = (e: React.PointerEvent) => {
    if (e.button !== 0) return;
    blurActiveEditable(e.target);
    e.stopPropagation();
    e.preventDefault();
    activeDragCleanupRef.current?.();
    const rectLeft = rulerHostRef.current?.getBoundingClientRect().left ?? 0;
    const initialDur = frameToSec(Math.max(1, secToFrame(explicitDuration)));
    let latestDur = initialDur;
    window.document.body.style.cursor = 'ew-resize';
    window.document.body.style.userSelect = 'none';
    setDraftDuration(initialDur);

    let cleanup: () => void = () => {};
    cleanup = bindDrag(
      (ev) => {
        const rawT = xToTime(ev.clientX - rectLeft);
        const st = useTimelineStore.getState();
        const stepF = st.snapEnabled && !ev.altKey && !ev.shiftKey ? st.snapFrames : 1;
        latestDur = frameToSec(snapFrame(rawT * TIMELINE_FPS, stepF, 1));
        setDraftDuration(latestDur);
      },
      (ev) => {
        if (activeDragCleanupRef.current === cleanup) activeDragCleanupRef.current = null;
        window.document.body.style.cursor = '';
        window.document.body.style.userSelect = '';
        if (isMountedRef.current) setDraftDuration(null);
        if (ev !== null && secToFrame(latestDur) !== secToFrame(initialDur)) {
          updateTimelineDoc((prev) => ({ ...prev, duration: latestDur }), true);
        }
      },
    );
    activeDragCleanupRef.current = cleanup;
  };

  const clientXToLaneTime = (clientX: number, laneEl: HTMLElement): number => {
    const rect = laneEl.getBoundingClientRect();
    const rawT = Math.max(0, xToTime(clientX - rect.left));
    return snapTime(rawT, tl.snapEnabled, tl.snapFrames, [], 0).time;
  };

  const onTrackDoubleClick = (e: React.MouseEvent<HTMLDivElement>, scope: TrackScope, trackIdx: number, track: TimelineTrackData) => {
    const t = clientXToLaneTime(e.clientX, e.currentTarget);
    addItemToTrack(scope, trackIdx, track, t, firstAnimPath, 'sequencer', { x: e.clientX, y: e.clientY });
  };

  const resolvePreview = (kind: DragItemKind, scope: TrackScope, trackIdx: number, itemIdx: number, start: number, end: number) => {
    if (dragPreview && dragPreview.kind === kind && dragPreview.scope === scope && dragPreview.trackIdx === trackIdx && dragPreview.itemIdx === itemIdx) {
      return { start: dragPreview.start, end: dragPreview.end, dragging: true };
    }
    return { start, end, dragging: false };
  };

  const resolveExpandedInlineClipInfo = (
    plan: VisibleTrackPlan,
    clipFilter: VisibleInlineClipFilter,
  ): { info: ExpandedInlineClipInfo; animTracks: Array<{ animTrack: AnimationTrackData; animTrackIdx: number }> } | null => {
    if (plan.scope === 'global' || plan.track.kind !== 'animation') return null;
    const inputIdx = plan.scope;
    const { trackIdx, track } = plan;
    const { itemIdx, animTrackIndices } = clipFilter;
    const clip = track.clips?.[itemIdx];
    if (!clip) return null;
    const clipKey = makeInlineClipKey(inputIdx, trackIdx, itemIdx);
    if (!tl.expandedInlineClips[clipKey]) return null;
    const animPath = toCanonicalAssetPath(clip.clip ?? '');
    if (!animPath) return null;
    const animKey = canonicalDocKey(animPath);
    const entry = resolveSharedAnimEntry(animPath);
    const animDoc = entry && entry.kind === 'anim' && entry.document !== null ? (entry.document as AnimationClipData) : null;
    const fallbackDur = (animDoc && animDoc.duration > 0 ? animDoc.duration : 0) || tl.animDurations[animPath] || 0.5;
    const origStartF = secToFrame(clip.start);
    const origDurF = Math.max(1, secToFrame(resolveInlineClipDuration(clip, fallbackDur)));
    const origStart = frameToSec(origStartF);
    const origEnd = frameToSec(origStartF + origDurF);
    const preview = resolvePreview('animationClip', inputIdx, trackIdx, itemIdx, origStart, origEnd);
    const activeStartF = secToFrame(preview.start);
    const activeDurF = Math.max(1, secToFrame(preview.end) - activeStartF);
    const activeStart = frameToSec(activeStartF);
    const activeDur = frameToSec(activeDurF);
    const activeEnd = frameToSec(activeStartF + activeDurF);
    const liveClip: TimelineAnimationClipData = preview.dragging
      ? { ...clip, start: activeStart, duration: clip.duration > 0 ? activeDur : clip.duration }
      : clip;
    const allAnimTracks = animDoc?.tracks ?? [];
    const animTracks = animTrackIndices === null
      ? allAnimTracks.map((animTrack, animTrackIdx) => ({ animTrack, animTrackIdx }))
      : animTrackIndices
        .filter((idx) => idx >= 0 && idx < allAnimTracks.length)
        .map((idx) => ({ animTrack: allAnimTracks[idx], animTrackIdx: idx }));

    return {
      info: {
        inputIdx,
        trackIdx,
        itemIdx,
        clipKey,
        clip: liveClip,
        animPath,
        animKey,
        entry,
        animDoc,
        isDirty: Boolean(entry?.dirty),
        loadError: entry && 'loadError' in entry ? entry.loadError : undefined,
        isShared: (animRefCounts.get(animKey) ?? 0) > 1,
        timeTransform: createInlineClipTimeTransform(liveClip),
        activeStart,
        activeDur,
        activeEnd,
        effectiveAnimDur: fallbackDur,
      },
      animTracks,
    };
  };

  const startInlineKeyDrag = (
    e: React.PointerEvent,
    info: ExpandedInlineClipInfo,
    dragRefs: KeyRef[],
    primaryRef: KeyRef,
  ) => {
    if (e.button !== 0 || Math.abs(info.timeTransform.speedScale) <= 1e-6) return;
    e.stopPropagation();
    e.preventDefault();
    activeDragCleanupRef.current?.();
    const initEditor = useEditorStore.getState();
    const lockedActivePath = initEditor.activeAssetPath;
    const lockedHistoryNonce = initEditor.historyNonce;
    const lockedOwnerTabKey = lockedActivePath ? canonicalDocKey(lockedActivePath) : undefined;
    if (!lockedOwnerTabKey) return;
    const entry = initEditor.getDocumentEntry(info.animPath);
    const baseDoc = entry?.kind === 'anim' ? (entry.document as AnimationClipData | null) : null;
    if (!baseDoc) return;
    const primaryKey = baseDoc.tracks?.[primaryRef.trackIndex]?.curve?.keys?.[primaryRef.keyIndex];
    if (!primaryKey) return;

    const startClientX = e.clientX;
    const origKeyFrame = secToFrame(primaryKey.t);
    const origDisplayFrame = info.timeTransform.animFrameToDisplayFrame
      ? info.timeTransform.animFrameToDisplayFrame(origKeyFrame)
      : info.timeTransform.toDisplayTime(frameToSec(origKeyFrame)) * EDITOR_FPS;
    let minSelFrame = Infinity;
    for (const r of dragRefs) {
      const k = baseDoc.tracks?.[r.trackIndex]?.curve?.keys?.[r.keyIndex];
      if (k) minSelFrame = Math.min(minSelFrame, secToFrame(k.t));
    }
    if (!Number.isFinite(minSelFrame)) minSelFrame = 0;
    const snapTargetFrames = [0, secToFrame(info.activeStart), secToFrame(info.activeEnd), secToFrame(explicitDuration), secToFrame(useTimelineStore.getState().currentTime)];
    let moved = false;
    let recorded = false;
    window.document.body.style.cursor = 'ew-resize';
    window.document.body.style.userSelect = 'none';
    setDraggingInlineKey(true);

    let abortDrag: () => void = () => {};
    abortDrag = bindDrag(
      (ev) => {
        const liveEditor = useEditorStore.getState();
        if (liveEditor.historyNonce !== lockedHistoryNonce || liveEditor.activeAssetPath !== lockedActivePath) {
          abortDrag();
          return;
        }
        const dx = ev.clientX - startClientX;
        if (!moved && Math.abs(dx) < 3) return;
        moved = true;
        const st = useTimelineStore.getState();
        const rawDisplayFrame = Math.max(0, origDisplayFrame + (dx / st.pxPerSec) * EDITOR_FPS);
        const useSnap = st.snapEnabled && !ev.altKey;
        const stepF = useSnap ? st.snapFrames : 1;
        let guideFrame: number | null = null;
        if (useSnap) {
          let bestDist = (8 / st.pxPerSec) * EDITOR_FPS;
          for (let i = 0; i < snapTargetFrames.length; i++) {
            const d = Math.abs(rawDisplayFrame - snapTargetFrames[i]);
            if (d <= bestDist) { bestDist = d; guideFrame = snapTargetFrames[i]; }
          }
        }
        setSnapGuide(guideFrame !== null ? frameToSec(guideFrame) : null);
        // Map directly in frame domain and snap in the owning .anim frame domain so speed != 1 stays exact.
        const rawAnimFrame = info.timeTransform.displayFrameToAnimFrame
          ? info.timeTransform.displayFrameToAnimFrame(guideFrame ?? rawDisplayFrame)
          : info.timeTransform.toAnimTime((guideFrame ?? rawDisplayFrame) / EDITOR_FPS) * EDITOR_FPS;
        const targetAnimFrame = Number.isFinite(rawAnimFrame)
          ? (guideFrame !== null ? Math.max(0, Math.round(rawAnimFrame)) : snapFrame(rawAnimFrame, stepF, 0))
          : origKeyFrame;
        const deltaFrames = Math.max(-minSelFrame, targetAnimFrame - origKeyFrame);
        const { nextClip, nextRefs } = moveKeyframesByDelta(baseDoc, dragRefs, deltaFrames);
        const ok = mutateInlineAnimDoc(info.animPath, () => nextClip, { recordUndo: !recorded, ownerTabKey: lockedOwnerTabKey });
        if (!ok) return;
        recorded = true;
        st.setSelection({
          kind: 'inlineAnimKeys',
          inputIdx: info.inputIdx,
          trackIdx: info.trackIdx,
          itemIdx: info.itemIdx,
          animPath: info.animPath,
          selectedKeys: nextRefs,
        });
      },
      () => {
        if (activeDragCleanupRef.current === abortDrag) activeDragCleanupRef.current = null;
        window.document.body.style.cursor = '';
        window.document.body.style.userSelect = '';
        if (isMountedRef.current) {
          setDraggingInlineKey(false);
          setSnapGuide(null);
        }
      },
    );
    activeDragCleanupRef.current = abortDrag;
  };

  const insertInlineKeyOnRow = (
    e: React.MouseEvent<HTMLDivElement>,
    info: ExpandedInlineClipInfo,
    animTrack: AnimationTrackData,
  ) => {
    e.stopPropagation();
    if (Math.abs(info.timeTransform.speedScale) <= 1e-6) {
      useEditorStore.getState().setStatus('当前动画片段 speed = 0（冻结），无法按时间轴位置插帧');
      return;
    }
    const rect = e.currentTarget.getBoundingClientRect();
    const rawDisplayFrame = Math.max(0, xToTime(e.clientX - rect.left) * EDITOR_FPS);
    const rawAnimFrame = info.timeTransform.displayFrameToAnimFrame
      ? info.timeTransform.displayFrameToAnimFrame(rawDisplayFrame)
      : info.timeTransform.toAnimTime(rawDisplayFrame / EDITOR_FPS) * EDITOR_FPS;
    if (!Number.isFinite(rawAnimFrame)) return;
    const stepF = tl.snapEnabled && !e.altKey ? tl.snapFrames : 1;
    const animT = frameToSec(snapFrame(rawAnimFrame, stepF, 0));
    const initVal = evaluateTrack(animTrack, animT);
    let insertedRef: KeyRef | null = null;
    mutateInlineAnimDoc(info.animPath, (prev) => {
      const res = upsertTrackKeyframe(prev, animTrack.property, animTrack.type, animT, initVal);
      insertedRef = { trackIndex: res.trackIndex, keyIndex: res.keyIndex };
      return res.nextClip;
    });
    if (insertedRef) {
      useTimelineStore.getState().setSelection({
        kind: 'inlineAnimKeys',
        inputIdx: info.inputIdx,
        trackIdx: info.trackIdx,
        itemIdx: info.itemIdx,
        animPath: info.animPath,
        selectedKeys: [insertedRef],
      });
    }
  };

  let headerTrackOrdinal = 0;
  let laneTrackOrdinal = 0;
  const inlineAddTargetEntry = inlineAddTrackTarget ? resolveSharedAnimEntry(inlineAddTrackTarget.animPath) : null;
  const inlineAddTargetDoc = inlineAddTargetEntry?.kind === 'anim' ? (inlineAddTargetEntry.document as AnimationClipData | null) : null;

  const schemaTooltip = (() => {
    if (timelineSchema.loading) return '正在刷新离线时间轴 Schema...';
    if (timelineSchema.error) return `刷新失败：${timelineSchema.error}`;
    if (!schemaSnap) return '刷新离线时间轴 Schema';
    if (schemaSnap.status === 'ready') {
      const ts = schemaSnap.generatedAtUtc ? new Date(schemaSnap.generatedAtUtc).toLocaleString() : '';
      return ts ? `刷新 Schema（就绪 · 生成于 ${ts}）` : '刷新 Schema（就绪）';
    }
    return `刷新 Schema（${schemaSnap.status}：${schemaSnap.message ?? '请先构建主 Mod'}）`;
  })();
  const showSchemaBanner = Boolean(timelineSchema.error || (schemaSnap && (schemaSnap.status === 'not_built' || schemaSnap.status === 'error')));

  const isMainReorderBlocked = tl.viewFilter !== 'all' || tl.searchQuery.trim().length > 0;
  const mainReorderBlockedTip = '切回「全部」视图且清空搜索后可拖拽排序';

  const isTrackSelected = (scope: TrackScope, trackIdx: number): boolean => {
    if ('scope' in sel && sel.scope === scope && 'trackIdx' in sel && sel.trackIdx === trackIdx) return true;
    if ('inputIdx' in sel && typeof scope === 'number' && sel.inputIdx === scope && 'trackIdx' in sel && sel.trackIdx === trackIdx) return true;
    return false;
  };

  const renderTrackHeaderPlan = (plan: VisibleTrackPlan, showOriginBadge: boolean, scopeVisibleCount = 0) => {
    const { scope, scopeKey, originLabel, originTitle, inputSchema, trackIdx, track, isPinned, visibleInlineClips } = plan;
    const meta = TRACK_META[track.kind];
    const trackHashColor = getTrackHashColor(scopeKey, track);
    const isTrSel = isTrackSelected(scope, trackIdx);
    const isAlt = headerTrackOrdinal % 2 === 1;
    headerTrackOrdinal++;
    const label = track.name || meta.label;
    const targetIssue = getTrackTargetIssue(track, scope, inputSchema, Boolean(editorSchema));
    const scopeTotalCount = scope === 'global' ? globalTracks.length : (inputs[scope]?.tracks?.length ?? 0);
    const showTrackGrip = !showOriginBadge && (isMainReorderBlocked ? scopeTotalCount > 1 : scopeVisibleCount > 1);
    const isTrackDragSource = !showOriginBadge
      && reorderDrag?.target.kind === 'track'
      && reorderDrag.target.scope === scope
      && reorderDrag.target.fromRawIdx === trackIdx;

    const trackContent = (
      <>
        <div
          className={`tl-hdr-track${showTrackGrip ? ' has-grip' : ''}${isAlt ? ' alt' : ''}${isTrSel ? ' active' : ''}${track.muted ? ' muted' : ''}${isTrackDragSource ? ' tl-reorder-source' : ''}`}
          style={makeTrackColorVars(trackHashColor, rowH)}
          onClick={() => tl.setSelection({ kind: 'track', scope, trackIdx })}
          title={`${meta.label}: ${label}${scope !== 'global' ? ` [target=${track.target ?? '<空>'}]` : ' [Global]'}`}
        >
          {showTrackGrip && (
            <span
              className={`tl-drag-handle${isMainReorderBlocked ? ' disabled' : ''}${isTrackDragSource ? ' dragging' : ''}`}
              title={isMainReorderBlocked ? mainReorderBlockedTip : '上下拖拽调整同组轨道顺序'}
              onClick={(e) => e.stopPropagation()}
              onDoubleClick={(e) => e.stopPropagation()}
              onPointerDown={(e) => {
                e.stopPropagation();
                if (!isMainReorderBlocked) startReorderDrag(e, { kind: 'track', scope, fromRawIdx: trackIdx });
              }}
            >
              <GripVertical size={11} />
            </span>
          )}
          <span className="tl-badge">
            {meta.badge}
          </span>
          {showOriginBadge && (
            <Tooltip label={originTitle}>
              <span className="tl-pin-origin-pill">{originLabel}</span>
            </Tooltip>
          )}
          {scope !== 'global' && (
            <Tooltip label={targetIssue ?? `目标成员：${track.target}`} disabled={!track.target && !targetIssue}>
              <span className={`tl-target-pill${targetIssue ? ' invalid' : ''}`}>
                {track.target?.trim() || '?'}
              </span>
            </Tooltip>
          )}
          {renamingTrack?.scope === scope && renamingTrack.trackIdx === trackIdx ? (
            <input
              type="text"
              autoFocus
              value={renamingTrack.value}
              placeholder={meta.label}
              style={{
                flex: 1, minWidth: 0, height: Math.min(22, rowH - 6), padding: '0 5px', fontSize: 11.5,
                border: '1px solid var(--accent)', borderRadius: 3, background: '#FFFFFF',
                color: 'var(--text)', fontFamily: 'inherit', outline: 'none',
              }}
              onFocus={(e) => e.currentTarget.select()}
              onClick={(e) => e.stopPropagation()}
              onDoubleClick={(e) => e.stopPropagation()}
              onChange={(e) => setRenamingTrack({ scope, trackIdx, value: e.currentTarget.value })}
              onBlur={commitRenameTrack}
              onKeyDown={(e) => {
                e.stopPropagation();
                if (e.nativeEvent.isComposing || e.keyCode === 229) return;
                if (e.key === 'Enter') {
                  e.preventDefault();
                  commitRenameTrack();
                } else if (e.key === 'Escape') {
                  e.preventDefault();
                  cancelRenameTrack();
                }
              }}
            />
          ) : (
            <span
              className="tree-label"
              title={`${meta.label}: ${label}（双击重命名）`}
              onDoubleClick={(e) => {
                e.stopPropagation();
                startRenameTrack(scope, trackIdx, track.name ?? '');
              }}
            >
              {label}
            </span>
          )}
          {targetIssue && (
            <Tooltip label={targetIssue} multiline maw={260}>
              <span style={{ display: 'inline-flex', alignItems: 'center', color: '#E6A100', flexShrink: 0 }}>
                <AlertTriangle size={11} />
              </span>
            </Tooltip>
          )}
          <Group gap={1} wrap="nowrap" style={{ flexShrink: 0 }} onClick={(e) => e.stopPropagation()}>
            <Tooltip label={isPinned ? '取消置顶轨道' : '置顶到顶部联合区'}>
              <ActionIcon
                variant={isPinned ? 'light' : 'subtle'}
                color={isPinned ? 'indigo' : 'gray'}
                w={20}
                h={20}
                className={`tl-pin-btn${isPinned ? ' pinned' : ''}`}
                onClick={() => tl.togglePinTrack(scope, trackIdx)}
                aria-label={isPinned ? '取消置顶轨道' : '置顶轨道'}
              >
                <Pin size={11} />
              </ActionIcon>
            </Tooltip>
            <Tooltip label={track.muted ? '启用轨道' : '禁用轨道'}>
              <ActionIcon
                variant={track.muted ? 'light' : 'subtle'}
                color={track.muted ? 'red' : 'gray'}
                w={20}
                h={20}
                onClick={() => mutateTrack(scope, trackIdx, (tr) => ({ ...tr, muted: !tr.muted }))}
                aria-label={track.muted ? '启用轨道' : '禁用轨道'}
              >
                {track.muted ? <EyeOff size={11} /> : <Eye size={11} />}
              </ActionIcon>
            </Tooltip>
            <Tooltip label="删除轨道">
              <ActionIcon
                variant="subtle"
                color="red"
                w={20}
                h={20}
                className="tl-row-hover-btn"
                onClick={() => handleDeleteTrack(scope, trackIdx)}
                aria-label="删除轨道"
              >
                <Trash2 size={11} />
              </ActionIcon>
            </Tooltip>
          </Group>
        </div>

        {visibleInlineClips.map((clipFilter) => {
          const resolved = resolveExpandedInlineClipInfo(plan, clipFilter);
          if (!resolved) return null;
          const { info, animTracks } = resolved;
          const clipSelectedKeys = sel.kind === 'inlineAnimKeys'
            && sel.inputIdx === info.inputIdx
            && sel.trackIdx === info.trackIdx
            && sel.itemIdx === info.itemIdx
            ? sel.selectedKeys
            : [];

          return (
            <Fragment key={`inline-hdr-${info.clipKey}`}>
              <div
                className="tl-hdr-inline-head"
                style={{ height: inlineHeaderH }}
                onClick={() => tl.setSelection({ kind: 'animationClip', inputIdx: info.inputIdx, trackIdx: info.trackIdx, itemIdx: info.itemIdx })}
              >
                <span
                  className="tree-label input-mono"
                  style={{ fontSize: 10.5, fontWeight: 600 }}
                  title={info.animPath}
                >
                  {basenameOf(info.animPath)}
                </span>
                {info.isDirty && (
                  <Tooltip label="有未保存更改">
                    <span className="tl-inline-dirty-dot" />
                  </Tooltip>
                )}
                {info.isShared && (
                  <Tooltip label="共享资产 · 当前时间轴多处引用此 .anim，修改将同步生效">
                    <Badge size="xs" variant="light" color="orange" px={4} style={{ flexShrink: 0, height: 15, fontSize: 9 }}>
                      共享
                    </Badge>
                  </Tooltip>
                )}
                <Group gap={1} wrap="nowrap" style={{ flexShrink: 0 }} onClick={(e) => e.stopPropagation()}>
                  <Tooltip label={isPinned ? '取消置顶所属动画轨' : '置顶所属动画轨到顶部联合区'}>
                    <ActionIcon
                      variant={isPinned ? 'light' : 'subtle'}
                      color={isPinned ? 'indigo' : 'gray'}
                      w={18}
                      h={18}
                      className={`tl-pin-btn${isPinned ? ' pinned' : ''}`}
                      onClick={() => tl.togglePinTrack(info.inputIdx, info.trackIdx)}
                      aria-label={isPinned ? '取消置顶所属动画轨' : '置顶所属动画轨'}
                    >
                      <Pin size={10.5} />
                    </ActionIcon>
                  </Tooltip>
                  <Tooltip label="添加动画属性轨道">
                    <ActionIcon
                      variant="subtle"
                      color="teal"
                      w={18}
                      h={18}
                      disabled={!info.animDoc}
                      onClick={() => setInlineAddTrackTarget({
                        inputIdx: info.inputIdx, trackIdx: info.trackIdx, itemIdx: info.itemIdx, animPath: info.animPath,
                      })}
                      aria-label="添加动画属性轨道"
                    >
                      <Plus size={11} />
                    </ActionIcon>
                  </Tooltip>
                  <Tooltip label={info.isDirty ? `保存 ${basenameOf(info.animPath)}` : '无未保存更改'}>
                    <ActionIcon
                      variant={info.isDirty ? 'filled' : 'subtle'}
                      color={info.isDirty ? 'indigo' : 'gray'}
                      w={18}
                      h={18}
                      disabled={!info.isDirty}
                      onClick={() => void useEditorStore.getState().saveDocumentByPath(info.animPath)}
                      aria-label="保存关联动画"
                    >
                      <Save size={10.5} />
                    </ActionIcon>
                  </Tooltip>
                  <Tooltip label="在独立标签页打开">
                    <ActionIcon
                      variant="subtle"
                      color="gray"
                      w={18}
                      h={18}
                      onClick={() => void useEditorStore.getState().openAsset(info.animPath)}
                      aria-label="在独立标签页打开"
                    >
                      <ExternalLink size={10.5} />
                    </ActionIcon>
                  </Tooltip>
                  <Tooltip label="收起内联轨道">
                    <ActionIcon
                      variant="subtle"
                      color="gray"
                      w={18}
                      h={18}
                      onClick={() => tl.collapseInlineClip(info.clipKey)}
                      aria-label="收起内联轨道"
                    >
                      <ChevronUp size={11} />
                    </ActionIcon>
                  </Tooltip>
                </Group>
              </div>

              {animTracks.map(({ animTrack, animTrackIdx }) => {
                const curveKey = makeInlineCurveKey(info.clipKey, animTrack.property);
                const curveExpanded = Boolean(tl.expandedInlineCurves[curveKey]);
                const isInlineTrackSel = (
                  sel.kind === 'inlineAnimTrack'
                  && sel.inputIdx === info.inputIdx
                  && sel.trackIdx === info.trackIdx
                  && sel.itemIdx === info.itemIdx
                  && sel.animTrackIdx === animTrackIdx
                ) || clipSelectedKeys.some((r) => r.trackIndex === animTrackIdx);
                const activeCh = Number(tl.inlineActiveChannels[curveKey] ?? '0') || 0;
                const inPinnedSection = showOriginBadge;
                const totalAnimCount = info.animDoc?.tracks?.length ?? 0;
                const hasHiddenAnimTracks = clipFilter.animTrackIndices !== null || animTracks.length !== totalAnimCount;
                const isInlineReorderBlocked = inPinnedSection || hasHiddenAnimTracks;
                const showInlineGrip = !inPinnedSection && (hasHiddenAnimTracks ? totalAnimCount > 1 : animTracks.length > 1);
                const isInlineDragSource = !inPinnedSection
                  && reorderDrag?.target.kind === 'inlineAnimTrack'
                  && reorderDrag.target.clipKey === info.clipKey
                  && reorderDrag.target.fromAnimIdx === animTrackIdx;

                return (
                  <div
                    key={`inline-tr-hdr-${info.clipKey}-${animTrack.property}-${animTrackIdx}`}
                    data-reorder-inline-clip={inPinnedSection ? undefined : info.clipKey}
                    data-reorder-anim-idx={inPinnedSection ? undefined : animTrackIdx}
                  >
                    <div
                      className={`tl-hdr-inline-track${showInlineGrip ? ' has-grip' : ''}${isInlineTrackSel ? ' active' : ''}${track.muted ? ' muted' : ''}${isInlineDragSource ? ' tl-reorder-source' : ''}`}
                      style={{ height: inlineRowH }}
                      onClick={(e) => {
                        blurActiveEditable(e.target);
                        tl.setSelection({
                          kind: 'inlineAnimTrack',
                          inputIdx: info.inputIdx,
                          trackIdx: info.trackIdx,
                          itemIdx: info.itemIdx,
                          animPath: info.animPath,
                          animTrackIdx,
                        });
                      }}
                      onDoubleClick={() => tl.toggleInlineCurveExpanded(curveKey)}
                      title={`${animTrack.property} (${animTrack.type}) · ${animTrack.curve?.keys?.length ?? 0} 帧 · 双击展开曲线`}
                    >
                      {showInlineGrip && (
                        <span
                          className={`tl-drag-handle${isInlineReorderBlocked ? ' disabled' : ''}${isInlineDragSource ? ' dragging' : ''}`}
                          title={isInlineReorderBlocked ? '清空搜索过滤后可拖拽排序' : '上下拖拽调整属性轨顺序'}
                          onClick={(e) => e.stopPropagation()}
                          onDoubleClick={(e) => e.stopPropagation()}
                          onPointerDown={(e) => {
                            e.stopPropagation();
                            if (!isInlineReorderBlocked) {
                              startReorderDrag(e, {
                                kind: 'inlineAnimTrack',
                                inputIdx: info.inputIdx,
                                trackIdx: info.trackIdx,
                                itemIdx: info.itemIdx,
                                clipKey: info.clipKey,
                                animPath: info.animPath,
                                fromAnimIdx: animTrackIdx,
                              });
                            }
                          }}
                        >
                          <GripVertical size={10.5} />
                        </span>
                      )}
                      <ActionIcon
                        variant="subtle"
                        color={curveExpanded ? 'indigo' : 'gray'}
                        w={16}
                        h={16}
                        style={{ flexShrink: 0 }}
                        onClick={(e) => {
                          e.stopPropagation();
                          tl.toggleInlineCurveExpanded(curveKey);
                        }}
                        onDoubleClick={(e) => e.stopPropagation()}
                        aria-label={curveExpanded ? '收起曲线' : '展开曲线'}
                      >
                        {curveExpanded ? <ChevronDown size={10.5} /> : <ChevronRight size={10.5} />}
                      </ActionIcon>
                      <span style={{ width: 6, height: 6, borderRadius: '50%', background: trackColor(animTrack.type), flexShrink: 0 }} />
                      <span className="tree-label input-mono" style={{ fontSize: 10.5 }}>
                        {animTrack.property}
                      </span>
                      <Tooltip label="删除动画子轨">
                        <ActionIcon
                          variant="subtle"
                          color="red"
                          w={17}
                          h={17}
                          className="tl-row-hover-btn"
                          style={{ flexShrink: 0 }}
                          onClick={(e) => {
                            e.stopPropagation();
                            deleteInlineAnimTrack(info.animPath, animTrackIdx);
                          }}
                          onDoubleClick={(e) => e.stopPropagation()}
                          aria-label="删除动画子轨"
                        >
                          <Trash2 size={10.5} />
                        </ActionIcon>
                      </Tooltip>
                    </div>

                    {curveExpanded && info.animDoc && (
                      <InlineCurveHeader
                        clipKey={info.clipKey}
                        track={animTrack}
                        trackIndex={animTrackIdx}
                        currentTime={tl.currentTime}
                        activeChannel={activeCh}
                        selectedKeys={clipSelectedKeys}
                        dimmed={Boolean(track.muted)}
                        defaultHeight={INLINE_DRAWER_H}
                        timeTransform={info.timeTransform}
                        onMutateDoc={(updater, opts) => mutateInlineAnimDoc(info.animPath, updater, opts)}
                        onSelectChannel={(ch) => {
                          tl.setInlineActiveChannel(curveKey, String(ch));
                          tl.setInlineCustomYRange(curveKey, null);
                        }}
                        onFitY={() => tl.setInlineCustomYRange(curveKey, null)}
                      />
                    )}
                  </div>
                );
              })}
            </Fragment>
          );
        })}
      </>
    );

    if (showOriginBadge) {
      return <Fragment key={`pin-${scope}-${track.kind}-${trackIdx}`}>{trackContent}</Fragment>;
    }
    return (
      <div
        key={`main-${scope}-${track.kind}-${trackIdx}`}
        data-reorder-track-scope={String(scope)}
        data-reorder-track-raw={trackIdx}
      >
        {trackContent}
      </div>
    );
  };

  const renderTrackLanePlan = (plan: VisibleTrackPlan, showOriginPrefix: boolean) => {
    const { scope, scopeKey, trackIdx, track, visibleInlineClips } = plan;
    const trackHashColor = getTrackHashColor(scopeKey, track);
    const isTrSel = isTrackSelected(scope, trackIdx);
    const isAlt = laneTrackOrdinal % 2 === 1;
    laneTrackOrdinal++;
    const isTrackLaneDragSource = !showOriginPrefix
      && reorderDrag?.target.kind === 'track'
      && reorderDrag.target.scope === scope
      && reorderDrag.target.fromRawIdx === trackIdx;

    return (
      <Fragment key={`${showOriginPrefix ? 'pin' : 'main'}-${scope}-${track.kind}-${trackIdx}`}>
        <div
          className={`tl-lane-track${isAlt ? ' alt' : ''}${isTrSel ? ' active' : ''}${track.muted ? ' muted' : ''}${isTrackLaneDragSource ? ' tl-reorder-source' : ''}`}
          style={makeTrackColorVars(trackHashColor, rowH)}
          onClick={() => tl.setSelection({ kind: 'track', scope, trackIdx })}
          onDoubleClick={(e) => onTrackDoubleClick(e, scope, trackIdx, track)}
          onPointerDown={(e) => {
            if (e.button !== 2) return;
            const clickTime = clientXToLaneTime(e.clientX, e.currentTarget);
            startRightPanOrContextMenu(e, { kind: 'track', scope, trackIdx, clickTime });
          }}
        >
          {scope !== 'global' && track.kind === 'animation' && (track.clips ?? []).map((clip: TimelineAnimationClipData, itemIdx) => {
            const canonicalClip = toCanonicalAssetPath(clip.clip);
            const clipKey = makeInlineClipKey(scope, trackIdx, itemIdx);
            const isClipExpanded = Boolean(tl.expandedInlineClips[clipKey]);
            const origStartF = secToFrame(clip.start);
            const visualDurF = Math.max(1, secToFrame(clip.duration > 0 ? clip.duration : (tl.animDurations[canonicalClip] ?? 0.5)));
            const origStart = frameToSec(origStartF);
            const origEnd = frameToSec(origStartF + visualDurF);
            const { start, end, dragging } = resolvePreview('animationClip', scope, trackIdx, itemIdx, origStart, origEnd);
            const dur = Math.max(frameToSec(1), end - start);
            const selected = sel.kind === 'animationClip' && sel.inputIdx === scope && sel.trackIdx === trackIdx && sel.itemIdx === itemIdx;
            const rawEnv = ensureEnvelope(clip.envelope);
            const env: BlendEnvelopeData = (rawEnv.easeIn > 0 || rawEnv.easeOut > 0)
              ? rawEnv
              : { ...rawEnv, easeIn: track.fadeIn || 0, easeOut: track.fadeOut || 0 };
            const label = canonicalClip ? basenameOf(canonicalClip) : '未选择 .anim';
            const itemRef = { kind: 'animationClip' as const, scope, trackIdx, itemIdx, start: origStart, end: origEnd };

            return (
              <div
                key={itemIdx}
                className={`tl-clip-wrap${selected ? ' selected' : ''}${dragging ? ' dragging' : ''}`}
                style={{ left: timeToX(start), width: Math.max(8, dur * tl.pxPerSec) }}
                onClick={(e) => e.stopPropagation()}
                onDoubleClick={(e) => e.stopPropagation()}
                onPointerDown={(e) => {
                  if (e.button === 2) {
                    startRightPanOrContextMenu(e, { kind: 'item', itemKind: 'animationClip', scope, trackIdx, itemIdx, itemRef: clip });
                    return;
                  }
                  startItemDrag(e, itemRef, 'move');
                }}
              >
                <div
                  className={`tl-action-card tl-action-anim${selected ? ' selected' : ''}`}
                  title={`${canonicalClip || '(空)'} | Layer ${track.layer} | w=${clip.weight}`}
                >
                  <EnvelopeOverlay env={env} duration={dur} />
                  {canonicalClip && (
                    <button
                      type="button"
                      className={`tl-anim-expand-btn${isClipExpanded ? ' expanded' : ''}`}
                      title={isClipExpanded ? '收起内联 .anim 轨道' : '展开内联编辑 .anim 轨道与曲线'}
                      onPointerDown={(e) => e.stopPropagation()}
                      onClick={(e) => {
                        e.stopPropagation();
                        handleToggleInlineClip(scope, trackIdx, itemIdx, canonicalClip);
                      }}
                      onDoubleClick={(e) => e.stopPropagation()}
                    >
                      {isClipExpanded ? <ChevronDown size={11} /> : <ChevronRight size={11} />}
                    </button>
                  )}
                  <span className="tl-action-title">{label}</span>
                  <span className="tl-action-meta">
                    L{track.layer}·w{clip.weight}{clip.duration === 0 ? '·auto' : ''}
                  </span>
                </div>
                <div className="tl-clip-handle left" onPointerDown={(e) => startItemDrag(e, itemRef, 'resize-left')} />
                <div className="tl-clip-handle right" onPointerDown={(e) => startItemDrag(e, itemRef, 'resize-right')} />
              </div>
            );
          })}

          {track.kind === 'window' && (track.windows ?? []).map((win: TimelineWindowNodeData, itemIdx) => {
            const origStartF = secToFrame(win.start);
            const origEndF = Math.max(origStartF, secToFrame(win.end));
            const origStart = frameToSec(origStartF);
            const origEnd = frameToSec(origEndF);
            const { start, end, dragging } = resolvePreview('window', scope, trackIdx, itemIdx, origStart, origEnd);
            const dur = Math.max(0, end - start);
            const selected = sel.kind === 'window' && sel.scope === scope && sel.trackIdx === trackIdx && sel.itemIdx === itemIdx;
            const winType = getNodeTypeId(win) || 'Window';
            const winColor = getWindowHashColor(winType);
            const label = winType;
            const itemRef = { kind: 'window' as const, scope, trackIdx, itemIdx, start: origStart, end: origEnd };

            return (
              <div
                key={itemIdx}
                className={`tl-clip-wrap${selected ? ' selected' : ''}${dragging ? ' dragging' : ''}`}
                style={{ left: timeToX(start), width: Math.max(8, dur * tl.pxPerSec) }}
                onClick={(e) => e.stopPropagation()}
                onDoubleClick={(e) => e.stopPropagation()}
                onPointerDown={(e) => {
                  if (e.button === 2) {
                    startRightPanOrContextMenu(e, { kind: 'item', itemKind: 'window', scope, trackIdx, itemIdx, itemRef: win });
                    return;
                  }
                  startItemDrag(e, itemRef, 'move');
                }}
              >
                <div
                  className={`tl-action-win${selected ? ' selected' : ''}`}
                  style={makeWindowColorVars(winColor)}
                  title={`${label} [${formatFrameWithSec(secToFrame(start))} - ${formatFrameWithSec(secToFrame(end))}]`}
                >
                  <span className="tl-action-title">{label}</span>
                </div>
                <div className="tl-clip-handle left" onPointerDown={(e) => startItemDrag(e, itemRef, 'resize-left')} />
                <div className="tl-clip-handle right" onPointerDown={(e) => startItemDrag(e, itemRef, 'resize-right')} />
              </div>
            );
          })}

          {track.kind === 'event' && (track.events ?? []).map((ev: TimelineEventNodeData, itemIdx) => {
            const origT = frameToSec(secToFrame(ev.t));
            const { start: t, dragging } = resolvePreview('event', scope, trackIdx, itemIdx, origT, origT);
            const selected = sel.kind === 'event' && sel.scope === scope && sel.trackIdx === trackIdx && sel.itemIdx === itemIdx;
            const label = String(ev.$type ?? ev.type ?? 'Event');
            const itemRef = { kind: 'event' as const, scope, trackIdx, itemIdx, start: origT, end: origT };

            return (
              <div
                key={itemIdx}
                className={`tl-event-wrap${selected ? ' selected' : ''}${dragging ? ' dragging' : ''}`}
                style={{ left: timeToX(t) }}
                title={`${label} @ ${formatFrameWithSec(secToFrame(t))}`}
                onClick={(e) => e.stopPropagation()}
                onDoubleClick={(e) => e.stopPropagation()}
                onPointerDown={(e) => {
                  if (e.button === 2) {
                    startRightPanOrContextMenu(e, { kind: 'item', itemKind: 'event', scope, trackIdx, itemIdx, itemRef: ev });
                    return;
                  }
                  startItemDrag(e, itemRef, 'move');
                }}
              >
                <span className="tl-event-diamond" />
                <span className="tl-event-pill">{label}</span>
              </div>
            );
          })}
        </div>

        {visibleInlineClips.map((clipFilter) => {
          const resolved = resolveExpandedInlineClipInfo(plan, clipFilter);
          if (!resolved) return null;
          const { info, animTracks } = resolved;
          const clipSelectedKeys = sel.kind === 'inlineAnimKeys'
            && sel.inputIdx === info.inputIdx
            && sel.trackIdx === info.trackIdx
            && sel.itemIdx === info.itemIdx
            ? sel.selectedKeys
            : [];
          const windowLeft = timeToX(info.activeStart);
          const windowWidth = Math.max(4, info.activeDur * tl.pxPerSec);
          const isZeroSpeed = Math.abs(info.timeTransform.speedScale) <= 1e-6;
          const hasNonDefaultTiming = Math.abs(info.timeTransform.speedScale - 1) > 1e-4 || Math.abs(info.clip.clipIn || 0) > 1e-4;

          return (
            <Fragment key={`inline-lane-${info.clipKey}`}>
              <div
                className="tl-lane-inline-head"
                style={{ height: inlineHeaderH }}
                onClick={() => tl.setSelection({ kind: 'animationClip', inputIdx: info.inputIdx, trackIdx: info.trackIdx, itemIdx: info.itemIdx })}
              >
                <div className="tl-inline-window-band" style={{ left: windowLeft, width: windowWidth }} />
                <Group gap={6} wrap="nowrap" style={{ position: 'relative', zIndex: 2, minWidth: 0 }}>
                  {info.isShared && (
                    <Badge size="xs" variant="light" color="orange" style={{ flexShrink: 0 }}>
                      共享资产 · 修改同步生效
                    </Badge>
                  )}
                  {hasNonDefaultTiming && (
                    <Badge size="xs" variant="light" color={isZeroSpeed ? 'yellow' : 'teal'} ff="monospace" style={{ flexShrink: 0 }}>
                      {isZeroSpeed
                        ? 'speed=0 · 冻结'
                        : `speed=${info.timeTransform.speedScale}x${info.clip.clipIn ? ` · in=${formatFrame(secToSignedFrame(info.clip.clipIn))}` : ''}`}
                    </Badge>
                  )}
                  {!info.entry && (
                    <Text size="xs" c="dimmed" truncate>正在加载 {basenameOf(info.animPath)}...</Text>
                  )}
                  {info.loadError && (
                    <Text size="xs" c="red.7" truncate>加载失败：{info.loadError}</Text>
                  )}
                  {info.animDoc && (info.animDoc.tracks?.length ?? 0) === 0 && (
                    <Text size="xs" c="dimmed" truncate>暂无属性轨道，点击左侧 + 添加轨道</Text>
                  )}
                </Group>
              </div>

              {animTracks.map(({ animTrack, animTrackIdx }) => {
                const curveKey = makeInlineCurveKey(info.clipKey, animTrack.property);
                const curveExpanded = Boolean(tl.expandedInlineCurves[curveKey]);
                const isInlineTrackSel = (
                  sel.kind === 'inlineAnimTrack'
                  && sel.inputIdx === info.inputIdx
                  && sel.trackIdx === info.trackIdx
                  && sel.itemIdx === info.itemIdx
                  && sel.animTrackIdx === animTrackIdx
                ) || clipSelectedKeys.some((r) => r.trackIndex === animTrackIdx);
                const activeCh = Number(tl.inlineActiveChannels[curveKey] ?? '0') || 0;
                const isInlineLaneDragSource = !showOriginPrefix
                  && reorderDrag?.target.kind === 'inlineAnimTrack'
                  && reorderDrag.target.clipKey === info.clipKey
                  && reorderDrag.target.fromAnimIdx === animTrackIdx;

                return (
                  <Fragment key={`inline-tr-lane-${info.clipKey}-${animTrack.property}-${animTrackIdx}`}>
                    <div
                      className={`tl-lane-inline-track${isInlineTrackSel ? ' active' : ''}${track.muted ? ' muted' : ''}${isInlineLaneDragSource ? ' tl-reorder-source' : ''}`}
                      style={{ height: inlineRowH }}
                      onClick={(e) => {
                        blurActiveEditable(e.target);
                        tl.setSelection({
                          kind: 'inlineAnimTrack',
                          inputIdx: info.inputIdx,
                          trackIdx: info.trackIdx,
                          itemIdx: info.itemIdx,
                          animPath: info.animPath,
                          animTrackIdx,
                        });
                      }}
                      onDoubleClick={(e) => insertInlineKeyOnRow(e, info, animTrack)}
                    >
                      <div className="tl-inline-window-band" style={{ left: windowLeft, width: windowWidth }} />
                      {(animTrack.curve?.keys ?? []).map((k, ki) => {
                        const keyFrame = secToFrame(k.t);
                        const displayT = info.timeTransform.toDisplayTime(frameToSec(keyFrame));
                        if (!Number.isFinite(displayT)) return null;
                        const inside = isDisplayTimeInsideClip(displayT, info.clip, info.effectiveAnimDur);
                        const ref: KeyRef = { trackIndex: animTrackIdx, keyIndex: ki };
                        const isKeySel = clipSelectedKeys.some((r) => r.trackIndex === animTrackIdx && r.keyIndex === ki);
                        return (
                          <div
                            key={ki}
                            className={`anim-key-diamond${inside ? '' : ' tl-inline-key-outside'}`}
                            data-dragging={isKeySel && draggingInlineKey ? 'true' : undefined}
                            title={`${animTrack.property} @ ${formatFrameWithSec(keyFrame)} (时间轴 ${formatFrameWithSec(secToFrame(displayT))} · ${toUiInterpMode(k)})${inside ? '' : ' · 有效播放区间外'}`}
                            onClick={isZeroSpeed ? undefined : (e) => e.stopPropagation()}
                            onDoubleClick={isZeroSpeed ? undefined : (e) => e.stopPropagation()}
                            onPointerDown={isZeroSpeed ? undefined : (e) => {
                              if (e.button !== 0) return;
                              e.stopPropagation();
                              blurActiveEditable(e.target);
                              const toggleMulti = e.ctrlKey || e.metaKey || e.shiftKey;
                              const nextKeys = toggleMulti
                                ? (isKeySel
                                  ? clipSelectedKeys.filter((r) => !(r.trackIndex === animTrackIdx && r.keyIndex === ki))
                                  : [...clipSelectedKeys, ref])
                                : (isKeySel ? clipSelectedKeys : [ref]);
                              if (nextKeys.length > 0) {
                                tl.setSelection({
                                  kind: 'inlineAnimKeys',
                                  inputIdx: info.inputIdx,
                                  trackIdx: info.trackIdx,
                                  itemIdx: info.itemIdx,
                                  animPath: info.animPath,
                                  selectedKeys: nextKeys,
                                });
                                startInlineKeyDrag(e, info, nextKeys, ref);
                              } else {
                                tl.setSelection({
                                  kind: 'inlineAnimTrack',
                                  inputIdx: info.inputIdx,
                                  trackIdx: info.trackIdx,
                                  itemIdx: info.itemIdx,
                                  animPath: info.animPath,
                                  animTrackIdx,
                                });
                              }
                            }}
                            style={{
                              left: timeToX(displayT) - 4.5,
                              top: inlineRowH / 2 - 4.5,
                              pointerEvents: isZeroSpeed ? 'none' : undefined,
                              opacity: isZeroSpeed ? 0.45 : undefined,
                              cursor: isZeroSpeed ? 'default' : 'ew-resize',
                              background: isKeySel ? '#3F51B5' : trackColor(animTrack.type),
                              border: isKeySel ? '1.5px solid #1A237E' : '1px solid rgba(255, 255, 255, 0.92)',
                              boxShadow: isKeySel ? '0 0 6px rgba(63, 81, 181, 0.55)' : '0 1px 2px rgba(0, 0, 0, 0.22)',
                            }}
                          />
                        );
                      })}
                    </div>

                    {curveExpanded && info.animDoc && (
                      <InlineCurveCanvas
                        clipKey={info.clipKey}
                        doc={info.animDoc}
                        track={animTrack}
                        trackIndex={animTrackIdx}
                        duration={info.effectiveAnimDur}
                        currentTime={tl.currentTime}
                        zoomPxPerSec={tl.pxPerSec}
                        scrollX={tl.scrollX}
                        width={lanesWidth}
                        activeChannel={activeCh}
                        customYRange={tl.inlineCustomYRanges[curveKey] ?? null}
                        selectedKeys={clipSelectedKeys}
                        dimmed={Boolean(track.muted)}
                        defaultHeight={INLINE_DRAWER_H}
                        snapFrames={tl.snapEnabled ? tl.snapFrames : 1}
                        ownerTabKey={activeAssetPath ? canonicalDocKey(activeAssetPath) : undefined}
                        timeTransform={info.timeTransform}
                        onMutateDoc={(updater, opts) => mutateInlineAnimDoc(info.animPath, updater, opts)}
                        onChangeCustomYRange={(range) => tl.setInlineCustomYRange(curveKey, range)}
                        onSelectTrack={(ti) => tl.setSelection({
                          kind: 'inlineAnimTrack',
                          inputIdx: info.inputIdx,
                          trackIdx: info.trackIdx,
                          itemIdx: info.itemIdx,
                          animPath: info.animPath,
                          animTrackIdx: ti,
                        })}
                        onSelectKeys={(keys) => {
                          if (keys.length > 0) {
                            tl.setSelection({
                              kind: 'inlineAnimKeys',
                              inputIdx: info.inputIdx,
                              trackIdx: info.trackIdx,
                              itemIdx: info.itemIdx,
                              animPath: info.animPath,
                              selectedKeys: keys,
                            });
                          } else {
                            tl.setSelection({
                              kind: 'inlineAnimTrack',
                              inputIdx: info.inputIdx,
                              trackIdx: info.trackIdx,
                              itemIdx: info.itemIdx,
                              animPath: info.animPath,
                              animTrackIdx,
                            });
                          }
                        }}
                      />
                    )}
                  </Fragment>
                );
              })}
            </Fragment>
          );
        })}
      </Fragment>
    );
  };

  const viewFilterOptions: ReadonlyArray<{ value: TimelineViewFilter; label: string; title: string }> = [
    { value: 'all', label: '全部', title: '显示全部轨道（已置顶轨道集中显示在顶部联合区）' },
    { value: 'expandedInline', label: `已展开(${viewPlan.expandedInlineTrackCount})`, title: '仅显示已展开内联动画的轨道及已置顶的参照轨道' },
    { value: 'pinned', label: `置顶(${viewPlan.pinnedCount})`, title: '仅显示已置顶的轨道集合' },
  ];

  return (
    <div ref={seqHostRef} className={`tl-seq${tl.compactMode ? ' compact' : ''}`}>
      {/* Single-line Transport & View Toolbar (aligned with AnimationTimelinePanel) */}
      <div className="tl-transport">
        <Group gap={2} wrap="nowrap" style={{ flexShrink: 0 }}>
          <Tooltip label="回到起点 (Home)">
            <ActionIcon variant="default" onClick={() => tl.resetToStart()} aria-label="回到起点">
              <SkipBack size={13} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label="上一帧 (, / ←) · -1/60s">
            <ActionIcon variant="default" onClick={() => tl.stepFrame(-1)} aria-label="上一帧">
              <StepBack size={13} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label={tl.playing ? '暂停 (Space)' : '播放 (Space)'}>
            <ActionIcon
              variant={tl.playing ? 'filled' : 'default'}
              color={tl.playing ? 'indigo' : undefined}
              onClick={tl.togglePlaying}
              aria-label="播放 / 暂停"
            >
              {tl.playing ? <Pause size={13} /> : <Play size={13} />}
            </ActionIcon>
          </Tooltip>
          <Tooltip label="下一帧 (. / →) · +1/60s">
            <ActionIcon variant="default" onClick={() => tl.stepFrame(1)} aria-label="下一帧">
              <StepForward size={13} />
            </ActionIcon>
          </Tooltip>
        </Group>

        <Group gap={4} wrap="nowrap" style={{ flexShrink: 0 }}>
          <FrameNumberInput
            w={56}
            hideControls
            showSecHint={false}
            valueSec={tl.currentTime}
            onChangeSec={(sec) => {
              tl.setPlaying(false);
              tl.setCurrentTime(sec);
            }}
            ariaLabel="当前时间帧"
          />
          <Text size="xs" ff="monospace" c="dimmed" style={{ whiteSpace: 'nowrap', fontSize: 11 }}>
            /{formatFrame(secToFrame(effectiveDuration))} ({formatSecShort(tl.currentTime)}/{formatSecShort(effectiveDuration)})
          </Text>
        </Group>

        <Tooltip label="切换循环模式 (Clamp / Loop)">
          <Button
            variant={wrapMode === 'Loop' ? 'light' : 'default'}
            color={wrapMode === 'Loop' ? 'indigo' : undefined}
            px={6}
            style={{ flexShrink: 0 }}
            leftSection={<Repeat size={11} />}
            onClick={toggleWrap}
          >
            {wrapMode}
          </Button>
        </Tooltip>

        <Select
          w={62}
          allowDeselect={false}
          withCheckIcon={false}
          rightSectionWidth={18}
          data={SPEED_OPTIONS}
          value={String(tl.speed)}
          style={{ flexShrink: 0 }}
          styles={{ input: { fontFamily: 'var(--font-mono)', paddingLeft: 6, paddingRight: 18 } }}
          comboboxProps={{ width: 76, zIndex: 1350, shadow: 'sm' }}
          onChange={(val) => { if (val) tl.setSpeed(Number(val)); }}
          aria-label="播放倍速"
        />

        <Divider orientation="vertical" h={14} style={{ flexShrink: 0 }} />

        <Group gap={3} wrap="nowrap" style={{ flexShrink: 0 }}>
          <Tooltip label="磁吸对齐（网格 + 边缘吸附，拖动时按住 Alt 临时切回 1f）">
            <Button
              variant={tl.snapEnabled ? 'light' : 'default'}
              color={tl.snapEnabled ? 'indigo' : undefined}
              px={6}
              leftSection={<Magnet size={11} />}
              onClick={() => tl.setSnapEnabled(!tl.snapEnabled)}
            >
              吸附
            </Button>
          </Tooltip>
          <Tooltip label="吸附帧步长">
            <Select
              w={58}
              disabled={!tl.snapEnabled}
              allowDeselect={false}
              withCheckIcon={false}
              rightSectionWidth={18}
              data={SNAP_OPTIONS}
              value={String(tl.snapFrames)}
              styles={{ input: { fontFamily: 'var(--font-mono)', paddingLeft: 6, paddingRight: 18 } }}
              comboboxProps={{ width: 72, zIndex: 1350, shadow: 'sm' }}
              onChange={(val) => { if (val) tl.setSnapFrames(Number(val)); }}
              aria-label="吸附帧步长"
            />
          </Tooltip>
        </Group>

        {canDelete && (
          <>
            <Divider orientation="vertical" h={14} style={{ flexShrink: 0 }} />
            <Tooltip label="删除选中项 (Delete)">
              <Button variant="light" color="red" px={6} style={{ flexShrink: 0 }} onClick={() => deleteSelectedItem()} leftSection={<Trash2 size={11} />}>
                删除
              </Button>
            </Tooltip>
          </>
        )}

        <div style={{ flex: 1, minWidth: 4 }} />

        {/* View filter segmented toggle + search + compact row height toggle */}
        <div className="tl-view-seg" role="group" aria-label="轨道视图过滤">
          {viewFilterOptions.map((opt) => (
            <Tooltip key={opt.value} label={opt.title}>
              <button
                type="button"
                className={`tl-view-seg-btn${tl.viewFilter === opt.value ? ' active' : ''}`}
                aria-pressed={tl.viewFilter === opt.value}
                onClick={() => tl.setViewFilter(opt.value)}
              >
                {opt.label}
              </button>
            </Tooltip>
          ))}
        </div>

        <div className="tl-search-box">
          <Search size={11} color="var(--text-dim)" style={{ position: 'absolute', left: 6, pointerEvents: 'none' }} />
          <input
            type="text"
            className="tl-search-input"
            placeholder="搜索轨道/属性..."
            value={tl.searchQuery}
            onChange={(e) => tl.setSearchQuery(e.currentTarget.value)}
            onKeyDown={(e) => {
              if (e.key === 'Escape') {
                if (tl.searchQuery) tl.setSearchQuery('');
                e.currentTarget.blur();
              }
            }}
            aria-label="搜索轨道与内联属性"
          />
          {tl.searchQuery && (
            <button
              type="button"
              className="tl-search-clear"
              onClick={() => tl.setSearchQuery('')}
              aria-label="清除搜索"
            >
              <X size={10} />
            </button>
          )}
        </div>

        <Tooltip label={tl.compactMode ? '切换常规行高 (32/28/26px)' : '切换紧凑行高 (26/24/22px)'}>
          <ActionIcon
            variant={tl.compactMode ? 'light' : 'default'}
            color={tl.compactMode ? 'indigo' : undefined}
            style={{ flexShrink: 0 }}
            onClick={tl.toggleCompactMode}
            aria-label={tl.compactMode ? '切换常规行高' : '切换紧凑行高'}
          >
            {tl.compactMode ? <ChevronsUpDown size={12} /> : <ChevronsDownUp size={12} />}
          </ActionIcon>
        </Tooltip>

        <Divider orientation="vertical" h={14} style={{ flexShrink: 0 }} />

        {isLive && liveLink.syncTimelineEnabled && (
          <Badge variant="light" color="indigo" radius="xl" style={{ flexShrink: 0 }}>
            Live Sync
          </Badge>
        )}

        <Tooltip label={schemaTooltip}>
          <Button
            variant={showSchemaBanner ? 'light' : 'default'}
            color={showSchemaBanner ? 'orange' : undefined}
            px={6}
            style={{ flexShrink: 0 }}
            loading={timelineSchema.loading}
            leftSection={<RefreshCw size={11} />}
            onClick={() => void refreshTimelineSchema()}
          >
            刷新 Schema
          </Button>
        </Tooltip>

        <Tooltip label="适配时间轴区域 (F)">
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
            <ActionIcon variant="default" onClick={() => tl.setPxPerSec(tl.pxPerSec / 1.25)} aria-label="水平缩小">
              <ZoomOut size={12} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label="水平放大">
            <ActionIcon variant="default" onClick={() => tl.setPxPerSec(tl.pxPerSec * 1.25)} aria-label="水平放大">
              <ZoomIn size={12} />
            </ActionIcon>
          </Tooltip>
        </Group>
      </div>

      {/* Schema warning banner when main mod schema is not built or errored */}
      {showSchemaBanner && (
        <Alert
          color={schemaSnap?.status === 'error' || timelineSchema.error ? 'red' : 'orange'}
          variant="light"
          py={4}
          px={10}
          radius={0}
          icon={<AlertTriangle size={13} />}
          style={{ flexShrink: 0, borderBottom: '1px solid var(--border)' }}
        >
          <Group justify="space-between" align="center" gap={8} wrap="nowrap">
            <Text size="xs" style={{ lineHeight: 1.35 }}>
              {timelineSchema.error
                ? `Schema 拉取失败：${timelineSchema.error}。请先构建主 Mod 后点击刷新。`
                : `${schemaSnap?.message ?? '离线时间轴 Schema 未就绪'} — 请先构建主 Mod 后点击刷新。`}
            </Text>
            <Button
              size="compact-xs"
              variant="light"
              color="orange"
              loading={timelineSchema.loading}
              onClick={() => void refreshTimelineSchema()}
            >
              刷新
            </Button>
          </Group>
        </Alert>
      )}

      {/* Fixed Header Row: Track List Corner (32px) + 60fps Frame Ruler (32px) */}
      <div className="tl-header-bar" style={{ height: RULER_H }}>
        <div
          className={`tl-headers-corner${sel.kind === 'timeline' ? ' active' : ''}`}
          style={{ width: headerWidth, height: RULER_H }}
        >
          <Tooltip label="点击查看时间轴根节点属性">
            <button
              type="button"
              className="tl-corner-title-btn"
              onClick={() => tl.setSelection({ kind: 'timeline' })}
            >
              轨道列表
            </button>
          </Tooltip>
          <Button
            variant="filled"
            color="indigo"
            h={22}
            px={7}
            leftSection={<Plus size={11} />}
            onClick={openAddInputPicker}
          >
            添加 Input
          </Button>
        </div>

        <div
          className="tl-header-resizer"
          data-dragging={isResizingHeader ? 'true' : undefined}
          style={{ left: headerWidth - 2 }}
          title="拖动调整轨道列表宽度（双击恢复默认）"
          onPointerDown={startHeaderResize}
          onDoubleClick={(e) => {
            e.stopPropagation();
            tl.setHeaderWidth(DEFAULT_TIMELINE_HEADER_WIDTH);
          }}
        />

        <div style={{ flex: 1, minWidth: 0, overflow: 'hidden', height: RULER_H }}>
          <div
            ref={rulerHostRef}
            className="tl-ruler-host"
            style={{ height: RULER_H, cursor: isPanning ? 'grabbing' : 'ew-resize' }}
            onContextMenu={(e) => e.preventDefault()}
            onPointerDown={(e) => startScrub(e, e.currentTarget.getBoundingClientRect().left)}
          >
            {/* Timeline Duration Fill + Dashed End Edge */}
            <div
              style={{
                position: 'absolute', top: 0, bottom: 0, left: timeToX(0),
                width: Math.max(1, effectiveDuration * tl.pxPerSec),
                background: 'rgba(63, 81, 181, 0.06)',
                borderRight: '1px dashed rgba(63, 81, 181, 0.5)',
                pointerEvents: 'none',
              }}
            />

            {/* 60fps Minor & Major Frame Ticks */}
            {minorTicks.map((f) => (
              <div
                key={`m-${f}`}
                style={{
                  position: 'absolute', left: timeToX(f / TIMELINE_FPS), bottom: 0, width: 1, height: 5,
                  background: 'rgba(33, 33, 33, 0.14)', pointerEvents: 'none',
                }}
              />
            ))}
            {majorTicks.map((f) => (
              <div key={f} style={{ position: 'absolute', left: timeToX(f / TIMELINE_FPS), top: 0, bottom: 0, pointerEvents: 'none' }}>
                <div style={{ position: 'absolute', bottom: 0, width: 1, height: 10, background: 'rgba(33, 33, 33, 0.28)' }} />
                <span className="input-mono" style={{ position: 'absolute', left: 3, top: 4, fontSize: 10, color: '#616161', whiteSpace: 'nowrap' }}>
                  {formatFrameTick(f, majorFrames)}
                </span>
              </div>
            ))}

            {/* Draggable Timeline Duration End-Flag Handle */}
            <div
              className="anim-duration-handle"
              data-dragging={draftDuration !== null ? 'true' : undefined}
              style={{ left: timeToX(effectiveDuration) - 5 }}
              title={`拖动调整时间轴时长 (当前 ${formatFrameWithSec(secToFrame(effectiveDuration))})`}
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
                position: 'absolute', left: timeToX(tl.currentTime) - 5, bottom: 0, width: 0, height: 0,
                borderLeft: '5px solid transparent', borderRight: '5px solid transparent', borderTop: '8px solid #D32F2F',
                pointerEvents: 'none', zIndex: 7,
              }}
            />
          </div>
        </div>
      </div>

      {/* Single Unified Vertical Scroll Area — guarantees 0px horizontal line alignment */}
      <div ref={scrollBodyRef} className="tl-scroll-body" onScroll={() => { if (ctxMenu) setCtxMenu(null); }}>
        {isEmptyView ? (
          <div className="panel-empty" style={{ minHeight: 140 }}>
            {tl.searchQuery.trim() ? (
              <>
                <Text size="xs" c="dimmed">无匹配「{tl.searchQuery.trim()}」的轨道或属性</Text>
                <Group gap={6}>
                  <Button variant="default" onClick={() => tl.setSearchQuery('')}>清除搜索</Button>
                  {tl.viewFilter !== 'all' && (
                    <Button variant="light" color="indigo" onClick={() => tl.setViewFilter('all')}>返回全部轨道</Button>
                  )}
                </Group>
              </>
            ) : tl.viewFilter === 'pinned' ? (
              <>
                <Text size="xs" c="dimmed">暂无置顶轨道 · 点击任意轨道左侧的 📌 即可置顶至联合编辑区</Text>
                <Button variant="light" color="indigo" onClick={() => tl.setViewFilter('all')}>返回全部轨道</Button>
              </>
            ) : (
              <>
                <Text size="xs" c="dimmed">暂无已展开的内联动画或置顶参照轨 · 点击动画片段的展开箭头即可编辑</Text>
                <Button variant="light" color="indigo" onClick={() => tl.setViewFilter('all')}>返回全部轨道</Button>
              </>
            )}
          </div>
        ) : (
          <div ref={scrollInnerRef} className="tl-scroll-inner" onPointerDownCapture={(e) => blurActiveEditable(e.target)}>
            {/* Left Column: Pinned Joint Area + Global + Inputs & Track Header Rows */}
            <div
              className="tl-left-col"
              style={{ width: headerWidth }}
              onClick={(e) => { if (e.target === e.currentTarget) tl.setSelection({ kind: 'timeline' }); }}
            >
              {/* Top Pinned Joint Area (non-sticky) */}
              {viewPlan.pinnedTracks.length > 0 && (
                <>
                  <div className="tl-hdr-pinned-bar" style={{ height: pinnedBarH }}>
                    <Group gap={4} wrap="nowrap" miw={0}>
                      <Pin size={11} style={{ flexShrink: 0 }} />
                      <span className="tree-label" style={{ fontSize: 10.5, fontWeight: 600 }}>
                        置顶联合区 ({viewPlan.pinnedTracks.length !== viewPlan.pinnedCount ? `${viewPlan.pinnedTracks.length}/${viewPlan.pinnedCount}` : viewPlan.pinnedTracks.length})
                      </span>
                    </Group>
                    <button
                      type="button"
                      className="tl-pinned-clear-btn"
                      onClick={() => tl.clearPinnedTracks()}
                      title="清空全部置顶轨道"
                    >
                      清空置顶
                    </button>
                  </div>
                  {viewPlan.pinnedTracks.map((plan) => renderTrackHeaderPlan(plan, true))}
                  {viewPlan.hasPinnedAndMain && <div className="tl-pinned-divider" />}
                </>
              )}

              {/* Grouped Global & Input Sections (pinned tracks omitted to prevent duplicate mounting) */}
              {viewPlan.groups.map((group) => {
                if (group.kind === 'global') {
                  return (
                    <Fragment key="group-global">
                      <div
                        className={`tl-hdr-global${sel.kind === 'globalGroup' ? ' active' : ''}`}
                        style={{ height: rowH }}
                        onClick={() => tl.setSelection({ kind: 'globalGroup' })}
                        title="顶层全局轨道（目标：TimelineContext）"
                      >
                        <Tooltip label={isGroupExpandForced ? '过滤视图下分组自动展开' : (group.collapsed ? '展开全局轨' : '折叠全局轨')}>
                          <ActionIcon
                            variant="subtle"
                            color="gray"
                            w={18}
                            h={18}
                            disabled={isGroupExpandForced}
                            style={{ flexShrink: 0 }}
                            onClick={(e) => {
                              e.stopPropagation();
                              if (!isGroupExpandForced) tl.toggleGlobalCollapsed();
                            }}
                            aria-label={group.collapsed ? '展开全局轨' : '折叠全局轨'}
                          >
                            {group.collapsed ? <ChevronRight size={12} /> : <ChevronDown size={12} />}
                          </ActionIcon>
                        </Tooltip>
                        <Globe size={12} color="var(--accent)" style={{ flexShrink: 0 }} />
                        <span className="tree-label">Global</span>
                        <span className="tl-input-type-tag" title="TimelineContext">
                          {globalTracks.length > 0 ? `${globalTracks.length} 轨` : 'Context'}
                        </span>
                        <Group gap={1} wrap="nowrap" style={{ flexShrink: 0 }} onClick={(e) => e.stopPropagation()}>
                          <Menu
                            opened={addMenuScope === 'global'}
                            onChange={(open) => setAddMenuScope(open ? 'global' : null)}
                            position="bottom-end"
                            offset={2}
                            width={186}
                            withinPortal
                            zIndex={1350}
                          >
                            <Menu.Target>
                              <Tooltip label="添加全局轨道">
                                <ActionIcon variant="subtle" color="indigo" w={20} h={20} aria-label="添加全局轨道">
                                  <Plus size={12} />
                                </ActionIcon>
                              </Tooltip>
                            </Menu.Target>
                            <Menu.Dropdown>
                              <Menu.Label>全局轨 (TimelineContext)</Menu.Label>
                              <Menu.Item
                                leftSection={<span className="tl-badge" style={{ background: `${TRACK_META.event.color}1F`, color: TRACK_META.event.color }}>E</span>}
                                onClick={() => handleAddGlobalTrack('event')}
                              >
                                事件轨 (Event)
                              </Menu.Item>
                              <Menu.Item
                                leftSection={<span className="tl-badge" style={{ background: `${TRACK_META.window.color}1F`, color: TRACK_META.window.color }}>W</span>}
                                onClick={() => handleAddGlobalTrack('window')}
                              >
                                窗口轨 (Window)
                              </Menu.Item>
                            </Menu.Dropdown>
                          </Menu>
                        </Group>
                      </div>
                      {!group.collapsed && group.tracks.map((plan) => renderTrackHeaderPlan(plan, false, group.tracks.length))}
                    </Fragment>
                  );
                }

                const input = group.input!;
                const inputIdx = group.inputIdx!;
                const isInputSel = sel.kind === 'input' && sel.inputIdx === inputIdx;
                const inputSchema = group.inputSchema;
                const inputIssue = getInputValidationIssue(input, inputIdx, inputs, editorSchema);
                const liveTargetId = liveTargetsByInputIdx[inputIdx];
                const showInputGrip = inputs.length > 1;
                const isInputDragSource = reorderDrag?.target.kind === 'input' && reorderDrag.target.fromInputIdx === inputIdx;

                return (
                  <div key={`${input.id}-${inputIdx}`} data-reorder-input={inputIdx}>
                    <div
                      className={`tl-hdr-slot${isInputSel ? ' active' : ''}${isInputDragSource ? ' tl-reorder-source' : ''}`}
                      style={{ height: rowH }}
                      onClick={() => tl.setSelection({ kind: 'input', inputIdx })}
                      onDoubleClick={() => startRenameInput(inputIdx, input.id)}
                    >
                      {showInputGrip && (
                        <span
                          className={`tl-drag-handle${isMainReorderBlocked ? ' disabled' : ''}${isInputDragSource ? ' dragging' : ''}`}
                          title={isMainReorderBlocked ? mainReorderBlockedTip : '上下拖拽调整 Input 分组顺序'}
                          onClick={(e) => e.stopPropagation()}
                          onDoubleClick={(e) => e.stopPropagation()}
                          onPointerDown={(e) => {
                            e.stopPropagation();
                            if (!isMainReorderBlocked) startReorderDrag(e, { kind: 'input', fromInputIdx: inputIdx });
                          }}
                        >
                          <GripVertical size={11} />
                        </span>
                      )}
                      <Tooltip label={isGroupExpandForced ? '过滤视图下分组自动展开' : (group.collapsed ? '展开输入' : '折叠输入')}>
                        <ActionIcon
                          variant="subtle"
                          color="gray"
                          w={18}
                          h={18}
                          disabled={isGroupExpandForced}
                          style={{ flexShrink: 0 }}
                          onClick={(e) => {
                            e.stopPropagation();
                            if (!isGroupExpandForced) tl.toggleInputCollapsed(input.id);
                          }}
                          onDoubleClick={(e) => e.stopPropagation()}
                          aria-label={group.collapsed ? '展开输入' : '折叠输入'}
                        >
                          {group.collapsed ? <ChevronRight size={12} /> : <ChevronDown size={12} />}
                        </ActionIcon>
                      </Tooltip>
                      <Layers size={12} color="var(--cyan)" style={{ flexShrink: 0 }} />

                      {renamingInput?.idx === inputIdx ? (
                        <TextInput
                          style={{ flex: 1, minWidth: 0 }}
                          styles={{ input: { height: Math.min(22, rowH - 6), minHeight: Math.min(22, rowH - 6), fontFamily: 'var(--font-mono)', paddingLeft: 5, paddingRight: 5 } }}
                          autoFocus
                          value={renamingInput.value}
                          onFocus={(e) => e.currentTarget.select()}
                          onClick={(e) => e.stopPropagation()}
                          onDoubleClick={(e) => e.stopPropagation()}
                          onChange={(e) => setRenamingInput({ idx: inputIdx, value: e.currentTarget.value })}
                          onBlur={commitRenameInput}
                          onKeyDown={(e) => {
                            e.stopPropagation();
                            if (e.nativeEvent.isComposing || e.keyCode === 229) return;
                            if (e.key === 'Enter') {
                              e.preventDefault();
                              commitRenameInput();
                            } else if (e.key === 'Escape') {
                              e.preventDefault();
                              cancelRenameInput();
                            }
                          }}
                        />
                      ) : (
                        <>
                          <span
                            className="tree-label"
                            title={inputSchema?.summary
                              ? `${input.id} (${input.type}) — ${inputSchema.summary}（双击重命名）`
                              : `${input.id} (${input.type})（双击重命名）`}
                          >
                            {input.id || '<未命名>'}
                          </span>
                          {isLive && liveTargetId && (
                            <Tooltip label={`Live Link: ${liveTargetId}`}>
                              <span style={{ width: 6, height: 6, borderRadius: '50%', background: 'var(--teal)', flexShrink: 0 }} />
                            </Tooltip>
                          )}
                          {inputIssue && (
                            <Tooltip label={inputIssue} multiline maw={260}>
                              <span style={{ display: 'inline-flex', alignItems: 'center', color: '#D32F2F', flexShrink: 0 }}>
                                <AlertTriangle size={12} />
                              </span>
                            </Tooltip>
                          )}
                          <Group
                            gap={1}
                            wrap="nowrap"
                            style={{ flexShrink: 0 }}
                            onClick={(e) => e.stopPropagation()}
                            onDoubleClick={(e) => e.stopPropagation()}
                          >
                            <Menu
                              opened={addMenuScope === inputIdx}
                              onChange={(open) => setAddMenuScope(open ? inputIdx : null)}
                              position="bottom-end"
                              offset={2}
                              width={244}
                              withinPortal
                              zIndex={1350}
                            >
                              <Menu.Target>
                                <Tooltip label="按目标成员新增轨道">
                                  <ActionIcon variant="subtle" color="indigo" w={20} h={20} aria-label="新增轨道">
                                    <Plus size={12} />
                                  </ActionIcon>
                                </Tooltip>
                              </Menu.Target>
                              <Menu.Dropdown>
                                <Menu.Label>向 {input.id} 新增轨道（选目标成员）</Menu.Label>
                                {!inputSchema ? (
                                  <Menu.Item disabled>
                                    <Text size="xs" c="dimmed">输入类型「{input.type}」未在 Schema 中注册</Text>
                                  </Menu.Item>
                                ) : inputSchema.members.length === 0 ? (
                                  <Menu.Item disabled>
                                    <Text size="xs" c="dimmed">该输入未暴露任何成员</Text>
                                  </Menu.Item>
                                ) : (
                                  inputSchema.members.map((member) => (
                                    member.isAnimationRuntime ? (
                                      <Menu.Item
                                        key={member.key}
                                        title={member.summary ?? `${member.key} (${member.leafTypeName})`}
                                        leftSection={<span className="tl-badge" style={{ background: `${TRACK_META.animation.color}1F`, color: TRACK_META.animation.color }}>A</span>}
                                        rightSection={<Text size="xs" c="dimmed" ff="monospace" style={{ fontSize: 10 }}>Anim</Text>}
                                        onClick={() => handleAddInputTrack(inputIdx, member.key, 'animation')}
                                      >
                                        <Text size="xs" ff="monospace" fw={500}>{member.key}</Text>
                                      </Menu.Item>
                                    ) : (
                                      <Menu.Sub
                                        key={member.key}
                                        position="right-start"
                                        offset={4}
                                        closeDelay={120}
                                        middlewares={{ flip: true, shift: { crossAxis: true, padding: 8 } }}
                                      >
                                        <Menu.Sub.Target>
                                          <Menu.Sub.Item
                                            title={member.summary ?? `${member.key} (${member.leafTypeName})`}
                                            rightSection={(
                                              <Group gap={4} wrap="nowrap">
                                                <Text size="xs" c="dimmed" style={{ fontSize: 10 }}>{member.leafTypeName}</Text>
                                                <ChevronRight size={11} />
                                              </Group>
                                            )}
                                          >
                                            <Text size="xs" ff="monospace" fw={500}>{member.key}</Text>
                                          </Menu.Sub.Item>
                                        </Menu.Sub.Target>
                                        <Menu.Sub.Dropdown style={{ minWidth: 168 }}>
                                          <Menu.Label>{input.id}.{member.key}</Menu.Label>
                                          <Menu.Item
                                            leftSection={<span className="tl-badge" style={{ background: `${TRACK_META.event.color}1F`, color: TRACK_META.event.color }}>E</span>}
                                            onClick={() => handleAddInputTrack(inputIdx, member.key, 'event')}
                                          >
                                            事件轨 (Event)
                                          </Menu.Item>
                                          <Menu.Item
                                            leftSection={<span className="tl-badge" style={{ background: `${TRACK_META.window.color}1F`, color: TRACK_META.window.color }}>W</span>}
                                            onClick={() => handleAddInputTrack(inputIdx, member.key, 'window')}
                                          >
                                            窗口轨 (Window)
                                          </Menu.Item>
                                        </Menu.Sub.Dropdown>
                                      </Menu.Sub>
                                    )
                                  ))
                                )}
                              </Menu.Dropdown>
                            </Menu>

                            <Tooltip label="重命名输入 ID">
                              <ActionIcon
                                variant="subtle"
                                color="gray"
                                w={20}
                                h={20}
                                className="tl-row-hover-btn"
                                onClick={() => startRenameInput(inputIdx, input.id)}
                                aria-label="重命名输入"
                              >
                                <Pencil size={11} />
                              </ActionIcon>
                            </Tooltip>
                            <Tooltip label="删除输入">
                              <ActionIcon
                                variant="subtle"
                                color="red"
                                w={20}
                                h={20}
                                className="tl-row-hover-btn"
                                onClick={() => handleDeleteInput(inputIdx)}
                                aria-label="删除输入"
                              >
                                <Trash2 size={11} />
                              </ActionIcon>
                            </Tooltip>
                          </Group>
                        </>
                      )}
                    </div>

                    {!group.collapsed && group.tracks.map((plan) => renderTrackHeaderPlan(plan, false, group.tracks.length))}
                  </div>
                );
              })}

              {tl.viewFilter === 'all' && !tl.searchQuery.trim() && inputs.length === 0 && (
                <div style={{ padding: '14px 10px', textAlign: 'center', display: 'flex', flexDirection: 'column', alignItems: 'center', gap: 6 }}>
                  <Text size="xs" c="dimmed">暂无输入集合，添加 Input 后可创建动画 / 事件 / 窗口轨</Text>
                  <Button size="compact-xs" variant="light" color="indigo" leftSection={<Plus size={11} />} onClick={openAddInputPicker}>
                    添加 Input
                  </Button>
                </div>
              )}
            </div>

            <div
              className="tl-header-resizer"
              data-dragging={isResizingHeader ? 'true' : undefined}
              style={{ left: headerWidth - 2 }}
              title="拖动调整轨道列表宽度（双击恢复默认）"
              onPointerDown={startHeaderResize}
              onDoubleClick={(e) => {
                e.stopPropagation();
                tl.setHeaderWidth(DEFAULT_TIMELINE_HEADER_WIDTH);
              }}
            />

            {/* Right Column: Shared 60fps Grid + Pinned + Global / Input / Track Lanes */}
            <div
              ref={lanesHostRef}
              className="tl-right-col"
              style={{ cursor: isPanning ? 'grabbing' : undefined }}
              onContextMenu={(e) => e.preventDefault()}
              onPointerDown={(e) => {
                if (e.button === 1) startHorizontalPan(e);
                else if (e.button === 2) startRightPanOrContextMenu(e, null);
              }}
            >
              {/* Shared Vertical 60fps Frame Gridlines */}
              {majorTicks.map((f) => (
                <div
                  key={f}
                  style={{
                    position: 'absolute', left: timeToX(f / TIMELINE_FPS), top: 0, bottom: 0, width: 1,
                    background: 'rgba(15, 23, 42, 0.055)', pointerEvents: 'none', zIndex: 0,
                  }}
                />
              ))}

              {/* Shared Timeline Duration Dashed Line */}
              <div
                className="tl-duration-line"
                style={{ left: timeToX(effectiveDuration) }}
                title={`总时长 ${formatFrameWithSec(secToFrame(effectiveDuration))}`}
              />

              {/* Live Magnet Snap Guide Line */}
              {snapGuide !== null && (
                <div className="tl-snap-guide" style={{ left: timeToX(snapGuide) }} />
              )}

              {/* Top Pinned Joint Area lanes matching left column 1-to-1 */}
              {viewPlan.pinnedTracks.length > 0 && (
                <>
                  <div className="tl-lane-pinned-bar" style={{ height: pinnedBarH }} />
                  {viewPlan.pinnedTracks.map((plan) => renderTrackLanePlan(plan, true))}
                  {viewPlan.hasPinnedAndMain && <div className="tl-pinned-divider" />}
                </>
              )}

              {/* Grouped Global & Input lane rows matching left column 1-to-1 */}
              {viewPlan.groups.map((group) => {
                if (group.kind === 'global') {
                  return (
                    <Fragment key="lane-group-global">
                      <div
                        className={`tl-lane-global${sel.kind === 'globalGroup' ? ' active' : ''}`}
                        style={{ height: rowH }}
                        onClick={() => tl.setSelection({ kind: 'globalGroup' })}
                      />
                      {!group.collapsed && group.tracks.map((plan) => renderTrackLanePlan(plan, false))}
                    </Fragment>
                  );
                }

                const input = group.input!;
                const inputIdx = group.inputIdx!;
                const isInputSel = sel.kind === 'input' && sel.inputIdx === inputIdx;
                const isInputLaneDragSource = reorderDrag?.target.kind === 'input' && reorderDrag.target.fromInputIdx === inputIdx;

                return (
                  <Fragment key={`${input.id}-${inputIdx}`}>
                    <div
                      className={`tl-lane-slot${isInputSel ? ' active' : ''}${isInputLaneDragSource ? ' tl-reorder-source' : ''}`}
                      style={{ height: rowH }}
                      onClick={() => tl.setSelection({ kind: 'input', inputIdx })}
                    />
                    {!group.collapsed && group.tracks.map((plan) => renderTrackLanePlan(plan, false))}
                  </Fragment>
                );
              })}

              {/* Shared Red Playhead Line */}
              <div
                style={{
                  position: 'absolute', left: timeToX(tl.currentTime), top: 0, bottom: 0, width: 1.5,
                  background: '#D32F2F', pointerEvents: 'none', zIndex: 8,
                }}
              />
            </div>

            {reorderDrag !== null && reorderDrag.indicatorY !== null && (
              <div className="tl-reorder-indicator" style={{ top: reorderDrag.indicatorY }} />
            )}
          </div>
        )}
      </div>

      {/* Mount context menu in body Portal so Dockview's contain: layout does not offset fixed anchor coordinates. */}
      <Portal>
        <Menu
          opened={ctxMenu !== null}
          onChange={(open) => { if (!open) setCtxMenu(null); }}
          position="bottom-start"
          offset={0}
          floatingStrategy="fixed"
          withinPortal
          zIndex={1400}
          middlewares={{ flip: true, shift: { crossAxis: true, padding: 8 } }}
        >
          <Menu.Target>
            <div style={{ position: 'fixed', left: ctxMenu?.x ?? -9999, top: ctxMenu?.y ?? -9999, width: 0, height: 0, pointerEvents: 'none' }} />
          </Menu.Target>
          <Menu.Dropdown style={{ minWidth: 204 }} onContextMenu={(e) => e.preventDefault()}>
            {ctxMenu && (() => {
              const target = ctxMenu.target;
              if (target.kind === 'item') {
                const animClipPath = target.itemKind === 'animationClip'
                  ? toCanonicalAssetPath((target.itemRef as TimelineAnimationClipData).clip ?? '')
                  : '';
                const animClipKey = target.itemKind === 'animationClip' && target.scope !== 'global'
                  ? makeInlineClipKey(target.scope, target.trackIdx, target.itemIdx)
                  : '';
                const isExpanded = animClipKey ? Boolean(tl.expandedInlineClips[animClipKey]) : false;

                return (
                  <>
                    {animClipPath && target.scope !== 'global' && (
                      <>
                        <Menu.Item
                          leftSection={isExpanded ? <ChevronUp size={12} /> : <ChevronDown size={12} />}
                          onClick={() => {
                            if (target.scope !== 'global') {
                              handleToggleInlineClip(target.scope, target.trackIdx, target.itemIdx, animClipPath);
                            }
                            setCtxMenu(null);
                          }}
                        >
                          {isExpanded ? '收起内联 .anim 轨道' : '展开内联 .anim 轨道'}
                        </Menu.Item>
                        <Menu.Item
                          leftSection={<ExternalLink size={12} />}
                          onClick={() => {
                            void useEditorStore.getState().openAsset(animClipPath);
                            setCtxMenu(null);
                          }}
                        >
                          在独立标签页打开
                        </Menu.Item>
                        <Menu.Divider />
                      </>
                    )}
                    <Menu.Item
                      color="red"
                      leftSection={<Trash2 size={12} />}
                      onClick={() => {
                        deleteTrackItem(target.itemKind, target.scope, target.trackIdx, target.itemIdx, target.itemRef);
                        setCtxMenu(null);
                      }}
                    >
                      删除
                    </Menu.Item>
                  </>
                );
              }

              const track = getTrackAtScope(doc, target.scope, target.trackIdx);
              if (!track) return null;

              const timeLabel = formatFrameWithSec(secToFrame(target.clickTime));

              if (track.kind === 'animation' && target.scope !== 'global') {
                const inputIdx = target.scope;
                return (
                  <>
                    <Menu.Label>动画轨 · {timeLabel}</Menu.Label>
                    <Menu.Item
                      leftSection={<Plus size={12} />}
                      onClick={() => {
                        addAnimationClip(inputIdx, target.trackIdx, target.clickTime, '');
                        setCtxMenu(null);
                      }}
                    >
                      添加空白动画片段
                    </Menu.Item>
                    {animNodes.length > 0 && (
                      <Menu.Sub
                        position="right-start"
                        offset={4}
                        closeDelay={120}
                        middlewares={{ flip: true, shift: { crossAxis: true, padding: 8 } }}
                      >
                        <Menu.Sub.Target>
                          <Menu.Sub.Item leftSection={<Plus size={12} />} rightSection={<ChevronRight size={11} />}>
                            添加动画片段
                          </Menu.Sub.Item>
                        </Menu.Sub.Target>
                        <Menu.Sub.Dropdown
                          style={{ minWidth: 220, maxWidth: 340, maxHeight: CTX_MENU_LIST_MAX_HEIGHT, overflowY: 'auto' }}
                          onContextMenu={(e) => e.preventDefault()}
                        >
                          {animNodes.map((anim) => (
                            <Menu.Item
                              key={anim.path}
                              title={anim.path}
                              onClick={() => {
                                addAnimationClip(inputIdx, target.trackIdx, target.clickTime, anim.path);
                                setCtxMenu(null);
                              }}
                            >
                              <div className="tl-ctx-item-stack">
                                <span className="tl-ctx-item-title">{basenameOf(anim.path)}</span>
                                <span className="tl-ctx-item-sub">{anim.path}</span>
                              </div>
                            </Menu.Item>
                          ))}
                        </Menu.Sub.Dropdown>
                      </Menu.Sub>
                    )}
                  </>
                );
              }

              if (track.kind === 'animation') return null;

              const isEvent = track.kind === 'event';
              return (
                <>
                  <Menu.Label>{isEvent ? '事件轨' : '窗口轨'} · {timeLabel}</Menu.Label>
                  <Menu.Item
                    leftSection={<Plus size={12} />}
                    onClick={() => {
                      const anchor = { x: ctxMenu.x, y: ctxMenu.y };
                      setCtxMenu(null);
                      addItemToTrack(target.scope, target.trackIdx, track, target.clickTime, firstAnimPath, 'sequencer', anchor);
                    }}
                  >
                    {isEvent ? '新建事件...' : '新建窗口...'}
                  </Menu.Item>
                </>
              );
            })()}
          </Menu.Dropdown>
        </Menu>
      </Portal>

      <AnimationAddTrackModal
        opened={inlineAddTrackTarget !== null && inlineAddTargetDoc !== null}
        tracks={inlineAddTargetDoc?.tracks ?? []}
        skelData={null}
        onClose={() => setInlineAddTrackTarget(null)}
        onAddTracks={handleAddInlineAnimTracks}
      />

      <TimelineAddInputModal
        opened={addInputPopup !== null}
        anchor={addInputPopup?.anchor}
        inputs={editorSchema?.inputs ?? []}
        onClose={() => setAddInputPopup(null)}
        onSelect={handleAddInput}
      />

      <TimelineAddNodeModal owner="sequencer" />
    </div>
  );
}
