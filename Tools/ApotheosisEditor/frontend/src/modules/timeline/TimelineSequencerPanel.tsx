import type React from 'react';
import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  ActionIcon, Alert, Badge, Button, Divider, Group, Menu, NumberInput, Popover, Portal, ScrollArea, Select, Stack, Text, TextInput, Tooltip,
} from '@mantine/core';
import {
  AlertTriangle, Box, Check, ChevronDown, ChevronRight, ChevronUp, ExternalLink, Eye, EyeOff, Layers, Magnet, Maximize2, Pause, Pencil, Play, Plus, RefreshCw, Repeat,
  Save, Search, SkipBack, StepBack, StepForward, Trash2, X, ZoomIn, ZoomOut,
} from 'lucide-react';
import { canonicalDocKey, useEditorStore, type SharedDocumentEntry } from '../../store/editorStore';
import type {
  AnimationClipData, AnimationTrackData, BlendEnvelopeData, KnownValueType, PropertyClipData, TimelineAnimationClipData,
  TimelineAnimationTrackData, TimelineData, TimelineEventNodeData, TimelinePolymorphicNodeSchema, TimelinePropertyTrackData,
  TimelineTrackData, TimelineWindowNodeData,
} from '../../types/assets';
import { AnimationAddTrackModal, type TrackAddRequest } from '../animation/AnimationAddTrackModal';
import {
  defaultValueForType as animDefaultValueForType, evaluateTrack, moveKeyframesByDelta, roundTime as animRoundTime,
  toUiInterpMode, trackColor, upsertTrackKeyframe, type KeyRef,
} from '../animation/animationEval';
import {
  InlineCurveCanvas, InlineCurveHeader, type CurveTimeTransform, type CurveYRange,
} from '../animation/AnimationInlineCurveDrawer';
import { TimelineAddNodeModal } from './TimelineAddNodeModal';
import { TimelineAddPropertyModal, type PropertyTrackRequest } from './TimelineAddPropertyModal';
import {
  addAnimationClip, addItemToTrack, copySelectedItem, deleteInlineAnimTrack, deleteSelectedItem, deleteTrackItem,
  insertPolymorphicNode, MAX_TIMELINE_ZOOM_PX, MIN_TIMELINE_ZOOM_PX, mutateInlineAnimDoc, mutateSlot, mutateTrack,
  pasteClipboardAtPlayhead, preserveOrphanDirtyLinkedAnims, resolveActiveHostForFile, TIMELINE_FPS, TIMELINE_FRAME_SEC,
  updateTimelineDoc, useTimelineStore,
} from './timelineStore';
import {
  basenameOf, buildHostInheritanceTree, buildTargetCategoryTree, clampTime, collectAnimNodes, computeTimelineDuration,
  createInlineClipTimeTransform, createSlot, createTrack, ensureEnvelope, filterHostInheritanceTree, flattenTargetCategoryTree,
  getSlotHostBindingStatus, groupNodesByCategory, isDisplayTimeInsideClip, makeInlineClipKey, makeInlineCurveKey,
  normalizeWrapMode, partitionCompatibleNodes, PLAYBACK_SPEEDS, resolveInlineClipDuration, resolveSlotSchema,
  roundTime, snapTime, toCanonicalAssetPath, TRACK_META, type FlattenedTargetCategoryGroup, type TimelineHostTreeNode,
  type TrackKind,
} from './timelineTypes';
import { useTimelineLiveLink } from './useTimelineLiveLink';

const HEADER_W = 240;
const RULER_H = 32;
const ROW_H = 32;
const INLINE_HEADER_H = 28;
const INLINE_ROW_H = 26;
const START_LEFT = 12;

function initialInlineAnimTrackValue(property: string, type: KnownValueType): unknown {
  if (type === 'vec3' && property.endsWith('.Scale')) return [1, 1, 1];
  return animDefaultValueForType(type);
}

interface ExpandedInlineClipInfo {
  slotIdx: number;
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

const SPEED_OPTIONS = PLAYBACK_SPEEDS.map((sp) => ({ value: String(sp), label: `${sp}x` }));
const SNAP_OPTIONS = [
  { value: 'frame', step: TIMELINE_FRAME_SEC, label: '1f' },
  { value: '0.05', step: 0.05, label: '3f · 0.05s' },
  { value: '0.1', step: 0.1, label: '6f · 0.10s' },
  { value: '0.25', step: 0.25, label: '15f · 0.25s' },
] as const;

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

function snapStepToOptionValue(step: number): string {
  if (Math.abs(step - TIMELINE_FRAME_SEC) < 0.005) return 'frame';
  if (Math.abs(step - 0.05) < 0.01) return '0.05';
  if (Math.abs(step - 0.1) < 0.02) return '0.1';
  if (Math.abs(step - 0.25) < 0.02) return '0.25';
  return '0.05';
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

type DragItemKind = 'propertyClip' | 'animationClip' | 'window' | 'event';
type DragMode = 'move' | 'resize-left' | 'resize-right';
type LaneItemRef = PropertyClipData | TimelineAnimationClipData | TimelineWindowNodeData | TimelineEventNodeData;

type LaneContextTarget =
  | { kind: 'item'; itemKind: DragItemKind; slotIdx: number; trackIdx: number; itemIdx: number; itemRef: LaneItemRef }
  | { kind: 'track'; slotIdx: number; trackIdx: number; clickTime: number };

interface LaneContextMenuState {
  x: number;
  y: number;
  target: LaneContextTarget;
}

const RIGHT_DRAG_THRESHOLD_PX = 4;
const CTX_MENU_LIST_MAX_HEIGHT = 'min(60vh, 360px)';
const ANIMATION_RUNTIME_FULL_TYPE = 'Apotheosis.Runtime.Animation.AnimationRuntime';

interface DragPreview {
  kind: DragItemKind;
  slotIdx: number;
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
  const cachedSchemas = useEditorStore((s) => s.cachedSchemas);
  const timelineSchema = useEditorStore((s) => s.timelineSchema);
  const refreshTimelineSchema = useEditorStore((s) => s.refreshTimelineSchema);
  const tl = useTimelineStore();

  const rulerHostRef = useRef<HTMLDivElement | null>(null);
  const lanesHostRef = useRef<HTMLDivElement | null>(null);
  const activeDragCleanupRef = useRef<(() => void) | null>(null);
  const isMountedRef = useRef(true);

  const [rulerWidth, setRulerWidth] = useState(800);
  const [lanesWidth, setLanesWidth] = useState(800);
  const [isPanning, setIsPanning] = useState(false);
  const [draftDuration, setDraftDuration] = useState<number | null>(null);
  const [dragPreview, setDragPreview] = useState<DragPreview | null>(null);
  const [snapGuide, setSnapGuide] = useState<number | null>(null);

  // Integrated slot & track management state
  const [renamingSlot, setRenamingSlot] = useState<{ idx: number; value: string } | null>(null);
  const [renamingTrack, setRenamingTrack] = useState<{ slotIdx: number; trackIdx: number; value: string } | null>(null);
  const renamingTrackRef = useRef(renamingTrack);
  renamingTrackRef.current = renamingTrack;
  const trackRenameDoneRef = useRef(false);
  const [addMenuSlotIdx, setAddMenuSlotIdx] = useState<number | null>(null);
  const [propModalSlotIdx, setPropModalSlotIdx] = useState<number | null>(null);
  const propModalOpenRef = useRef(false);
  const [hostPopoverOpen, setHostPopoverOpen] = useState(false);
  const hostPopoverOpenRef = useRef(false);
  hostPopoverOpenRef.current = hostPopoverOpen;
  const [hostQuery, setHostQuery] = useState('');
  const [collapsedHosts, setCollapsedHosts] = useState<Record<string, boolean>>({});
  const [ctxMenu, setCtxMenu] = useState<LaneContextMenuState | null>(null);
  const ctxMenuRef = useRef(ctxMenu);
  ctxMenuRef.current = ctxMenu;
  const [inlineAddTrackTarget, setInlineAddTrackTarget] = useState<{ slotIdx: number; trackIdx: number; itemIdx: number; animPath: string } | null>(null);
  const [inlineCustomYRanges, setInlineCustomYRanges] = useState<Record<string, CurveYRange | null>>({});
  const [draggingInlineKey, setDraggingInlineKey] = useState(false);

  const doc = activeKind === 'timeline' && document ? (document as TimelineData) : null;
  const hasDoc = doc !== null;
  const slots = doc?.slots ?? [];
  propModalOpenRef.current = propModalSlotIdx !== null && Boolean(slots[propModalSlotIdx]);
  const animNodes = useMemo(() => collectAnimNodes(assetTree), [assetTree]);
  const firstAnimPath = animNodes[0]?.path ?? '';
  const isLive = liveLink.connectionState === 'connected';
  const schemaSnap = timelineSchema.snapshot;
  const editorSchema = schemaSnap?.status === 'ready' ? schemaSnap.schema : null;
  const allHosts = editorSchema?.hosts ?? [];
  const standardTargets = editorSchema?.targets ?? [];
  const activeHost = useMemo(
    () => resolveActiveHostForFile(tl.hostByFile, activeAssetPath, editorSchema?.hosts),
    [tl.hostByFile, activeAssetPath, editorSchema?.hosts],
  );
  const hostTargetTypes = useMemo(
    () => new Set((activeHost?.slots ?? []).map((s) => s.targetType)),
    [activeHost],
  );
  const allTargetGroups = useMemo(
    () => flattenTargetCategoryTree(buildTargetCategoryTree(standardTargets)),
    [standardTargets],
  );
  const { boundTargetGroups, unboundTargetGroups, unboundTargetCount } = useMemo(() => {
    if (!activeHost) {
      return { boundTargetGroups: allTargetGroups, unboundTargetGroups: [] as FlattenedTargetCategoryGroup[], unboundTargetCount: 0 };
    }
    const bound = standardTargets.filter((t) => hostTargetTypes.has(t.key));
    const unbound = standardTargets.filter((t) => !hostTargetTypes.has(t.key));
    return {
      boundTargetGroups: flattenTargetCategoryTree(buildTargetCategoryTree(bound)),
      unboundTargetGroups: flattenTargetCategoryTree(buildTargetCategoryTree(unbound)),
      unboundTargetCount: unbound.length,
    };
  }, [activeHost, allTargetGroups, standardTargets, hostTargetTypes]);
  const hostTree = useMemo(() => buildHostInheritanceTree(allHosts), [allHosts]);
  const filteredHostTree = useMemo(() => filterHostInheritanceTree(hostTree, hostQuery), [hostTree, hostQuery]);
  const slotSchemas = useMemo(
    () => slots.map((s) => resolveSlotSchema(s, liveLink, editorSchema, cachedSchemas)),
    [slots, liveLink, editorSchema, cachedSchemas],
  );
  const animRefCounts = useMemo(() => {
    const counts = new Map<string, number>();
    for (const s of slots) {
      for (const tr of s.tracks ?? []) {
        if (tr.kind !== 'animation') continue;
        for (const c of tr.clips ?? []) {
          const k = canonicalDocKey(c.clip ?? '');
          if (k) counts.set(k, (counts.get(k) ?? 0) + 1);
        }
      }
    }
    return counts;
  }, [slots]);

  const resolveSharedAnimEntry = useCallback((animPath: string): SharedDocumentEntry | null => {
    const key = canonicalDocKey(animPath);
    if (!key) return null;
    const tab = openTabs.find((t) => canonicalDocKey(t.path) === key);
    if (tab) return tab;
    return linkedDocs[key] ?? null;
  }, [openTabs, linkedDocs]);

  useEffect(() => {
    useTimelineStore.getState().resetForDocument();
    setDraftDuration(null);
    setDragPreview(null);
    setSnapGuide(null);
    setRenamingSlot(null);
    setRenamingTrack(null);
    setAddMenuSlotIdx(null);
    setPropModalSlotIdx(null);
    setHostPopoverOpen(false);
    setHostQuery('');
    setCtxMenu(null);
    setInlineAddTrackTarget(null);
    setInlineCustomYRanges({});
    setDraggingInlineKey(false);
  }, [activeAssetPath]);

  // Keep expanded inline clips synced with shared document store; auto-collapse if clip/path disappears.
  useEffect(() => {
    if (!doc) return;
    const expandedKeys = Object.keys(tl.expandedInlineClips);
    if (expandedKeys.length === 0) return;
    const ed = useEditorStore.getState();
    for (const ck of expandedKeys) {
      const parts = ck.split(':');
      const sIdx = Number(parts[0]);
      const tIdx = Number(parts[1]);
      const iIdx = Number(parts[2]);
      const tr = doc.slots?.[sIdx]?.tracks?.[tIdx];
      const clip = tr?.kind === 'animation' ? tr.clips?.[iIdx] : undefined;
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
  }, [doc, tl.expandedInlineClips]);

  useEffect(() => {
    isMountedRef.current = true;
    return () => {
      isMountedRef.current = false;
      activeDragCleanupRef.current?.();
      activeDragCleanupRef.current = null;
    };
  }, []);

  // Auto-close context menu whenever timeline document mutates (Undo/Redo, slot/track/item edits)
  useEffect(() => {
    setCtxMenu(null);
  }, [doc]);

  // Clear stale property-modal slot index if external edits/Undo removed that slot
  useEffect(() => {
    if (propModalSlotIdx !== null && !slots[propModalSlotIdx]) {
      setPropModalSlotIdx(null);
    }
  }, [propModalSlotIdx, slots]);

  useEffect(() => {
    if (!ctxMenu) return;
    const onEsc = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setCtxMenu(null);
    };
    window.addEventListener('keydown', onEsc);
    return () => window.removeEventListener('keydown', onEsc);
  }, [ctxMenu]);

  // Track ruler & lanes viewport widths for tick rendering and Fit View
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
  }, [hasDoc, slots.length]);

