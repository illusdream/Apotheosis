import { useEffect, useRef, useState } from 'react';
import { assetsApi } from '../../api/rpcClient';
import { canonicalDocKey, useEditorStore, type DocumentLookupState, type SharedDocumentEntry } from '../../store/editorStore';
import type { AnimationClipData, AssetTreeNode, TimelineData, TimelineEditorSchema, TimelineInputData, TimelineTrackData } from '../../types/assets';
import type { LiveLinkTargetInfo, SetPreviewTimeParams } from '../../types/livelink';
import { frameToSec, quantizeAnimationClipTimes, quantizeTimelineTimes, secToFrame } from '../../utils/frameTime';
import { useTimelineStore } from './timelineStore';
import {
  collectAnimNodes, findInputSchema, isLiveTargetCompatibleWithInput, normalizeAssetPath, normalizeClrTypeName, normalizeWrapMode, toCanonicalAssetPath,
} from './timelineTypes';

type AnimNodeInfo = ReturnType<typeof collectAnimNodes>[number];

export function isLiveTargetCompatibleWithTimelineInput(
  target: LiveLinkTargetInfo,
  input: Pick<TimelineInputData, 'type'>,
  editorSchema: TimelineEditorSchema | null | undefined,
): boolean {
  if (target.kind !== 'timeline_input') return false;
  const typeId = (input.type ?? '').trim();
  if (!typeId) return false;
  if (editorSchema) {
    const inputSchema = findInputSchema(editorSchema, typeId);
    if (inputSchema) {
      return isLiveTargetCompatibleWithInput(target.type, inputSchema, editorSchema.inputs);
    }
  }
  const normTargetType = normalizeClrTypeName(target.type);
  const normTypeId = normalizeClrTypeName(typeId);
  return normTargetType === normTypeId || normTargetType.endsWith(`.${normTypeId}`);
}

export function getCompatibleLiveTargetsForInput(
  input: Pick<TimelineInputData, 'type'>,
  targets: readonly LiveLinkTargetInfo[],
  editorSchema: TimelineEditorSchema | null | undefined,
): LiveLinkTargetInfo[] {
  return targets.filter((t) => isLiveTargetCompatibleWithTimelineInput(t, input, editorSchema));
}

export function resolveInputLiveTargetId(
  input: Pick<TimelineInputData, 'id' | 'type'>,
  inputMappings: Readonly<Record<string, string>>,
  targets: readonly LiveLinkTargetInfo[],
  editorSchema: TimelineEditorSchema | null | undefined,
): string | null {
  const accept = (targetId: string | null | undefined): string | null => {
    const clean = (targetId ?? '').trim();
    if (!clean) return null;
    const hit = targets.find((t) => t.id === clean);
    if (!hit) return null;
    if (!isLiveTargetCompatibleWithTimelineInput(hit, input, editorSchema)) return null;
    return hit.id;
  };

  // 1. Respect explicit user override if present and type-compatible.
  const explicit = (inputMappings[input.id] ?? '').trim();
  if (explicit) return accept(explicit);

  // 2. Auto-match exact input.id first.
  const byId = accept(input.id);
  if (byId) return byId;

  // 3. Fallback to registered input schema's defaultId if type-compatible.
  const inputSchema = findInputSchema(editorSchema, input.type);
  if (inputSchema && inputSchema.defaultId !== input.id) {
    const byDefaultId = accept(inputSchema.defaultId);
    if (byDefaultId) return byDefaultId;
  }

  return null;
}

interface CollectedInlineClips {
  clips: Record<string, string | Record<string, unknown>>;
  resolvedPaths: Map<string, string>;
}

/** Match an anim node by exact canonical path first, falling back only to a unique suffix/name match. */
function matchAnimNode(animNodes: readonly AnimNodeInfo[], refKey: string): AnimNodeInfo | undefined {
  if (!refKey) return undefined;
  const exact = animNodes.find((n) => canonicalDocKey(n.path) === refKey);
  if (exact) return exact;
  const suffixTail = `/${refKey}`;
  let uniqueHit: AnimNodeInfo | undefined;
  for (const n of animNodes) {
    const nodeKey = canonicalDocKey(n.path);
    if (nodeKey.endsWith(suffixTail) || n.name.toLowerCase() === refKey) {
      if (uniqueHit) return undefined;
      uniqueHit = n;
    }
  }
  return uniqueHit;
}

/** Find an in-memory document by exact canonical key across openTabs & linkedDocs first, then unique suffix match. */
function findInMemoryDoc(
  state: DocumentLookupState,
  refKey: string,
  resolvedKey?: string,
): { source: 'tab' | 'linked'; entry: SharedDocumentEntry } | null {
  const exactKeys = resolvedKey && resolvedKey !== refKey ? [resolvedKey, refKey] : [refKey];
  for (const k of exactKeys) {
    if (!k) continue;
    const tab = state.openTabs.find((t) => canonicalDocKey(t.path) === k);
    if (tab) return { source: 'tab', entry: tab };
    const linked = state.linkedDocs[k];
    if (linked && linked.document !== null) return { source: 'linked', entry: linked };
  }
  if (!refKey) return null;
  const suffixTail = `/${refKey}`;
  let uniqueHit: { source: 'tab' | 'linked'; entry: SharedDocumentEntry } | null = null;
  for (const t of state.openTabs) {
    if (canonicalDocKey(t.path).endsWith(suffixTail)) {
      if (uniqueHit) return null;
      uniqueHit = { source: 'tab', entry: t };
    }
  }
  for (const [lk, entry] of Object.entries(state.linkedDocs)) {
    if (entry.document !== null && lk.endsWith(suffixTail)) {
      if (uniqueHit) return null;
      uniqueHit = { source: 'linked', entry };
    }
  }
  return uniqueHit;
}

function collectClipRefsFromTracks(tracks: readonly TimelineTrackData[] | undefined, refs: Set<string>): void {
  for (const tr of tracks ?? []) {
    if (tr.kind !== 'animation') continue;
    for (const c of tr.clips ?? []) {
      if (c.clip?.trim()) refs.add(c.clip.trim());
    }
  }
}

function computeAnimEffectiveDuration(doc: Partial<AnimationClipData> | null | undefined): number {
  if (!doc) return 0;
  if (typeof doc.duration === 'number' && Number.isFinite(doc.duration) && doc.duration > 0) {
    return frameToSec(Math.max(1, secToFrame(doc.duration)));
  }
  let maxFrame = 0;
  for (const tr of doc.tracks ?? []) {
    for (const k of tr.curve?.keys ?? []) {
      const f = secToFrame(k.t);
      if (f > maxFrame) maxFrame = f;
    }
  }
  return maxFrame > 0 ? frameToSec(maxFrame) : 0;
}