  const totalDuration = useMemo(() => (doc ? Math.max(doc.duration || 0, computeTimelineDuration(doc)) : 1), [doc]);
  const explicitDuration = doc && doc.duration > 0 ? doc.duration : totalDuration;
  const effectiveDuration = draftDuration ?? explicitDuration;

  const fitTimelineView = useCallback(() => {
    const usableW = Math.max(120, rulerWidth - START_LEFT);
    const targetDur = Math.max(TIMELINE_FRAME_SEC, explicitDuration);
    const nextZoom = Math.max(MIN_TIMELINE_ZOOM_PX, Math.min(MAX_TIMELINE_ZOOM_PX, usableW / (targetDur * 1.08)));
    useTimelineStore.getState().setView(nextZoom, 0);
  }, [explicitDuration, rulerWidth]);

  const fitRef = useRef(fitTimelineView);
  fitRef.current = fitTimelineView;

  // Non-passive wheel listeners: wheel zooms around cursor X, Shift+wheel / deltaX pans horizontally
  useEffect(() => {
    const onTimeWheel = (e: WheelEvent) => {
      e.preventDefault();
      setCtxMenu(null);
      const target = e.currentTarget as HTMLElement | null;
      if (!target) return;
      const rect = target.getBoundingClientRect();
      const st = useTimelineStore.getState();

      if (e.shiftKey || (!e.ctrlKey && Math.abs(e.deltaX) > Math.abs(e.deltaY))) {
        const delta = Math.abs(e.deltaX) > Math.abs(e.deltaY) ? e.deltaX : e.deltaY;
        st.setScrollX(st.scrollX + delta);
        return;
      }

      const lx = e.clientX - rect.left;
      const curZoom = st.pxPerSec;
      const curScroll = st.scrollX;
      const anchorT = (lx - START_LEFT + curScroll) / curZoom;
      const clampedDelta = Math.max(-180, Math.min(180, e.deltaY));
      const factor = Math.exp(-clampedDelta * 0.0018);
      const nextZoom = Math.max(MIN_TIMELINE_ZOOM_PX, Math.min(MAX_TIMELINE_ZOOM_PX, curZoom * factor));
      const nextScroll = Math.max(0, anchorT * nextZoom - lx + START_LEFT);
      st.setView(nextZoom, nextScroll);
    };

    const rulerEl = rulerHostRef.current;
    const lanesEl = lanesHostRef.current;
    rulerEl?.addEventListener('wheel', onTimeWheel, { passive: false });
    lanesEl?.addEventListener('wheel', onTimeWheel, { passive: false });
    return () => {
      rulerEl?.removeEventListener('wheel', onTimeWheel);
      lanesEl?.removeEventListener('wheel', onTimeWheel);
    };
  }, [hasDoc, slots.length]);