async function resolveOfflineAnimDurations(
  doc: TimelineData,
  tree: readonly AssetTreeNode[],
  cache: Map<string, Record<string, unknown>>,
  opts?: { isCancelled?: () => boolean; getCacheEpoch?: () => number },
): Promise<void> {
  const isCancelled = opts?.isCancelled ?? (() => false);
  const getCacheEpoch = opts?.getCacheEpoch ?? (() => 0);
  const refs = new Set<string>();
  collectClipRefsFromTracks(doc.tracks, refs);
  for (const input of doc.inputs ?? []) collectClipRefsFromTracks(input.tracks, refs);
  if (refs.size === 0 || isCancelled()) return;

  const animNodes = collectAnimNodes(tree);
  const setAnimDuration = useTimelineStore.getState().setAnimDuration;

  for (const ref of refs) {
    if (isCancelled()) return;
    const canonical = toCanonicalAssetPath(ref);
    if (!canonical) continue;
    const rel = normalizeAssetPath(ref);
    const refKey = canonicalDocKey(ref);
    const matched = matchAnimNode(animNodes, refKey);
    const targetCanonical = matched ? matched.path : canonical;
    const targetKey = canonicalDocKey(targetCanonical);
    const readPath = matched ? matched.rawPath : rel;
    const cacheKey = targetCanonical.toLowerCase();

    const memHit = findInMemoryDoc(useEditorStore.getState(), refKey, targetKey);
    if (memHit && memHit.entry.document !== null) {
      cache.delete(cacheKey);
      const effDur = computeAnimEffectiveDuration(memHit.entry.document as Partial<AnimationClipData>);
      if (effDur > 0) {
        setAnimDuration(canonical, effDur);
        if (targetCanonical !== canonical) setAnimDuration(targetCanonical, effDur);
      }
      continue;
    }

    let parsed = cache.get(cacheKey);
    if (!parsed) {
      const startEpoch = getCacheEpoch();
      try {
        parsed = await assetsApi.readFile<Record<string, unknown>>(readPath);
      } catch {
        continue;
      }
      if (isCancelled()) return;
      const postAwaitMem = findInMemoryDoc(useEditorStore.getState(), refKey, targetKey);
      if (postAwaitMem && postAwaitMem.entry.document !== null) {
        cache.delete(cacheKey);
        const effDur = computeAnimEffectiveDuration(postAwaitMem.entry.document as Partial<AnimationClipData>);
        if (effDur > 0) {
          setAnimDuration(canonical, effDur);
          if (targetCanonical !== canonical) setAnimDuration(targetCanonical, effDur);
        }
        continue;
      }
      if (getCacheEpoch() === startEpoch) {
        cache.set(cacheKey, parsed);
      }
    }
    const effDur = computeAnimEffectiveDuration(parsed as Partial<AnimationClipData>);
    if (effDur > 0) {
      setAnimDuration(canonical, effDur);
      if (targetCanonical !== canonical) setAnimDuration(targetCanonical, effDur);
    }
  }
}