  // 60fps playback ticker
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
      const totalDur = Math.max(TIMELINE_FRAME_SEC, curDoc.duration > 0 ? curDoc.duration : computeTimelineDuration(curDoc));
      let next = st.currentTime + dt * st.speed;
      if (next >= totalDur) {
        if (normalizeWrapMode(curDoc.wrap) === 'Loop') next %= totalDur;
        else { next = totalDur; st.setPlaying(false); }
      }
      st.setCurrentTime(roundTime(next));
      if (useTimelineStore.getState().playing) raf = requestAnimationFrame(tick);
    };
    raf = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(raf);
  }, [tl.playing, doc]);

  // Keyboard shortcuts aligned with AnimationTimelinePanel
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
      if (renamingTrackRef.current) return;
      if (
        propModalOpenRef.current
        || hostPopoverOpenRef.current
        || useTimelineStore.getState().pendingNodeCreate !== null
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
        if (deleteSelectedItem()) e.preventDefault();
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
  }, []);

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
            useTimelineStore.getState().setSelection({
              kind: target.itemKind, slotIdx: target.slotIdx, trackIdx: target.trackIdx, itemIdx: target.itemIdx,
            });
          }
          const x = Math.max(8, Math.min(window.innerWidth - 8, ev.clientX));
          const y = Math.max(8, Math.min(window.innerHeight - 8, ev.clientY));
          setCtxMenu({ x, y, target });
        }
      },
    );
    activeDragCleanupRef.current = cleanup;
  }, []);

  // Collect snap candidate edges across the timeline, excluding the active dragged item
  const collectSnapTargets = useCallback((exclude?: { kind: DragItemKind; slotIdx: number; trackIdx: number; itemIdx: number }): number[] => {
    const targets: number[] = [0, explicitDuration, useTimelineStore.getState().currentTime];
    const curDoc = useEditorStore.getState().document as TimelineData | null;
    const animDurs = useTimelineStore.getState().animDurations;
    if (!curDoc) return targets;

    (curDoc.slots ?? []).forEach((slot, sIdx) => {
      (slot.tracks ?? []).forEach((tr, tIdx) => {
        if (tr.kind === 'property') {
          (tr.clips?.items ?? []).forEach((c, iIdx) => {
            if (exclude?.kind === 'propertyClip' && exclude.slotIdx === sIdx && exclude.trackIdx === tIdx && exclude.itemIdx === iIdx) return;
            const s = Math.max(0, c.start || 0);
            targets.push(s, roundTime(s + Math.max(0.05, c.duration || 0.05)));
          });
        } else if (tr.kind === 'animation') {
          (tr.clips ?? []).forEach((c, iIdx) => {
            if (exclude?.kind === 'animationClip' && exclude.slotIdx === sIdx && exclude.trackIdx === tIdx && exclude.itemIdx === iIdx) return;
            const s = Math.max(0, c.start || 0);
            const dur = Math.max(0.05, c.duration > 0 ? c.duration : (animDurs[toCanonicalAssetPath(c.clip)] ?? 0.5));
            targets.push(s, roundTime(s + dur));
          });
        } else if (tr.kind === 'window') {
          (tr.windows ?? []).forEach((w, iIdx) => {
            if (exclude?.kind === 'window' && exclude.slotIdx === sIdx && exclude.trackIdx === tIdx && exclude.itemIdx === iIdx) return;
            const s = Math.max(0, w.start || 0);
            targets.push(s, Math.max(s + 0.02, w.end || s + 0.02));
          });
        } else {
          (tr.events ?? []).forEach((ev, iIdx) => {
            if (exclude?.kind === 'event' && exclude.slotIdx === sIdx && exclude.trackIdx === tIdx && exclude.itemIdx === iIdx) return;
            targets.push(Math.max(0, ev.t || 0));
          });
        }
      });
    });
    return targets;
  }, [explicitDuration]);

  const commitItemBounds = useCallback((
    kind: DragItemKind, slotIdx: number, trackIdx: number, itemIdx: number, rawStart: number, rawEnd: number, isResize: boolean,
  ) => {
    const nextStart = clampTime(rawStart, 0);
    if (kind === 'event') {
      mutateTrack(slotIdx, trackIdx, (tr) => {
        if (tr.kind !== 'event' || !tr.events?.[itemIdx]) return tr;
        if (Math.abs(nextStart - (tr.events[itemIdx].t || 0)) < 1e-4) return tr;
        const events = tr.events.slice();
        events[itemIdx] = { ...events[itemIdx], t: nextStart };
        return { ...tr, events };
      }, true);
      return;
    }

    if (kind === 'propertyClip') {
      const nextDur = clampTime(Math.max(0.05, rawEnd - nextStart), 0.05);
      mutateTrack<TimelinePropertyTrackData>(slotIdx, trackIdx, (tr) => {
        const c = tr.clips?.items[itemIdx];
        if (!c || (Math.abs(nextStart - (c.start || 0)) < 1e-4 && Math.abs(nextDur - (c.duration || 0.05)) < 1e-4)) return tr;
        const items = tr.clips!.items.slice();
        items[itemIdx] = { ...c, start: nextStart, duration: nextDur };
        return { ...tr, clips: { ...tr.clips!, items } };
      }, true);
      return;
    }

    if (kind === 'animationClip') {
      mutateTrack<TimelineAnimationTrackData>(slotIdx, trackIdx, (tr) => {
        const clips = (tr.clips ?? []).slice();
        const c = clips[itemIdx];
        if (!c) return tr;
        const nextDur = isResize ? clampTime(Math.max(0.05, rawEnd - nextStart), 0.05) : c.duration;
        if (Math.abs(nextStart - (c.start || 0)) < 1e-4 && Math.abs(nextDur - c.duration) < 1e-4) return tr;
        clips[itemIdx] = { ...c, start: nextStart, duration: nextDur };
        return { ...tr, clips };
      }, true);
      return;
    }

    const nextEnd = clampTime(Math.max(nextStart + 0.02, rawEnd), nextStart + 0.02);
    mutateTrack(slotIdx, trackIdx, (tr) => {
      if (tr.kind !== 'window' || !tr.windows?.[itemIdx]) return tr;
      const w = tr.windows[itemIdx];
      if (Math.abs(nextStart - (w.start || 0)) < 1e-4 && Math.abs(nextEnd - (w.end || 0)) < 1e-4) return tr;
      const windows = tr.windows.slice();
      windows[itemIdx] = { ...w, start: nextStart, end: nextEnd };
      return { ...tr, windows };
    }, true);
  }, []);

  const startItemDrag = useCallback((
    e: React.PointerEvent,
    item: { kind: DragItemKind; slotIdx: number; trackIdx: number; itemIdx: number; start: number; end: number },
    mode: DragMode,
  ) => {
    // Allow right/middle button drag to bubble up to Spine-style horizontal pan
    if (e.button === 1 || e.button === 2) return;
    if (e.button !== 0) return;
    blurActiveEditable(e.target);
    e.stopPropagation();
    e.preventDefault();

    useTimelineStore.getState().setSelection({
      kind: item.kind, slotIdx: item.slotIdx, trackIdx: item.trackIdx, itemIdx: item.itemIdx,
    });

    const startClientX = e.clientX;
    const origStart = item.start;
    const origEnd = item.end;
    const origDur = Math.max(0.02, origEnd - origStart);
    const minDur = item.kind === 'window' ? 0.02 : 0.05;
    const snapTargets = collectSnapTargets(item);

    let moved = false;
    let latestStart = origStart;
    let latestEnd = origEnd;

    window.document.body.style.cursor = mode === 'move' ? 'grabbing' : 'ew-resize';
    window.document.body.style.userSelect = 'none';

    bindDrag(
      (ev) => {
        const dx = ev.clientX - startClientX;
        if (!moved && Math.abs(dx) < 3) return;
        moved = true;

        const st = useTimelineStore.getState();
        const dt = dx / st.pxPerSec;
        const useSnap = st.snapEnabled && !ev.altKey;
        const thresholdSec = 8 / st.pxPerSec;

        if (item.kind === 'event') {
          const snapped = snapTime(Math.max(0, origStart + dt), useSnap, st.snapStep, snapTargets, thresholdSec);
          latestStart = snapped.time;
          latestEnd = snapped.time;
          setSnapGuide(snapped.guide);
        } else if (mode === 'move') {
          const rawStart = Math.max(0, origStart + dt);
          const rawEnd = rawStart + origDur;
          const leadSnap = snapTime(rawStart, useSnap, st.snapStep, snapTargets, thresholdSec);
          const trailSnap = snapTime(rawEnd, useSnap, st.snapStep, snapTargets, thresholdSec);
          if (trailSnap.guide !== null && (leadSnap.guide === null || Math.abs(trailSnap.time - rawEnd) < Math.abs(leadSnap.time - rawStart))) {
            latestStart = roundTime(Math.max(0, trailSnap.time - origDur));
            latestEnd = roundTime(latestStart + origDur);
            setSnapGuide(trailSnap.guide);
          } else {
            latestStart = leadSnap.time;
            latestEnd = roundTime(latestStart + origDur);
            setSnapGuide(leadSnap.guide);
          }
        } else if (mode === 'resize-left') {
          const maxStart = Math.max(0, origEnd - minDur);
          const rawStart = Math.max(0, Math.min(maxStart, origStart + dt));
          const snapped = snapTime(rawStart, useSnap, st.snapStep, snapTargets, thresholdSec);
          latestStart = clampTime(Math.min(maxStart, snapped.time), 0);
          latestEnd = origEnd;
          setSnapGuide(snapped.guide);
        } else {
          const rawEnd = Math.max(origStart + minDur, origEnd + dt);
          const snapped = snapTime(rawEnd, useSnap, st.snapStep, snapTargets, thresholdSec);
          latestStart = origStart;
          latestEnd = clampTime(Math.max(origStart + minDur, snapped.time), origStart + minDur);
          setSnapGuide(snapped.guide);
        }

        setDragPreview({
          kind: item.kind, slotIdx: item.slotIdx, trackIdx: item.trackIdx, itemIdx: item.itemIdx,
          start: latestStart, end: latestEnd,
        });
      },
      () => {
        window.document.body.style.cursor = '';
        window.document.body.style.userSelect = '';
        setDragPreview(null);
        setSnapGuide(null);
        if (moved) {
          commitItemBounds(item.kind, item.slotIdx, item.trackIdx, item.itemIdx, latestStart, latestEnd, mode !== 'move');
        }
      },
    );
  }, [collectSnapTargets, commitItemBounds]);

  // Slot & track CRUD handlers (integrated directly in Sequencer left list)
  const handleAddSlot = (targetType?: string) => {
    const newSlot = createSlot(targetType, slots, activeHost);
    updateTimelineDoc((prev) => ({ ...prev, slots: [...(prev.slots ?? []), newSlot] }));
    tl.setSlotCollapsed(newSlot.slotId, false);
    tl.setSelection({ kind: 'slot', slotIdx: slots.length });
  };

  const commitRenameSlot = () => {
    if (!renamingSlot) return;
    const nextId = renamingSlot.value.trim();
    const { idx } = renamingSlot;
    setRenamingSlot(null);
    const oldId = slots[idx]?.slotId;
    if (!nextId || !oldId || oldId === nextId || slots.some((s, i) => i !== idx && s.slotId === nextId)) return;
    const wasCollapsed = Boolean(tl.collapsedSlots[oldId]);
    mutateSlot(idx, (slot) => ({ ...slot, slotId: nextId }));
    tl.setSlotCollapsed(nextId, wasCollapsed);
    const mapped = useEditorStore.getState().liveLink.timelineSlotMappings[oldId];
    if (mapped) useEditorStore.getState().setTimelineSlotMapping(nextId, mapped);
  };

  const startRenameTrack = (slotIdx: number, trackIdx: number, currentName: string) => {
    trackRenameDoneRef.current = false;
    setRenamingTrack({ slotIdx, trackIdx, value: currentName });
  };

  const commitRenameTrack = () => {
    if (trackRenameDoneRef.current || !renamingTrack) return;
    trackRenameDoneRef.current = true;
    const { slotIdx, trackIdx, value } = renamingTrack;
    setRenamingTrack(null);
    const curTrack = slots[slotIdx]?.tracks?.[trackIdx];
    if (!curTrack) return;
    const nextName = value.trim();
    if (nextName === (curTrack.name ?? '')) return;
    mutateTrack(slotIdx, trackIdx, (tr) => ({ ...tr, name: nextName }));
  };

  const cancelRenameTrack = () => {
    trackRenameDoneRef.current = true;
    setRenamingTrack(null);
  };

  const handleDeleteSlot = (slotIdx: number) => {
    const sel = useTimelineStore.getState().selection;
    const removedAnims: string[] = [];
    for (const tr of slots[slotIdx]?.tracks ?? []) {
      if (tr.kind === 'animation') {
        for (const c of tr.clips ?? []) if (c.clip?.trim()) removedAnims.push(c.clip.trim());
      }
    }
    updateTimelineDoc((prev) => ({ ...prev, slots: (prev.slots ?? []).filter((_, i) => i !== slotIdx) }));
    tl.pruneInlineAfterSlotDelete(slotIdx);
    if (removedAnims.length > 0) preserveOrphanDirtyLinkedAnims(removedAnims);
    if (addMenuSlotIdx === slotIdx) setAddMenuSlotIdx(null);
    if (propModalSlotIdx === slotIdx) setPropModalSlotIdx(null);
    setRenamingTrack(null);
    setCtxMenu(null);
    if ('slotIdx' in sel) {
      if (sel.slotIdx === slotIdx) tl.setSelection({ kind: 'timeline' });
      else if (sel.slotIdx > slotIdx) tl.setSelection({ ...sel, slotIdx: sel.slotIdx - 1 });
    }
  };

  const handleAddSingleTrack = (slotIdx: number, kind: TrackKind) => {
    const slot = slots[slotIdx];
    if (!slot) return;
    const tr = createTrack(kind);
    const nextIdx = (slot.tracks ?? []).length;
    mutateSlot(slotIdx, (s) => ({ ...s, tracks: [...(s.tracks ?? []), tr] }));
    tl.setSlotCollapsed(slot.slotId, false);
    tl.setSelection({ kind: 'track', slotIdx, trackIdx: nextIdx });
    setAddMenuSlotIdx(null);
  };

  const handleAddPropertyTracks = (slotIdx: number, items: readonly PropertyTrackRequest[]) => {
    const slot = slots[slotIdx];
    if (!slot || items.length === 0) return;
    const firstNewIdx = (slot.tracks ?? []).length;
    const newTracks = items.map((it) => createTrack('property', { name: it.property, property: it.property, valueType: it.valueType }));
    mutateSlot(slotIdx, (s) => ({ ...s, tracks: [...(s.tracks ?? []), ...newTracks] }));
    tl.setSlotCollapsed(slot.slotId, false);
    tl.setSelection({ kind: 'track', slotIdx, trackIdx: firstNewIdx });
  };

  const handleDeleteTrack = (slotIdx: number, trackIdx: number) => {
    const sel = useTimelineStore.getState().selection;
    const targetTrack = slots[slotIdx]?.tracks?.[trackIdx];
    const removedAnims = targetTrack?.kind === 'animation'
      ? (targetTrack.clips ?? []).map((c) => c.clip?.trim() ?? '').filter(Boolean)
      : [];
    mutateSlot(slotIdx, (slot) => ({ ...slot, tracks: (slot.tracks ?? []).filter((_, i) => i !== trackIdx) }));
    tl.pruneInlineAfterTrackDelete(slotIdx, trackIdx);
    if (removedAnims.length > 0) preserveOrphanDirtyLinkedAnims(removedAnims);
    setRenamingTrack(null);
    setCtxMenu(null);
    if ('slotIdx' in sel && sel.slotIdx === slotIdx && 'trackIdx' in sel) {
      if (sel.trackIdx === trackIdx) tl.setSelection({ kind: 'slot', slotIdx });
      else if (sel.trackIdx > trackIdx) tl.setSelection({ ...sel, trackIdx: sel.trackIdx - 1 });
    }
  };

  const handleToggleInlineClip = (slotIdx: number, trackIdx: number, itemIdx: number, animPath: string) => {
    if (!animPath) return;
    const clipKey = makeInlineClipKey(slotIdx, trackIdx, itemIdx);
    if (useTimelineStore.getState().expandedInlineClips[clipKey]) {
      useTimelineStore.getState().collapseInlineClip(clipKey);
    } else {
      useTimelineStore.getState().setInlineClipExpanded(clipKey, true, animPath);
      void useEditorStore.getState().ensureDocumentLoaded(animPath);
    }
  };

  const handleAddInlineAnimTracks = (items: readonly TrackAddRequest[]): string | null => {
    if (!inlineAddTrackTarget) return '目标动画未就绪';
    const { slotIdx, trackIdx, itemIdx, animPath } = inlineAddTrackTarget;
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

    const tr = doc?.slots?.[slotIdx]?.tracks?.[trackIdx];
    const clip = tr?.kind === 'animation' ? tr.clips?.[itemIdx] : undefined;
    const tx = clip ? createInlineClipTimeTransform(clip) : null;
    const t0 = tx && Math.abs(tx.speedScale) > 1e-6
      ? animRoundTime(Math.max(0, tx.toAnimTime(useTimelineStore.getState().currentTime)))
      : animRoundTime(Math.max(0, clip?.clipIn ?? 0));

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
      duration: Math.max(prev.duration || 0, t0),
      tracks: [...(prev.tracks ?? []), ...newTracks],
    }), { recordUndo: true });

    useTimelineStore.getState().setSelection({
      kind: 'inlineAnimKeys',
      slotIdx,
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
  const canDelete = sel.kind === 'propertyClip'
    || sel.kind === 'animationClip'
    || sel.kind === 'event'
    || sel.kind === 'window'
    || sel.kind === 'inlineAnimKeys';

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
    tl.setPlaying(false);
    const apply = (cx: number, shiftKey: boolean) => {
      const raw = xToTime(cx - rectLeft);
      const st = useTimelineStore.getState();
      const next = shiftKey
        ? snapTime(raw, true, st.snapStep, [], 0).time
        : roundTime(raw);
      st.setCurrentTime(next);
    };
    apply(e.clientX, e.shiftKey);
    bindDrag((ev) => apply(ev.clientX, ev.shiftKey));
  };

  const startDurationDrag = (e: React.PointerEvent) => {
    if (e.button !== 0) return;
    blurActiveEditable(e.target);
    e.stopPropagation();
    e.preventDefault();
    const rectLeft = rulerHostRef.current?.getBoundingClientRect().left ?? 0;
    const initialDur = explicitDuration;
    let latestDur = initialDur;
    window.document.body.style.cursor = 'ew-resize';
    window.document.body.style.userSelect = 'none';
    setDraftDuration(initialDur);

    bindDrag(
      (ev) => {
        const rawT = xToTime(ev.clientX - rectLeft);
        const snapFrames = ev.shiftKey ? 1 : (minorFrames > 0 ? minorFrames : 1);
        const snappedF = Math.max(1, Math.round((rawT * TIMELINE_FPS) / snapFrames) * snapFrames);
        latestDur = roundTime(Math.max(TIMELINE_FRAME_SEC, snappedF / TIMELINE_FPS));
        setDraftDuration(latestDur);
      },
      () => {
        window.document.body.style.cursor = '';
        window.document.body.style.userSelect = '';
        setDraftDuration(null);
        if (Math.abs(latestDur - initialDur) > 1e-5) {
          updateTimelineDoc((prev) => ({ ...prev, duration: latestDur }), true);
        }
      },
    );
  };

  const clientXToLaneTime = (clientX: number, laneEl: HTMLElement): number => {
    const rect = laneEl.getBoundingClientRect();
    const rawT = Math.max(0, xToTime(clientX - rect.left));
    return tl.snapEnabled ? snapTime(rawT, true, tl.snapStep, [], 0).time : roundTime(rawT);
  };

  const onTrackDoubleClick = (e: React.MouseEvent<HTMLDivElement>, slotIdx: number, trackIdx: number, track: TimelineTrackData) => {
    const t = clientXToLaneTime(e.clientX, e.currentTarget);
    addItemToTrack(slotIdx, trackIdx, track, t, firstAnimPath, 'sequencer');
  };

  const resolvePreview = (kind: DragItemKind, slotIdx: number, trackIdx: number, itemIdx: number, start: number, end: number) => {
    if (dragPreview && dragPreview.kind === kind && dragPreview.slotIdx === slotIdx && dragPreview.trackIdx === trackIdx && dragPreview.itemIdx === itemIdx) {
      return { start: dragPreview.start, end: dragPreview.end, dragging: true };
    }
    return { start, end, dragging: false };
  };

  const getExpandedInlineClipsForTrack = (slotIdx: number, trackIdx: number, track: TimelineTrackData): ExpandedInlineClipInfo[] => {
    if (track.kind !== 'animation') return [];
    const out: ExpandedInlineClipInfo[] = [];
    (track.clips ?? []).forEach((clip, itemIdx) => {
      const clipKey = makeInlineClipKey(slotIdx, trackIdx, itemIdx);
      if (!tl.expandedInlineClips[clipKey]) return;
      const animPath = toCanonicalAssetPath(clip.clip ?? '');
      if (!animPath) return;
      const animKey = canonicalDocKey(animPath);
      const entry = resolveSharedAnimEntry(animPath);
      const animDoc = entry && entry.kind === 'anim' && entry.document !== null ? (entry.document as AnimationClipData) : null;
      const fallbackDur = (animDoc && animDoc.duration > 0 ? animDoc.duration : 0) || tl.animDurations[animPath] || 0.5;
      const origStart = Math.max(0, clip.start || 0);
      const origDur = resolveInlineClipDuration(clip, fallbackDur);
      const origEnd = roundTime(origStart + Math.max(0.05, origDur));
      const preview = resolvePreview('animationClip', slotIdx, trackIdx, itemIdx, origStart, origEnd);
      const liveClip: TimelineAnimationClipData = preview.dragging
        ? { ...clip, start: preview.start, duration: clip.duration > 0 ? Math.max(0.05, preview.end - preview.start) : clip.duration }
        : clip;
      const activeStart = preview.start;
      const activeDur = Math.max(0.05, preview.end - preview.start);
      const activeEnd = roundTime(activeStart + activeDur);
      out.push({
        slotIdx,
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
      });
    });
    return out;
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
    const origDisplayT = info.timeTransform.toDisplayTime(primaryKey.t);
    const snapTargets = [0, info.activeStart, info.activeEnd, explicitDuration, useTimelineStore.getState().currentTime];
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
        let dtDisplay = dx / st.pxPerSec;
        if (st.snapEnabled && !ev.altKey) {
          const snapped = snapTime(Math.max(0, origDisplayT + dtDisplay), true, st.snapStep, snapTargets, 8 / st.pxPerSec);
          dtDisplay = snapped.time - origDisplayT;
          setSnapGuide(snapped.guide);
        } else {
          setSnapGuide(null);
        }
        const deltaAnim = dtDisplay * info.timeTransform.speedScale;
        const { nextClip, nextRefs } = moveKeyframesByDelta(baseDoc, dragRefs, deltaAnim);
        const ok = mutateInlineAnimDoc(info.animPath, () => nextClip, { recordUndo: !recorded, ownerTabKey: lockedOwnerTabKey });
        if (!ok) return;
        recorded = true;
        st.setSelection({
          kind: 'inlineAnimKeys',
          slotIdx: info.slotIdx,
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
    const displayT = clientXToLaneTime(e.clientX, e.currentTarget);
    const rawAnimT = info.timeTransform.toAnimTime(displayT);
    if (!Number.isFinite(rawAnimT)) return;
    const animT = animRoundTime(Math.max(0, rawAnimT));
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
        slotIdx: info.slotIdx,
        trackIdx: info.trackIdx,
        itemIdx: info.itemIdx,
        animPath: info.animPath,
        selectedKeys: [insertedRef],
      });
    }
  };

  let headerTrackOrdinal = 0;
  let laneTrackOrdinal = 0;
  const propModalSlot = propModalSlotIdx !== null ? (slots[propModalSlotIdx] ?? null) : null;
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
  const renderTargetFolderGroups = (groups: readonly FlattenedTargetCategoryGroup[], showBoundMark: boolean) => (
    groups.map((group, gIdx) => (
      <Fragment key={group.key}>
        {gIdx > 0 && <Menu.Divider />}
        <Menu.Label>{group.label}</Menu.Label>
        {group.targets.map((t) => (
          <Menu.Item
            key={t.key}
            onClick={() => handleAddSlot(t.key)}
            rightSection={(
              <Group gap={4} wrap="nowrap">
                <Text size="xs" c="dimmed" style={{ fontSize: 10.5 }}>{t.typeName}</Text>
                {showBoundMark && <Check size={11} color="var(--teal)" />}
              </Group>
            )}
          >
            <Text size="xs" ff="monospace" fw={500}>{t.key}</Text>
          </Menu.Item>
        ))}
      </Fragment>
    ))
  );

  const renderAddSlotMenu = (trigger: React.ReactNode) => (
    <Menu position="bottom-start" offset={2} width={250} withinPortal zIndex={1350}>
      <Menu.Target>{trigger}</Menu.Target>
      <Menu.Dropdown>
        {standardTargets.length === 0 ? (
          <Menu.Item disabled>
            <Text size="xs" c="dimmed">未加载编译期 Schema</Text>
          </Menu.Item>
        ) : !activeHost ? (
          <div style={{ maxHeight: CTX_MENU_LIST_MAX_HEIGHT, overflowY: 'auto' }}>
            {renderTargetFolderGroups(allTargetGroups, false)}
          </div>
        ) : (
          <>
            <Menu.Label>宿主提供目标 · {activeHost.typeName}</Menu.Label>
            <div style={{ maxHeight: CTX_MENU_LIST_MAX_HEIGHT, overflowY: 'auto' }}>
              {boundTargetGroups.length > 0 ? (
                renderTargetFolderGroups(boundTargetGroups, true)
              ) : (
                <Menu.Item disabled>
                  <Text size="xs" c="dimmed">当前宿主无匹配标准目标</Text>
                </Menu.Item>
              )}
            </div>
            {unboundTargetCount > 0 && (
              <>
                <Menu.Divider />
                <Menu.Sub
                  position="right-start"
                  offset={4}
                  closeDelay={120}
                  middlewares={{ flip: true, shift: { crossAxis: true, padding: 8 } }}
                >
                  <Menu.Sub.Target>
                    <Menu.Sub.Item rightSection={<ChevronRight size={11} />}>
                      未绑定目标 ({unboundTargetCount})
                    </Menu.Sub.Item>
                  </Menu.Sub.Target>
                  <Menu.Sub.Dropdown
                    style={{ minWidth: 236, maxHeight: CTX_MENU_LIST_MAX_HEIGHT, overflowY: 'auto' }}
                  >
                    {renderTargetFolderGroups(unboundTargetGroups, false)}
                  </Menu.Sub.Dropdown>
                </Menu.Sub>
              </>
            )}
          </>
        )}
        <Menu.Divider />
        <Menu.Item leftSection={<Plus size={11} />} onClick={() => handleAddSlot('')}>
          自定义槽位
        </Menu.Item>
      </Menu.Dropdown>
    </Menu>
  );

  const renderHostTreeNodes = (nodes: readonly TimelineHostTreeNode[], depth: number): React.ReactNode => (
    nodes.map((node) => {
      const { host, children } = node;
      const hasChildren = children.length > 0;
      const isExpanded = Boolean(hostQuery.trim()) || !collapsedHosts[host.fullTypeName];
      const isSelected = activeHost?.fullTypeName === host.fullTypeName;
      const slotPreview = host.slots.map((s) => s.slotId).join(', ');
      const tooltipContent = (
        <div className="tl-host-tooltip">
          <div className="tl-host-tooltip-fqn">{host.fullTypeName}</div>
          {host.summary && <div className="tl-host-tooltip-summary">{host.summary}</div>}
          {slotPreview && <div className="tl-host-tooltip-slots">槽位: {slotPreview}</div>}
        </div>
      );

      return (
        <Fragment key={host.fullTypeName}>
          <Tooltip
            label={tooltipContent}
            multiline
            styles={{ tooltip: { maxWidth: 'calc(100vw - 24px)' } }}
            position="left"
            openDelay={350}
            withinPortal
            zIndex={1450}
          >
            <div
              role="button"
              tabIndex={0}
              className={`tl-host-tree-row${isSelected ? ' active' : ''}`}
              style={{ paddingLeft: depth * 14 + 4 }}
              onClick={() => {
                tl.setHostForFile(activeAssetPath, host.fullTypeName);
                setHostPopoverOpen(false);
              }}
              onKeyDown={(e) => {
                if (e.key === 'Enter' || e.key === ' ') {
                  e.preventDefault();
                  tl.setHostForFile(activeAssetPath, host.fullTypeName);
                  setHostPopoverOpen(false);
                }
              }}
            >
              {hasChildren ? (
                <span
                  className="tl-host-tree-chev"
                  onClick={(e) => {
                    e.stopPropagation();
                    if (!hostQuery.trim()) {
                      setCollapsedHosts((prev) => ({ ...prev, [host.fullTypeName]: !prev[host.fullTypeName] }));
                    }
                  }}
                >
                  {isExpanded ? <ChevronDown size={11} /> : <ChevronRight size={11} />}
                </span>
              ) : (
                <span style={{ width: 16, flexShrink: 0 }} />
              )}
              <span className={`tl-host-tree-name${host.isAbstract ? ' tl-host-tree-abstract' : ''}`}>
                {host.typeName}
              </span>
              <Badge size="xs" variant="light" color={isSelected ? 'indigo' : 'gray'} style={{ flexShrink: 0 }}>
                {host.slots.length}
              </Badge>
              {isSelected && <Check size={12} color="var(--accent)" style={{ flexShrink: 0 }} />}
            </div>
          </Tooltip>
          {hasChildren && isExpanded && renderHostTreeNodes(children, depth + 1)}
        </Fragment>
      );
    })
  );

  return (
    <div className="tl-seq">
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

        <Group gap={3} wrap="nowrap" style={{ flexShrink: 0 }}>
          <NumberInput
            w={54}
            min={0}
            step={0.01}
            decimalScale={2}
            hideControls
            value={Number(tl.currentTime.toFixed(2))}
            styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums', paddingLeft: 5, paddingRight: 5 } }}
            onChange={(val) => {
              if (val === '' || val === '-' || val === '.') return;
              const n = typeof val === 'number' ? val : Number(val);
              if (Number.isFinite(n)) {
                tl.setPlaying(false);
                tl.setCurrentTime(roundTime(n));
              }
            }}
            aria-label="当前时间"
          />
          <Text size="xs" ff="monospace" c="dimmed" style={{ whiteSpace: 'nowrap', fontSize: 11 }}>
            /{effectiveDuration.toFixed(2)}s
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
          <Tooltip label="磁吸对齐（网格 + 边缘吸附，拖动时按住 Alt 临时关闭）">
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
          <Tooltip label="吸附网格步长">
            <Select
              w={86}
              disabled={!tl.snapEnabled}
              allowDeselect={false}
              withCheckIcon={false}
              rightSectionWidth={18}
              data={SNAP_OPTIONS.map((o) => ({ value: o.value, label: o.label }))}
              value={snapStepToOptionValue(tl.snapStep)}
              styles={{ input: { fontFamily: 'var(--font-mono)', paddingLeft: 6, paddingRight: 18 } }}
              comboboxProps={{ width: 108, zIndex: 1350, shadow: 'sm' }}
              onChange={(val) => {
                const found = SNAP_OPTIONS.find((o) => o.value === val);
                if (found) tl.setSnapStep(found.step);
              }}
              aria-label="吸附步长"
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

        {isLive && liveLink.syncTimelineEnabled && (
          <Badge variant="light" color="indigo" radius="xl" style={{ flexShrink: 0 }}>
            Live Sync
          </Badge>
        )}

        <Popover
          opened={hostPopoverOpen}
          onChange={(open) => {
            setHostPopoverOpen(open);
            if (open) setHostQuery('');
          }}
          position="bottom-end"
          offset={4}
          width={300}
          withinPortal
          zIndex={1380}
          shadow="md"
          trapFocus
          closeOnEscape
          closeOnClickOutside
        >
          <Popover.Target>
            <Tooltip
              label={activeHost ? (
                <div className="tl-host-tooltip">
                  <div className="tl-host-tooltip-fqn">当前宿主：{activeHost.fullTypeName}</div>
                  {activeHost.summary && <div className="tl-host-tooltip-summary">{activeHost.summary}</div>}
                </div>
              ) : '选择时间轴宿主上下文（仅本地编辑辅助，不写入 .timeline 文件）'}
              multiline
              styles={{ tooltip: { maxWidth: 'calc(100vw - 24px)' } }}
              disabled={hostPopoverOpen}
            >
              <Button
                variant={activeHost ? 'light' : 'default'}
                color={activeHost ? 'indigo' : undefined}
                px={6}
                style={{ flexShrink: 0, maxWidth: 210 }}
                leftSection={<Box size={11} />}
                rightSection={<ChevronDown size={11} />}
                onClick={(e) => {
                  e.stopPropagation();
                  setHostPopoverOpen((prev) => {
                    const next = !prev;
                    if (next) setHostQuery('');
                    return next;
                  });
                }}
              >
                <span style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', display: 'inline-block', maxWidth: 152 }}>
                  宿主: {activeHost ? activeHost.typeName : '不限'}
                </span>
              </Button>
            </Tooltip>
          </Popover.Target>
          <Popover.Dropdown
            p={8}
            onPointerDown={(e) => e.stopPropagation()}
            onClick={(e) => e.stopPropagation()}
            onContextMenu={(e) => e.preventDefault()}
          >
            <Stack gap={6}>
              <TextInput
                size="xs"
                data-autofocus
                placeholder="搜索宿主类名..."
                value={hostQuery}
                onChange={(e) => setHostQuery(e.currentTarget.value)}
                leftSection={<Search size={12} color="var(--text-dim)" />}
                leftSectionWidth={26}
                rightSection={hostQuery ? (
                  <ActionIcon variant="subtle" color="gray" w={18} h={18} onClick={() => setHostQuery('')} aria-label="清除宿主搜索">
                    <X size={11} />
                  </ActionIcon>
                ) : null}
                rightSectionWidth={22}
              />

              <ScrollArea.Autosize mah={280} type="auto" offsetScrollbars>
                <Stack gap={2} pr={2}>
                  <button
                    type="button"
                    className={`tl-host-tree-row${activeHost === null ? ' active' : ''}`}
                    onClick={() => {
                      tl.setHostForFile(activeAssetPath, null);
                      setHostPopoverOpen(false);
                    }}
                  >
                    <span className="tl-host-tree-name">不限宿主（全部目标）</span>
                    {activeHost === null && <Check size={12} color="var(--accent)" style={{ flexShrink: 0 }} />}
                  </button>

                  <Divider my={2} />

                  {allHosts.length === 0 ? (
                    <Text size="xs" c="dimmed" ta="center" py={12}>
                      暂无已标注 [TimelineProvidesSlot] 的宿主类
                    </Text>
                  ) : filteredHostTree.length === 0 ? (
                    <Text size="xs" c="dimmed" ta="center" py={12}>
                      无匹配「{hostQuery}」的宿主类
                    </Text>
                  ) : (
                    renderHostTreeNodes(filteredHostTree, 0)
                  )}
                </Stack>
              </ScrollArea.Autosize>
            </Stack>
          </Popover.Dropdown>
        </Popover>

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
          style={{ width: HEADER_W, height: RULER_H }}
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
          {renderAddSlotMenu(
            <Button
              variant="filled"
              color="indigo"
              h={22}
              px={7}
              leftSection={<Plus size={11} />}
            >
              槽位
            </Button>,
          )}
        </div>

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
              title={`拖动调整时间轴时长 (当前 ${effectiveDuration.toFixed(2)}s · ${Math.round(effectiveDuration * TIMELINE_FPS)}f)`}
              onPointerDown={startDurationDrag}
            />

            {draftDuration !== null && (
              <div
                className="anim-duration-hud"
                style={{ left: Math.max(8, Math.min(rulerWidth - 110, timeToX(effectiveDuration) + 10)) }}
              >
                {effectiveDuration.toFixed(2)}s ({Math.round(effectiveDuration * TIMELINE_FPS)}f)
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
      <div className="tl-scroll-body" onScroll={() => { if (ctxMenu) setCtxMenu(null); }}>
        {slots.length === 0 ? (
          <div className="panel-empty" style={{ minHeight: 140 }}>
            <Text size="xs" c="dimmed">暂无对象槽位，新增槽位后即可添加属性 / 动画 / 事件 / 窗口轨道</Text>
            {renderAddSlotMenu(
              <Button variant="filled" color="indigo" leftSection={<Plus size={12} />}>
                新增槽位
              </Button>,
            )}
          </div>
        ) : (
          <div className="tl-scroll-inner" onPointerDownCapture={(e) => blurActiveEditable(e.target)}>
            {/* Left Column: Slot & Track Header Rows */}
            <div
              className="tl-left-col"
              style={{ width: HEADER_W }}
              onClick={(e) => { if (e.target === e.currentTarget) tl.setSelection({ kind: 'timeline' }); }}
            >
              {slots.map((slot, slotIdx) => {
                const collapsed = Boolean(tl.collapsedSlots[slot.slotId]);
                const isSlotSel = sel.kind === 'slot' && sel.slotIdx === slotIdx;
                const liveInfo = slotSchemas[slotIdx];
                const hostBinding = getSlotHostBindingStatus(slot, activeHost);
                const cleanTargetType = (slot.targetType ?? '').trim();
                const matchedTargetFullType = cleanTargetType && editorSchema
                  ? (
                    editorSchema.targets.find((t) => t.key === cleanTargetType || t.fullTypeName === cleanTargetType || t.typeName === cleanTargetType)?.fullTypeName
                    ?? editorSchema.properties.find((p) => p.fullTypeName === cleanTargetType || p.typeName === cleanTargetType)?.fullTypeName
                    ?? null
                  )
                  : null;
                const animationTrackBlocked = Boolean(matchedTargetFullType && matchedTargetFullType !== ANIMATION_RUNTIME_FULL_TYPE);

                return (
                  <Fragment key={`${slot.slotId}-${slotIdx}`}>
                    <div
                      className={`tl-hdr-slot${isSlotSel ? ' active' : ''}`}
                      style={{ height: ROW_H }}
                      onClick={() => tl.setSelection({ kind: 'slot', slotIdx })}
                      onDoubleClick={() => setRenamingSlot({ idx: slotIdx, value: slot.slotId })}
                    >
                      <ActionIcon
                        variant="subtle"
                        color="gray"
                        w={18}
                        h={18}
                        style={{ flexShrink: 0 }}
                        onClick={(e) => { e.stopPropagation(); tl.toggleSlotCollapsed(slot.slotId); }}
                        onDoubleClick={(e) => e.stopPropagation()}
                        aria-label={collapsed ? '展开槽位' : '折叠槽位'}
                      >
                        {collapsed ? <ChevronRight size={12} /> : <ChevronDown size={12} />}
                      </ActionIcon>
                      <Layers size={12} color="var(--cyan)" style={{ flexShrink: 0 }} />

                      {renamingSlot?.idx === slotIdx ? (
                        <Group
                          gap={2}
                          wrap="nowrap"
                          style={{ flex: 1, minWidth: 0 }}
                          onClick={(e) => e.stopPropagation()}
                          onDoubleClick={(e) => e.stopPropagation()}
                        >
                          <TextInput
                            style={{ flex: 1, minWidth: 0 }}
                            styles={{ input: { height: 22, minHeight: 22, fontFamily: 'var(--font-mono)', paddingLeft: 5, paddingRight: 5 } }}
                            autoFocus
                            value={renamingSlot.value}
                            onChange={(e) => setRenamingSlot({ idx: slotIdx, value: e.currentTarget.value })}
                            onKeyDown={(e) => {
                              if (e.key === 'Enter') commitRenameSlot();
                              if (e.key === 'Escape') setRenamingSlot(null);
                            }}
                          />
                          <ActionIcon variant="subtle" color="indigo" w={19} h={19} onClick={commitRenameSlot} aria-label="确认重命名">
                            <Check size={12} />
                          </ActionIcon>
                          <ActionIcon variant="subtle" color="gray" w={19} h={19} onClick={() => setRenamingSlot(null)} aria-label="取消重命名">
                            <X size={12} />
                          </ActionIcon>
                        </Group>
                      ) : (
                        <>
                          <span className="tree-label" title={`${slot.slotId}（双击重命名）`}>
                            {slot.slotId}
                          </span>
                          {isLive && liveInfo?.targetId && (
                            <Tooltip label={`Live Link: ${liveInfo.targetId}`}>
                              <span style={{ width: 6, height: 6, borderRadius: '50%', background: 'var(--teal)', flexShrink: 0 }} />
                            </Tooltip>
                          )}
                          {activeHost && (hostBinding.kind === 'unbound' || hostBinding.kind === 'slot-id-mismatch') && (
                            <Tooltip
                              label={
                                hostBinding.kind === 'slot-id-mismatch'
                                  ? `槽位 ID "${slot.slotId}" 与宿主 ${activeHost.typeName} 声明不一致（期望：${hostBinding.expectedSlotIds.join(', ')}）`
                                  : (cleanTargetType
                                    ? `宿主 ${activeHost.typeName} 未绑定目标类型 "${cleanTargetType}"`
                                    : `宿主 ${activeHost.typeName} 未绑定当前未指定 targetType 的槽位`)
                              }
                              multiline
                              maw={260}
                            >
                              <span style={{ display: 'inline-flex', alignItems: 'center', color: '#E6A100', flexShrink: 0 }}>
                                <AlertTriangle size={12} />
                              </span>
                            </Tooltip>
                          )}
                          {/*
                           * Group stops click/dblclick bubbling to the slot row while keeping ActionIcon free of
                           * an own onClick prop so Mantine Tooltip does not overwrite Menu.Target's toggleDropdown.
                           */}
                          <Group
                            gap={1}
                            wrap="nowrap"
                            style={{ flexShrink: 0 }}
                            onClick={(e) => e.stopPropagation()}
                            onDoubleClick={(e) => e.stopPropagation()}
                          >
                            <Menu
                              opened={addMenuSlotIdx === slotIdx}
                              onChange={(open) => setAddMenuSlotIdx(open ? slotIdx : null)}
                              position="bottom-end"
                              offset={2}
                              width={206}
                              withinPortal
                              zIndex={1350}
                            >
                              <Menu.Target>
                                <Tooltip label="新增轨道">
                                  <ActionIcon variant="subtle" color="indigo" w={20} h={20} aria-label="新增轨道">
                                    <Plus size={12} />
                                  </ActionIcon>
                                </Tooltip>
                              </Menu.Target>
                              <Menu.Dropdown>
                                <Menu.Label>向 {slot.slotId} 新增轨道</Menu.Label>
                                <Menu.Item
                                  leftSection={<span className="tl-badge" style={{ background: `${TRACK_META.property.color}1F`, color: TRACK_META.property.color }}>P</span>}
                                  onClick={() => {
                                    setAddMenuSlotIdx(null);
                                    setPropModalSlotIdx(slotIdx);
                                  }}
                                >
                                  属性轨 (Property)
                                </Menu.Item>
                                <Tooltip
                                  label="仅 AnimationRuntime 槽位（如 player_anim / item_anim）支持动画轨"
                                  disabled={!animationTrackBlocked}
                                  position="right"
                                  withArrow
                                >
                                  <div>
                                    <Menu.Item
                                      disabled={animationTrackBlocked}
                                      leftSection={<span className="tl-badge" style={{ background: `${TRACK_META.animation.color}1F`, color: TRACK_META.animation.color }}>A</span>}
                                      onClick={() => { if (!animationTrackBlocked) handleAddSingleTrack(slotIdx, 'animation'); }}
                                    >
                                      动画片段轨 (Animation)
                                    </Menu.Item>
                                  </div>
                                </Tooltip>
                                <Menu.Item
                                  leftSection={<span className="tl-badge" style={{ background: `${TRACK_META.event.color}1F`, color: TRACK_META.event.color }}>E</span>}
                                  onClick={() => handleAddSingleTrack(slotIdx, 'event')}
                                >
                                  事件轨 (Event)
                                </Menu.Item>
                                <Menu.Item
                                  leftSection={<span className="tl-badge" style={{ background: `${TRACK_META.window.color}1F`, color: TRACK_META.window.color }}>W</span>}
                                  onClick={() => handleAddSingleTrack(slotIdx, 'window')}
                                >
                                  窗口轨 (Window)
                                </Menu.Item>
                              </Menu.Dropdown>
                            </Menu>

                            <Tooltip label="重命名槽位">
                              <ActionIcon
                                variant="subtle"
                                color="gray"
                                w={20}
                                h={20}
                                className="tl-row-hover-btn"
                                onClick={() => setRenamingSlot({ idx: slotIdx, value: slot.slotId })}
                                aria-label="重命名槽位"
                              >
                                <Pencil size={11} />
                              </ActionIcon>
                            </Tooltip>
                            <Tooltip label="删除槽位">
                              <ActionIcon
                                variant="subtle"
                                color="red"
                                w={20}
                                h={20}
                                className="tl-row-hover-btn"
                                onClick={() => handleDeleteSlot(slotIdx)}
                                aria-label="删除槽位"
                              >
                                <Trash2 size={11} />
                              </ActionIcon>
                            </Tooltip>
                          </Group>
                        </>
                      )}
                    </div>

                    {!collapsed && (slot.tracks ?? []).map((track, trackIdx) => {
                      const meta = TRACK_META[track.kind];
                      const isTrSel = 'slotIdx' in sel && sel.slotIdx === slotIdx && 'trackIdx' in sel && sel.trackIdx === trackIdx;
                      const isAlt = headerTrackOrdinal % 2 === 1;
                      headerTrackOrdinal++;
                      const label = track.name || (track.kind === 'property' ? track.property : meta.label);
                      const expandedClips = getExpandedInlineClipsForTrack(slotIdx, trackIdx, track);

                      return (
                        <Fragment key={`${track.kind}-${trackIdx}`}>
                          <div
                            className={`tl-hdr-track${isAlt ? ' alt' : ''}${isTrSel ? ' active' : ''}${track.muted ? ' muted' : ''}`}
                            style={{ height: ROW_H }}
                            onClick={() => tl.setSelection({ kind: 'track', slotIdx, trackIdx })}
                            title={`${meta.label}: ${label}`}
                          >
                            <span className="tl-badge" style={{ background: `${meta.color}1F`, color: meta.color }}>
                              {meta.badge}
                            </span>
                            {renamingTrack?.slotIdx === slotIdx && renamingTrack.trackIdx === trackIdx ? (
                              <input
                                type="text"
                                autoFocus
                                value={renamingTrack.value}
                                placeholder={track.kind === 'property' ? track.property : meta.label}
                                style={{
                                  flex: 1, minWidth: 0, height: 22, padding: '0 5px', fontSize: 11.5,
                                  border: '1px solid var(--accent)', borderRadius: 3, background: '#FFFFFF',
                                  color: 'var(--text)', fontFamily: 'inherit', outline: 'none',
                                }}
                                onFocus={(e) => e.currentTarget.select()}
                                onClick={(e) => e.stopPropagation()}
                                onDoubleClick={(e) => e.stopPropagation()}
                                onChange={(e) => setRenamingTrack({ slotIdx, trackIdx, value: e.currentTarget.value })}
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
                                  startRenameTrack(slotIdx, trackIdx, track.name ?? '');
                                }}
                              >
                                {label}
                              </span>
                            )}
                            <Group gap={1} wrap="nowrap" style={{ flexShrink: 0 }} onClick={(e) => e.stopPropagation()}>
                              <Tooltip label={track.muted ? '启用轨道' : '禁用轨道'}>
                                <ActionIcon
                                  variant={track.muted ? 'light' : 'subtle'}
                                  color={track.muted ? 'red' : 'gray'}
                                  w={20}
                                  h={20}
                                  onClick={() => mutateTrack(slotIdx, trackIdx, (tr) => ({ ...tr, muted: !tr.muted }))}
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
                                  onClick={() => handleDeleteTrack(slotIdx, trackIdx)}
                                  aria-label="删除轨道"
                                >
                                  <Trash2 size={11} />
                                </ActionIcon>
                              </Tooltip>
                            </Group>
                          </div>

                          {expandedClips.map((info) => {
                            const clipSelectedKeys = sel.kind === 'inlineAnimKeys'
                              && sel.slotIdx === info.slotIdx
                              && sel.trackIdx === info.trackIdx
                              && sel.itemIdx === info.itemIdx
                              ? sel.selectedKeys
                              : [];
                            const animTracks = info.animDoc?.tracks ?? [];

                            return (
                              <Fragment key={`inline-hdr-${info.clipKey}`}>
                                <div
                                  className="tl-hdr-inline-head"
                                  style={{ height: INLINE_HEADER_H }}
                                  onClick={() => tl.setSelection({ kind: 'animationClip', slotIdx: info.slotIdx, trackIdx: info.trackIdx, itemIdx: info.itemIdx })}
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
                                    <Tooltip label="添加动画属性轨道">
                                      <ActionIcon
                                        variant="subtle"
                                        color="teal"
                                        w={18}
                                        h={18}
                                        disabled={!info.animDoc}
                                        onClick={() => setInlineAddTrackTarget({
                                          slotIdx: info.slotIdx, trackIdx: info.trackIdx, itemIdx: info.itemIdx, animPath: info.animPath,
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

                                {animTracks.map((animTrack, animTrackIdx) => {
                                  const curveKey = makeInlineCurveKey(info.clipKey, animTrack.property);
                                  const curveExpanded = Boolean(tl.expandedInlineCurves[curveKey]);
                                  const isInlineTrackSel = (
                                    sel.kind === 'inlineAnimTrack'
                                    && sel.slotIdx === info.slotIdx
                                    && sel.trackIdx === info.trackIdx
                                    && sel.itemIdx === info.itemIdx
                                    && sel.animTrackIdx === animTrackIdx
                                  ) || clipSelectedKeys.some((r) => r.trackIndex === animTrackIdx);
                                  const activeCh = Number(tl.inlineActiveChannels[curveKey] ?? '0') || 0;

                                  return (
                                    <Fragment key={`inline-tr-hdr-${info.clipKey}-${animTrack.property}-${animTrackIdx}`}>
                                      <div
                                        className={`tl-hdr-inline-track${isInlineTrackSel ? ' active' : ''}${track.muted ? ' muted' : ''}`}
                                        style={{ height: INLINE_ROW_H }}
                                        onClick={(e) => {
                                          blurActiveEditable(e.target);
                                          tl.setSelection({
                                            kind: 'inlineAnimTrack',
                                            slotIdx: info.slotIdx,
                                            trackIdx: info.trackIdx,
                                            itemIdx: info.itemIdx,
                                            animPath: info.animPath,
                                            animTrackIdx,
                                          });
                                        }}
                                        onDoubleClick={() => tl.toggleInlineCurveExpanded(curveKey)}
                                        title={`${animTrack.property} (${animTrack.type}) · ${animTrack.curve?.keys?.length ?? 0} 帧 · 双击展开曲线`}
                                      >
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

                                      {curveExpanded && (
                                        <InlineCurveHeader
                                          clipKey={info.clipKey}
                                          track={animTrack}
                                          trackIndex={animTrackIdx}
                                          currentTime={tl.currentTime}
                                          activeChannel={activeCh}
                                          selectedKeys={clipSelectedKeys}
                                          dimmed={Boolean(track.muted)}
                                          timeTransform={info.timeTransform}
                                          onMutateDoc={(updater, opts) => mutateInlineAnimDoc(info.animPath, updater, opts)}
                                          onSelectChannel={(ch) => {
                                            tl.setInlineActiveChannel(curveKey, String(ch));
                                            setInlineCustomYRanges((prev) => ({ ...prev, [curveKey]: null }));
                                          }}
                                          onFitY={() => setInlineCustomYRanges((prev) => ({ ...prev, [curveKey]: null }))}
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
                    })}
                  </Fragment>
                );
              })}
            </div>

            {/* Right Column: Shared 60fps Grid + Slot/Track Lanes */}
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
                title={`总时长 ${effectiveDuration.toFixed(2)}s`}
              />

              {/* Live Magnet Snap Guide Line */}
              {snapGuide !== null && (
                <div className="tl-snap-guide" style={{ left: timeToX(snapGuide) }} />
              )}

              {/* Rows matching left column 1-to-1 */}
              {slots.map((slot, slotIdx) => {
                const collapsed = Boolean(tl.collapsedSlots[slot.slotId]);
                const isSlotSel = sel.kind === 'slot' && sel.slotIdx === slotIdx;

                return (
                  <Fragment key={`${slot.slotId}-${slotIdx}`}>
                    <div
                      className={`tl-lane-slot${isSlotSel ? ' active' : ''}`}
                      style={{ height: ROW_H }}
                      onClick={() => tl.setSelection({ kind: 'slot', slotIdx })}
                    />

                    {!collapsed && (slot.tracks ?? []).map((track, trackIdx) => {
                      const isTrSel = 'slotIdx' in sel && sel.slotIdx === slotIdx && 'trackIdx' in sel && sel.trackIdx === trackIdx;
                      const isAlt = laneTrackOrdinal % 2 === 1;
                      laneTrackOrdinal++;
                      const expandedClips = getExpandedInlineClipsForTrack(slotIdx, trackIdx, track);

                      return (
                        <Fragment key={`${track.kind}-${trackIdx}`}>
                          <div
                            className={`tl-lane-track${isAlt ? ' alt' : ''}${isTrSel ? ' active' : ''}${track.muted ? ' muted' : ''}`}
                            style={{ height: ROW_H }}
                            onClick={() => tl.setSelection({ kind: 'track', slotIdx, trackIdx })}
                            onDoubleClick={(e) => onTrackDoubleClick(e, slotIdx, trackIdx, track)}
                            onPointerDown={(e) => {
                              if (e.button !== 2) return;
                              const clickTime = clientXToLaneTime(e.clientX, e.currentTarget);
                              startRightPanOrContextMenu(e, { kind: 'track', slotIdx, trackIdx, clickTime });
                            }}
                          >
                            {track.kind === 'property' && (track.clips?.items ?? []).map((clip: PropertyClipData, itemIdx) => {
                              const origStart = Math.max(0, clip.start || 0);
                              const origEnd = roundTime(origStart + Math.max(0.05, clip.duration || 0.05));
                              const { start, end, dragging } = resolvePreview('propertyClip', slotIdx, trackIdx, itemIdx, origStart, origEnd);
                              const dur = Math.max(0.05, end - start);
                              const selected = sel.kind === 'propertyClip' && sel.slotIdx === slotIdx && sel.trackIdx === trackIdx && sel.itemIdx === itemIdx;
                              const isAdd = clip.blend === 'Additive';
                              const itemRef = { kind: 'propertyClip' as const, slotIdx, trackIdx, itemIdx, start: origStart, end: origEnd };

                              return (
                                <div
                                  key={itemIdx}
                                  className={`tl-clip-wrap${selected ? ' selected' : ''}${dragging ? ' dragging' : ''}`}
                                  style={{ left: timeToX(start), width: Math.max(8, dur * tl.pxPerSec) }}
                                  onClick={(e) => e.stopPropagation()}
                                  onDoubleClick={(e) => e.stopPropagation()}
                                  onPointerDown={(e) => {
                                    if (e.button === 2) {
                                      startRightPanOrContextMenu(e, { kind: 'item', itemKind: 'propertyClip', slotIdx, trackIdx, itemIdx, itemRef: clip });
                                      return;
                                    }
                                    startItemDrag(e, itemRef, 'move');
                                  }}
                                >
                                  <div
                                    className={`tl-action-card tl-action-prop${isAdd ? ' additive' : ''}${selected ? ' selected' : ''}`}
                                    title={`${clip.blend} [${start.toFixed(2)}s - ${(start + dur).toFixed(2)}s]`}
                                  >
                                    <EnvelopeOverlay env={ensureEnvelope(clip.envelope)} duration={dur} />
                                    <span className="tl-action-tag">{isAdd ? 'ADD' : 'OVR'}</span>
                                    <span className="tl-action-title input-mono" style={{ fontSize: 10 }}>
                                      {start.toFixed(2)}–{(start + dur).toFixed(2)}s
                                    </span>
                                  </div>
                                  <div className="tl-clip-handle left" onPointerDown={(e) => startItemDrag(e, itemRef, 'resize-left')} />
                                  <div className="tl-clip-handle right" onPointerDown={(e) => startItemDrag(e, itemRef, 'resize-right')} />
                                </div>
                              );
                            })}

                            {track.kind === 'animation' && (track.clips ?? []).map((clip: TimelineAnimationClipData, itemIdx) => {
                              const canonicalClip = toCanonicalAssetPath(clip.clip);
                              const clipKey = makeInlineClipKey(slotIdx, trackIdx, itemIdx);
                              const isClipExpanded = Boolean(tl.expandedInlineClips[clipKey]);
                              const origStart = Math.max(0, clip.start || 0);
                              const visualDur = Math.max(0.05, clip.duration > 0 ? clip.duration : (tl.animDurations[canonicalClip] ?? 0.5));
                              const origEnd = roundTime(origStart + visualDur);
                              const { start, end, dragging } = resolvePreview('animationClip', slotIdx, trackIdx, itemIdx, origStart, origEnd);
                              const dur = Math.max(0.05, end - start);
                              const selected = sel.kind === 'animationClip' && sel.slotIdx === slotIdx && sel.trackIdx === trackIdx && sel.itemIdx === itemIdx;
                              const rawEnv = ensureEnvelope(clip.envelope);
                              const env: BlendEnvelopeData = (rawEnv.easeIn > 0 || rawEnv.easeOut > 0)
                                ? rawEnv
                                : { ...rawEnv, easeIn: track.fadeIn || 0, easeOut: track.fadeOut || 0 };
                              const label = canonicalClip ? basenameOf(canonicalClip) : '未选择 .anim';
                              const itemRef = { kind: 'animationClip' as const, slotIdx, trackIdx, itemIdx, start: origStart, end: origEnd };

                              return (
                                <div
                                  key={itemIdx}
                                  className={`tl-clip-wrap${selected ? ' selected' : ''}${dragging ? ' dragging' : ''}`}
                                  style={{ left: timeToX(start), width: Math.max(8, dur * tl.pxPerSec) }}
                                  onClick={(e) => e.stopPropagation()}
                                  onDoubleClick={(e) => e.stopPropagation()}
                                  onPointerDown={(e) => {
                                    if (e.button === 2) {
                                      startRightPanOrContextMenu(e, { kind: 'item', itemKind: 'animationClip', slotIdx, trackIdx, itemIdx, itemRef: clip });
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
                                          handleToggleInlineClip(slotIdx, trackIdx, itemIdx, canonicalClip);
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
                              const origStart = Math.max(0, win.start || 0);
                              const origEnd = Math.max(origStart + 0.02, win.end || origStart + 0.02);
                              const { start, end, dragging } = resolvePreview('window', slotIdx, trackIdx, itemIdx, origStart, origEnd);
                              const dur = Math.max(0.02, end - start);
                              const selected = sel.kind === 'window' && sel.slotIdx === slotIdx && sel.trackIdx === trackIdx && sel.itemIdx === itemIdx;
                              const label = String(win.$type ?? win.type ?? 'Window');
                              const itemRef = { kind: 'window' as const, slotIdx, trackIdx, itemIdx, start: origStart, end: origEnd };

                              return (
                                <div
                                  key={itemIdx}
                                  className={`tl-clip-wrap${selected ? ' selected' : ''}${dragging ? ' dragging' : ''}`}
                                  style={{ left: timeToX(start), width: Math.max(8, dur * tl.pxPerSec) }}
                                  onClick={(e) => e.stopPropagation()}
                                  onDoubleClick={(e) => e.stopPropagation()}
                                  onPointerDown={(e) => {
                                    if (e.button === 2) {
                                      startRightPanOrContextMenu(e, { kind: 'item', itemKind: 'window', slotIdx, trackIdx, itemIdx, itemRef: win });
                                      return;
                                    }
                                    startItemDrag(e, itemRef, 'move');
                                  }}
                                >
                                  <div
                                    className={`tl-action-win${selected ? ' selected' : ''}`}
                                    title={`${label} [${start.toFixed(2)}s - ${end.toFixed(2)}s]`}
                                  >
                                    <span className="tl-action-title">{label}</span>
                                  </div>
                                  <div className="tl-clip-handle left" onPointerDown={(e) => startItemDrag(e, itemRef, 'resize-left')} />
                                  <div className="tl-clip-handle right" onPointerDown={(e) => startItemDrag(e, itemRef, 'resize-right')} />
                                </div>
                              );
                            })}

                            {track.kind === 'event' && (track.events ?? []).map((ev: TimelineEventNodeData, itemIdx) => {
                              const origT = Math.max(0, ev.t || 0);
                              const { start: t, dragging } = resolvePreview('event', slotIdx, trackIdx, itemIdx, origT, origT);
                              const selected = sel.kind === 'event' && sel.slotIdx === slotIdx && sel.trackIdx === trackIdx && sel.itemIdx === itemIdx;
                              const label = String(ev.$type ?? ev.type ?? 'Event');
                              const itemRef = { kind: 'event' as const, slotIdx, trackIdx, itemIdx, start: origT, end: origT };

                              return (
                                <div
                                  key={itemIdx}
                                  className={`tl-event-wrap${selected ? ' selected' : ''}${dragging ? ' dragging' : ''}`}
                                  style={{ left: timeToX(t) }}
                                  title={`${label} @ ${t.toFixed(3)}s`}
                                  onClick={(e) => e.stopPropagation()}
                                  onDoubleClick={(e) => e.stopPropagation()}
                                  onPointerDown={(e) => {
                                    if (e.button === 2) {
                                      startRightPanOrContextMenu(e, { kind: 'item', itemKind: 'event', slotIdx, trackIdx, itemIdx, itemRef: ev });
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

                          {expandedClips.map((info) => {
                            const clipSelectedKeys = sel.kind === 'inlineAnimKeys'
                              && sel.slotIdx === info.slotIdx
                              && sel.trackIdx === info.trackIdx
                              && sel.itemIdx === info.itemIdx
                              ? sel.selectedKeys
                              : [];
                            const animTracks = info.animDoc?.tracks ?? [];
                            const windowLeft = timeToX(info.activeStart);
                            const windowWidth = Math.max(4, info.activeDur * tl.pxPerSec);
                            const isZeroSpeed = Math.abs(info.timeTransform.speedScale) <= 1e-6;
                            const hasNonDefaultTiming = Math.abs(info.timeTransform.speedScale - 1) > 1e-4 || Math.abs(info.clip.clipIn || 0) > 1e-4;

                            return (
                              <Fragment key={`inline-lane-${info.clipKey}`}>
                                <div
                                  className="tl-lane-inline-head"
                                  style={{ height: INLINE_HEADER_H }}
                                  onClick={() => tl.setSelection({ kind: 'animationClip', slotIdx: info.slotIdx, trackIdx: info.trackIdx, itemIdx: info.itemIdx })}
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
                                          : `speed=${info.timeTransform.speedScale}x${info.clip.clipIn ? ` · in=${info.clip.clipIn}s` : ''}`}
                                      </Badge>
                                    )}
                                    {!info.entry && (
                                      <Text size="xs" c="dimmed" truncate>正在加载 {basenameOf(info.animPath)}...</Text>
                                    )}
                                    {info.loadError && (
                                      <Text size="xs" c="red.7" truncate>加载失败：{info.loadError}</Text>
                                    )}
                                    {info.animDoc && animTracks.length === 0 && (
                                      <Text size="xs" c="dimmed" truncate>暂无属性轨道，点击左侧 + 添加轨道</Text>
                                    )}
                                  </Group>
                                </div>

                                {animTracks.map((animTrack, animTrackIdx) => {
                                  const curveKey = makeInlineCurveKey(info.clipKey, animTrack.property);
                                  const curveExpanded = Boolean(tl.expandedInlineCurves[curveKey]);
                                  const isInlineTrackSel = (
                                    sel.kind === 'inlineAnimTrack'
                                    && sel.slotIdx === info.slotIdx
                                    && sel.trackIdx === info.trackIdx
                                    && sel.itemIdx === info.itemIdx
                                    && sel.animTrackIdx === animTrackIdx
                                  ) || clipSelectedKeys.some((r) => r.trackIndex === animTrackIdx);
                                  const activeCh = Number(tl.inlineActiveChannels[curveKey] ?? '0') || 0;

                                  return (
                                    <Fragment key={`inline-tr-lane-${info.clipKey}-${animTrack.property}-${animTrackIdx}`}>
                                      <div
                                        className={`tl-lane-inline-track${isInlineTrackSel ? ' active' : ''}${track.muted ? ' muted' : ''}`}
                                        style={{ height: INLINE_ROW_H }}
                                        onClick={(e) => {
                                          blurActiveEditable(e.target);
                                          tl.setSelection({
                                            kind: 'inlineAnimTrack',
                                            slotIdx: info.slotIdx,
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
                                          const displayT = info.timeTransform.toDisplayTime(k.t);
                                          if (!Number.isFinite(displayT)) return null;
                                          const inside = isDisplayTimeInsideClip(displayT, info.clip, info.effectiveAnimDur);
                                          const ref: KeyRef = { trackIndex: animTrackIdx, keyIndex: ki };
                                          const isKeySel = clipSelectedKeys.some((r) => r.trackIndex === animTrackIdx && r.keyIndex === ki);
                                          return (
                                            <div
                                              key={ki}
                                              className={`anim-key-diamond${inside ? '' : ' tl-inline-key-outside'}`}
                                              data-dragging={isKeySel && draggingInlineKey ? 'true' : undefined}
                                              title={`${animTrack.property} @ ${k.t.toFixed(3)}s (时间轴 ${displayT.toFixed(3)}s · ${toUiInterpMode(k)})${inside ? '' : ' · 有效播放区间外'}`}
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
                                                    slotIdx: info.slotIdx,
                                                    trackIdx: info.trackIdx,
                                                    itemIdx: info.itemIdx,
                                                    animPath: info.animPath,
                                                    selectedKeys: nextKeys,
                                                  });
                                                  startInlineKeyDrag(e, info, nextKeys, ref);
                                                } else {
                                                  tl.setSelection({
                                                    kind: 'inlineAnimTrack',
                                                    slotIdx: info.slotIdx,
                                                    trackIdx: info.trackIdx,
                                                    itemIdx: info.itemIdx,
                                                    animPath: info.animPath,
                                                    animTrackIdx,
                                                  });
                                                }
                                              }}
                                              style={{
                                                left: timeToX(displayT) - 4.5,
                                                top: INLINE_ROW_H / 2 - 4.5,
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
                                          customYRange={inlineCustomYRanges[curveKey] ?? null}
                                          selectedKeys={clipSelectedKeys}
                                          dimmed={Boolean(track.muted)}
                                          ownerTabKey={activeAssetPath ? canonicalDocKey(activeAssetPath) : undefined}
                                          timeTransform={info.timeTransform}
                                          onMutateDoc={(updater, opts) => mutateInlineAnimDoc(info.animPath, updater, opts)}
                                          onChangeCustomYRange={(range) => setInlineCustomYRanges((prev) => ({ ...prev, [curveKey]: range }))}
                                          onSelectTrack={(ti) => tl.setSelection({
                                            kind: 'inlineAnimTrack',
                                            slotIdx: info.slotIdx,
                                            trackIdx: info.trackIdx,
                                            itemIdx: info.itemIdx,
                                            animPath: info.animPath,
                                            animTrackIdx: ti,
                                          })}
                                          onSelectKeys={(keys) => {
                                            if (keys.length > 0) {
                                              tl.setSelection({
                                                kind: 'inlineAnimKeys',
                                                slotIdx: info.slotIdx,
                                                trackIdx: info.trackIdx,
                                                itemIdx: info.itemIdx,
                                                animPath: info.animPath,
                                                selectedKeys: keys,
                                              });
                                            } else {
                                              tl.setSelection({
                                                kind: 'inlineAnimTrack',
                                                slotIdx: info.slotIdx,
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
                    })}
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
              const animClipKey = target.itemKind === 'animationClip'
                ? makeInlineClipKey(target.slotIdx, target.trackIdx, target.itemIdx)
                : '';
              const isExpanded = animClipKey ? Boolean(tl.expandedInlineClips[animClipKey]) : false;

              return (
                <>
                  {animClipPath && (
                    <>
                      <Menu.Item
                        leftSection={isExpanded ? <ChevronUp size={12} /> : <ChevronDown size={12} />}
                        onClick={() => {
                          handleToggleInlineClip(target.slotIdx, target.trackIdx, target.itemIdx, animClipPath);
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
                      deleteTrackItem(target.itemKind, target.slotIdx, target.trackIdx, target.itemIdx, target.itemRef);
                      setCtxMenu(null);
                    }}
                  >
                    删除
                  </Menu.Item>
                </>
              );
            }

            const slot = slots[target.slotIdx];
            const track = slot?.tracks?.[target.trackIdx];
            if (!slot || !track) return null;

            const timeLabel = `${target.clickTime.toFixed(2)}s`;

            if (track.kind === 'property') {
              return (
                <>
                  <Menu.Label>属性轨 · {timeLabel}</Menu.Label>
                  <Menu.Item
                    leftSection={<Plus size={12} />}
                    onClick={() => {
                      addItemToTrack(target.slotIdx, target.trackIdx, track, target.clickTime, '', 'sequencer');
                      setCtxMenu(null);
                    }}
                  >
                    添加属性片段
                  </Menu.Item>
                </>
              );
            }

            if (track.kind === 'animation') {
              return (
                <>
                  <Menu.Label>动画轨 · {timeLabel}</Menu.Label>
                  <Menu.Item
                    leftSection={<Plus size={12} />}
                    onClick={() => {
                      addAnimationClip(target.slotIdx, target.trackIdx, target.clickTime, '');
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
                              addAnimationClip(target.slotIdx, target.trackIdx, target.clickTime, anim.path);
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

            const isEvent = track.kind === 'event';
            if (!editorSchema) {
              return (
                <>
                  <Menu.Label>{isEvent ? '事件轨' : '窗口轨'} · {timeLabel}</Menu.Label>
                  <Menu.Item disabled>
                    未检测到编译期 Schema，请先构建主 Mod
                  </Menu.Item>
                </>
              );
            }

            const defs = isEvent ? editorSchema.events : editorSchema.windows;
            if (defs.length === 0) {
              return (
                <>
                  <Menu.Label>{isEvent ? '事件轨' : '窗口轨'} · {timeLabel}</Menu.Label>
                  <Menu.Item disabled>
                    {isEvent ? 'Schema 已就绪，当前无已注册事件' : 'Schema 已就绪，当前无已注册窗口'}
                  </Menu.Item>
                </>
              );
            }

            const renderNodeMenuItem = (def: TimelinePolymorphicNodeSchema) => (
              <Menu.Item
                key={def.typeId}
                title={def.summary ? `${def.typeName} (${def.typeId}) — ${def.summary}` : `${def.typeName} (${def.typeId})`}
                onClick={() => {
                  insertPolymorphicNode(track.kind, target.slotIdx, target.trackIdx, target.clickTime, def);
                  setCtxMenu(null);
                }}
              >
                <div className="tl-ctx-item-stack">
                  <span className="tl-ctx-item-title">{def.typeName}</span>
                  <span className="tl-ctx-item-sub">{def.typeId}</span>
                </div>
              </Menu.Item>
            );

            const renderCategorizedNodeMenuItems = (items: readonly TimelinePolymorphicNodeSchema[]) => {
              const groups = groupNodesByCategory(items);
              if (groups.length <= 1) return items.map(renderNodeMenuItem);
              return groups.map((g, gIdx) => (
                <Fragment key={g.category}>
                  {gIdx > 0 && <Menu.Divider />}
                  <Menu.Label>{g.category}</Menu.Label>
                  {g.items.map(renderNodeMenuItem)}
                </Fragment>
              ));
            };

            const { compatible, others } = partitionCompatibleNodes(defs, slot.targetType);
            return (
              <>
                <Menu.Label>{isEvent ? '事件轨' : '窗口轨'} · {timeLabel}</Menu.Label>
                {compatible.length > 0 ? (
                  <div style={{ maxHeight: CTX_MENU_LIST_MAX_HEIGHT, overflowY: 'auto' }}>
                    {renderCategorizedNodeMenuItems(compatible)}
                  </div>
                ) : (
                  <Menu.Item disabled>
                    {isEvent ? '当前槽位无兼容事件' : '当前槽位无兼容窗口'}
                  </Menu.Item>
                )}
                {others.length > 0 && <Menu.Divider />}
                {others.length > 0 && (
                  <Menu.Sub
                    position="right-start"
                    offset={4}
                    closeDelay={120}
                    middlewares={{ flip: true, shift: { crossAxis: true, padding: 8 } }}
                  >
                    <Menu.Sub.Target>
                      <Menu.Sub.Item rightSection={<ChevronRight size={11} />}>
                        {isEvent ? '其他事件' : '其他窗口'}
                      </Menu.Sub.Item>
                    </Menu.Sub.Target>
                    <Menu.Sub.Dropdown
                      style={{ minWidth: 210, maxWidth: 320, maxHeight: CTX_MENU_LIST_MAX_HEIGHT, overflowY: 'auto' }}
                      onContextMenu={(e) => e.preventDefault()}
                    >
                      {renderCategorizedNodeMenuItems(others)}
                    </Menu.Sub.Dropdown>
                  </Menu.Sub>
                )}
              </>
            );
          })()}
          </Menu.Dropdown>
        </Menu>
      </Portal>

      <TimelineAddPropertyModal
        opened={propModalSlotIdx !== null && propModalSlot !== null}
        slot={propModalSlot}
        onClose={() => setPropModalSlotIdx(null)}
        onAddTracks={(items) => {
          if (propModalSlotIdx !== null) handleAddPropertyTracks(propModalSlotIdx, items);
        }}
      />

      <AnimationAddTrackModal
        opened={inlineAddTrackTarget !== null && inlineAddTargetDoc !== null}
        tracks={inlineAddTargetDoc?.tracks ?? []}
        skelData={null}
        onClose={() => setInlineAddTrackTarget(null)}
        onAddTracks={handleAddInlineAnimTracks}
      />

      <TimelineAddNodeModal owner="sequencer" />
    </div>
  );
}