async function collectInlineAnimClips(
  doc: TimelineData,
  tree: readonly AssetTreeNode[],
  cache: Map<string, Record<string, unknown>>,
  opts?: { isCancelled?: () => boolean; getCacheEpoch?: () => number },
): Promise<CollectedInlineClips> {
  const isCancelled = opts?.isCancelled ?? (() => false);
  const getCacheEpoch = opts?.getCacheEpoch ?? (() => 0);
  const refs = new Set<string>();
  collectClipRefsFromTracks(doc.tracks, refs);
  for (const input of doc.inputs ?? []) collectClipRefsFromTracks(input.tracks, refs);

  const clips: Record<string, string | Record<string, unknown>> = {};
  const resolvedPaths = new Map<string, string>();
  if (refs.size === 0 || isCancelled()) return { clips, resolvedPaths };
  const animNodes = collectAnimNodes(tree);
  const setAnimDuration = useTimelineStore.getState().setAnimDuration;

  for (const ref of refs) {
    if (isCancelled()) return { clips, resolvedPaths };
    const canonical = toCanonicalAssetPath(ref);
    if (!canonical) continue;
    const canonicalLower = canonical.toLowerCase();
    const rel = normalizeAssetPath(ref);
    const refKey = canonicalDocKey(ref);
    const matched = matchAnimNode(animNodes, refKey);

    const targetCanonical = matched ? matched.path : canonical;
    const targetKey = canonicalDocKey(targetCanonical);
    const readPath = matched ? matched.rawPath : rel;
    const cacheKey = targetCanonical.toLowerCase();

    // Prefer in-memory document from editorStore (openTabs / linkedDocs) over disk cache.
    const memHit = findInMemoryDoc(useEditorStore.getState(), refKey, targetKey);
    if (memHit && memHit.entry.document !== null) {
      cache.delete(cacheKey);
      const qAnim = quantizeAnimationClipTimes(memHit.entry.document as AnimationClipData);
      clips[targetCanonical] = JSON.stringify(qAnim);
      resolvedPaths.set(canonicalLower, targetCanonical);
      const effDur = computeAnimEffectiveDuration(qAnim);
      if (effDur > 0) {
        setAnimDuration(canonical, effDur);
        if (targetCanonical !== canonical) setAnimDuration(targetCanonical, effDur);
      }
      continue;
    }

    let parsed = cache.get(cacheKey);
    if (!parsed) {
      const startEpoch = getCacheEpoch();
      try {
        parsed = await assetsApi.readFile<Record<string, unknown>>(readPath);
      } catch {
        continue;
      }
      if (isCancelled()) return { clips, resolvedPaths };
      const postAwaitMem = findInMemoryDoc(useEditorStore.getState(), refKey, targetKey);
      if (postAwaitMem && postAwaitMem.entry.document !== null) {
        cache.delete(cacheKey);
        const qAnim = quantizeAnimationClipTimes(postAwaitMem.entry.document as AnimationClipData);
        clips[targetCanonical] = JSON.stringify(qAnim);
        resolvedPaths.set(canonicalLower, targetCanonical);
        const effDur = computeAnimEffectiveDuration(qAnim);
        if (effDur > 0) {
          setAnimDuration(canonical, effDur);
          if (targetCanonical !== canonical) setAnimDuration(targetCanonical, effDur);
        }
        continue;
      }
      if (getCacheEpoch() === startEpoch) {
        cache.set(cacheKey, parsed);
      }
    }
    const qDiskAnim = quantizeAnimationClipTimes(parsed as unknown as AnimationClipData);
    clips[targetCanonical] = qDiskAnim as unknown as Record<string, unknown>;
    resolvedPaths.set(canonicalLower, targetCanonical);
    const diskEffDur = computeAnimEffectiveDuration(qDiskAnim);
    if (diskEffDur > 0) {
      setAnimDuration(canonical, diskEffDur);
      if (targetCanonical !== canonical) setAnimDuration(targetCanonical, diskEffDur);
    }
  }
  return { clips, resolvedPaths };
}

function sanitizeTrackForPreview(
  tr: TimelineTrackData,
  isGlobal: boolean,
  resolvedPaths?: ReadonlyMap<string, string>,
): Record<string, unknown> {
  const base: Record<string, unknown> = { ...tr };
  if (isGlobal) delete base.target;
  if (tr.kind === 'animation') {
    base.clips = (tr.clips ?? []).map((c) => {
      const canonical = toCanonicalAssetPath(c.clip ?? '');
      const clip = canonical ? (resolvedPaths?.get(canonical.toLowerCase()) ?? canonical) : '';
      return { ...c, clip, wrap: normalizeWrapMode(c.wrap) };
    });
  }
  return base;
}

function buildSanitizedTimeline(doc: TimelineData, resolvedPaths?: ReadonlyMap<string, string>): Record<string, unknown> {
  const qDoc = quantizeTimelineTimes(doc);
  return {
    name: qDoc.name ?? '',
    duration: typeof qDoc.duration === 'number' && Number.isFinite(qDoc.duration) && qDoc.duration >= 0 ? qDoc.duration : 0,
    wrap: normalizeWrapMode(qDoc.wrap),
    tracks: (qDoc.tracks ?? []).map((tr) => sanitizeTrackForPreview(tr, true, resolvedPaths)),
    inputs: (qDoc.inputs ?? []).map((input) => ({
      id: input.id,
      type: input.type,
      tracks: (input.tracks ?? []).map((tr) => sanitizeTrackForPreview(tr, false, resolvedPaths)),
    })),
  };
}

function stopIfInWorldConnected(): void {
  const ll = useEditorStore.getState().liveLink;
  if (ll.connectionState === 'connected' && ll.hello?.inWorld) void useEditorStore.getState().stopLivePreview();
}

export function useTimelineLiveLink(): void {
  const activeKind = useEditorStore((s) => s.activeKind);
  const document = useEditorStore((s) => s.document);
  const assetTree = useEditorStore((s) => s.assetTree);
  const rpcConnected = useEditorStore((s) => s.rpcConnected);
  const connState = useEditorStore((s) => s.liveLink.connectionState);
  const inWorld = useEditorStore((s) => Boolean(s.liveLink.hello?.inWorld));
  const worldName = useEditorStore((s) => s.liveLink.hello?.worldName ?? '');
  const targets = useEditorStore((s) => s.liveLink.targets);
  const syncEnabled = useEditorStore((s) => s.liveLink.syncTimelineEnabled);
  const inputMappings = useEditorStore((s) => s.liveLink.timelineInputMappings);
  const schemaSnap = useEditorStore((s) => s.timelineSchema.snapshot);
  const editorSchema = schemaSnap?.status === 'ready' ? schemaSnap.schema : null;
  const linkedAnimRevisionsKey = useEditorStore((s) => {
    if (s.activeKind !== 'timeline' || !s.document) return '';
    const tlDoc = s.document as TimelineData;
    const rawRefs = new Set<string>();
    collectClipRefsFromTracks(tlDoc.tracks, rawRefs);
    for (const input of tlDoc.inputs ?? []) collectClipRefsFromTracks(input.tracks, rawRefs);
    const refKeys = new Set<string>();
    for (const raw of rawRefs) {
      const key = canonicalDocKey(raw);
      if (key) refKeys.add(key);
    }
    if (refKeys.size === 0) return '';
    const animNodes = collectAnimNodes(s.assetTree);
    const parts: string[] = [];
    for (const key of Array.from(refKeys).sort()) {
      const matchedNode = matchAnimNode(animNodes, key);
      const resolvedKey = matchedNode ? canonicalDocKey(matchedNode.path) : undefined;
      const hit = findInMemoryDoc(s, key, resolvedKey);
      if (hit) {
        parts.push(`${key}:${hit.source === 'tab' ? 't' : 'l'}${hit.entry.docRevision}`);
      }
    }
    return parts.join('|');
  });
  const speed = useTimelineStore((s) => s.speed);
  const liveSyncNonce = useTimelineStore((s) => s.liveSyncNonce);
  const scrubNonce = useTimelineStore((s) => s.scrubNonce);

  const doc = activeKind === 'timeline' && document ? (document as TimelineData) : null;
  const docInputs = doc?.inputs ?? [];
  const matchedTargetsKey = docInputs
    .map((input) => {
      const targetId = resolveInputLiveTargetId(input, inputMappings, targets, editorSchema);
      return targetId ? `${input.id}=${targetId}` : '';
    })
    .filter(Boolean)
    .join('|');
  const targetsReady = docInputs.length === 0 ? true : matchedTargetsKey.length > 0;
  const active = doc !== null && connState === 'connected' && inWorld && syncEnabled && targetsReady;

  const [assetTreeRev, setAssetTreeRev] = useState(0);
  const mountedRef = useRef(true);
  const activeRef = useRef(active);
  activeRef.current = active;
  const pushedRef = useRef(false);
  const requestSeqRef = useRef(0);
  const cacheRef = useRef(new Map<string, Record<string, unknown>>());
  const cacheEpochRef = useRef(0);
  const prevAssetTreeRef = useRef(assetTree);
  const pushTimerRef = useRef<number | null>(null);
  const scrubTimerRef = useRef<number | null>(null);
  const prevEdgeRef = useRef<{ speed: number; liveSyncNonce: number }>({ speed, liveSyncNonce });
  const handledScrubNonceRef = useRef<number>(scrubNonce);
  const prevWorldRef = useRef<string>(worldName);

  const cancelPendingScrub = () => {
    if (scrubTimerRef.current !== null) { window.clearTimeout(scrubTimerRef.current); scrubTimerRef.current = null; }
  };

  const sendPreviewTime = (params: SetPreviewTimeParams) => {
    requestSeqRef.current += 1;
    const normalized: SetPreviewTimeParams = {
      ...params,
      time: frameToSec(secToFrame(params.time)),
      ...(params.fromTime !== undefined && params.fromTime !== null ? { fromTime: frameToSec(secToFrame(params.fromTime)) } : {}),
    };
    void useEditorStore.getState().pushPreviewTime(normalized);
  };

  const pushFullPreview = (snapshot: { time: number; playing: boolean; speed: number; fireEvents: boolean; fromTime: number | null }) => {
    const seq = ++requestSeqRef.current;
    cancelPendingScrub();
    void (async () => {
      const latestState = useEditorStore.getState();
      const latestDoc = latestState.activeKind === 'timeline' && latestState.document ? (latestState.document as TimelineData) : null;
      if (!latestDoc || !mountedRef.current || !activeRef.current || seq !== requestSeqRef.current) return;
      const latestSchema = latestState.timelineSchema.snapshot?.status === 'ready' ? latestState.timelineSchema.snapshot.schema : null;
      const latestMappings = latestState.liveLink.timelineInputMappings;
      // DebugTool/LiveLink/LiveLinkServer.cs HandlePreviewTimeline expects `{ [input.id]: targetId }` under protocol key "slots".
      const slots: Record<string, string> = {};
      for (const input of latestDoc.inputs ?? []) {
        const resolved = resolveInputLiveTargetId(input, latestMappings, latestState.liveLink.targets, latestSchema);
        if (resolved) slots[input.id] = resolved;
      }
      const { clips, resolvedPaths } = await collectInlineAnimClips(latestDoc, latestState.assetTree, cacheRef.current, {
        isCancelled: () => !mountedRef.current || !activeRef.current || seq !== requestSeqRef.current,
        getCacheEpoch: () => cacheEpochRef.current,
      });
      if (!mountedRef.current || !activeRef.current || seq !== requestSeqRef.current) return;
      const isStepPush = snapshot.fireEvents && snapshot.fromTime !== null;
      const quantizedTime = frameToSec(secToFrame(snapshot.time));
      const quantizedFromTime = snapshot.fromTime !== null ? frameToSec(secToFrame(snapshot.fromTime)) : null;
      const res = await useEditorStore.getState().pushTimelinePreview({
        timeline: buildSanitizedTimeline(latestDoc, resolvedPaths),
        slots,
        clips: Object.keys(clips).length > 0 ? clips : undefined,
        time: isStepPush ? quantizedFromTime! : quantizedTime,
        playing: isStepPush ? false : snapshot.playing,
        speed: snapshot.speed,
      });
      if (!mountedRef.current || !activeRef.current) return;
      // Preserve pushedRef when a re-push fails to compile so disabling sync still stops any previously active preview.
      if (res !== null) pushedRef.current = true;
      if (seq !== requestSeqRef.current) return;
      if (res !== null && isStepPush) {
        void useEditorStore.getState().pushPreviewTime({
          time: quantizedTime,
          playing: false,
          speed: snapshot.speed,
          fireEvents: true,
          fromTime: quantizedFromTime!,
        });
      }
    })();
  };

  useEffect(() => {
    if (prevAssetTreeRef.current === assetTree) return;
    prevAssetTreeRef.current = assetTree;
    cacheEpochRef.current += 1;
    cacheRef.current.clear();
    setAssetTreeRev((v) => v + 1);
  }, [assetTree]);

  // Resolve referenced .anim durations even when Live Link is off without full quantization or JSON serialization.
  useEffect(() => {
    if (!doc || !rpcConnected || active) return;
    let cancelled = false;
    void resolveOfflineAnimDurations(doc, assetTree, cacheRef.current, {
      isCancelled: () => cancelled,
      getCacheEpoch: () => cacheEpochRef.current,
    });
    return () => { cancelled = true; };
  }, [doc, assetTree, rpcConnected, active, linkedAnimRevisionsKey]);

  // Debounced full preview push when enabled, world/targets recover, document, or input mappings change
  useEffect(() => {
    if (pushTimerRef.current !== null) { window.clearTimeout(pushTimerRef.current); pushTimerRef.current = null; }
    if (!active || !doc) {
      requestSeqRef.current += 1;
      cancelPendingScrub();
      if (pushedRef.current) { pushedRef.current = false; stopIfInWorldConnected(); }
      prevWorldRef.current = worldName;
      return;
    }

    const worldSwitched = prevWorldRef.current !== worldName;
    prevWorldRef.current = worldName;
    if (worldSwitched) pushedRef.current = false;

    const delay = pushedRef.current ? 200 : 0;
    pushTimerRef.current = window.setTimeout(() => {
      pushTimerRef.current = null;
      const tl = useTimelineStore.getState();
      pushFullPreview({ time: tl.currentTime, playing: tl.playing, speed: tl.speed, fireEvents: false, fromTime: null });
    }, delay);
    return () => {
      requestSeqRef.current += 1;
      if (pushTimerRef.current !== null) { window.clearTimeout(pushTimerRef.current); pushTimerRef.current = null; }
    };
  }, [active, doc, inputMappings, worldName, matchedTargetsKey, linkedAnimRevisionsKey, assetTreeRev]);

  // Effect B: explicit playback control commands, speed changes & document switches (never triggered by natural Clamp finishPlaybackAt)
  useEffect(() => {
    const prev = prevEdgeRef.current;
    prevEdgeRef.current = { speed, liveSyncNonce };
    const speedChanged = prev.speed !== speed;
    const nonceChanged = prev.liveSyncNonce !== liveSyncNonce;
    if (!speedChanged && !nonceChanged) return;

    cancelPendingScrub();
    const tl = useTimelineStore.getState();
    handledScrubNonceRef.current = tl.scrubNonce;
    if (!active) return;

    const fireEvents = nonceChanged && tl.liveSyncFireEvents;
    const fromTime = fireEvents ? tl.liveSyncFromTime : null;
    if (pushTimerRef.current !== null) {
      window.clearTimeout(pushTimerRef.current);
      pushTimerRef.current = null;
      pushFullPreview({ time: tl.currentTime, playing: tl.playing, speed: tl.speed, fireEvents, fromTime });
      return;
    }

    if (pushedRef.current) {
      sendPreviewTime({
        time: tl.currentTime,
        playing: tl.playing,
        speed: tl.speed,
        ...(fireEvents ? { fireEvents: true } : {}),
        ...(fromTime !== null ? { fromTime } : {}),
      });
    }
  }, [active, speed, liveSyncNonce]);

  // Effect C: free scrub / numeric time input 33ms throttled sync
  useEffect(() => {
    if (scrubNonce === handledScrubNonceRef.current) return;
    handledScrubNonceRef.current = scrubNonce;
    if (!active || !pushedRef.current || useTimelineStore.getState().playing || scrubTimerRef.current !== null) return;
    scrubTimerRef.current = window.setTimeout(() => {
      scrubTimerRef.current = null;
      const tl = useTimelineStore.getState();
      if (!tl.playing && pushedRef.current) {
        sendPreviewTime({ time: tl.currentTime, playing: false, speed: tl.speed });
      }
    }, 33);
  }, [active, scrubNonce]);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
      requestSeqRef.current += 1;
      if (pushTimerRef.current !== null) window.clearTimeout(pushTimerRef.current);
      if (scrubTimerRef.current !== null) window.clearTimeout(scrubTimerRef.current);
      if (pushedRef.current) { pushedRef.current = false; stopIfInWorldConnected(); }
    };
  }, []);
}
