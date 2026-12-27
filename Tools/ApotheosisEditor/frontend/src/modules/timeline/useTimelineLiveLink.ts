import { useEffect, useRef, useState } from 'react';
import { assetsApi } from '../../api/rpcClient';
import { canonicalDocKey, useEditorStore, type DocumentLookupState, type SharedDocumentEntry } from '../../store/editorStore';
import type { AssetTreeNode, TimelineData, TimelineEditorSchema, TimelineSlotData } from '../../types/assets';
import type { LiveLinkTargetInfo } from '../../types/livelink';
import { useTimelineStore } from './timelineStore';
import { collectAnimNodes, normalizeAssetPath, normalizeWrapMode, resolveSlotTargetFullTypeName, toCanonicalAssetPath } from './timelineTypes';

type AnimNodeInfo = ReturnType<typeof collectAnimNodes>[number];

const ANIMATION_RUNTIME_FULL_TYPE = 'Apotheosis.Runtime.Animation.AnimationRuntime';
const DEFAULT_SLOT_TARGET_BY_TYPE: Record<string, string> = {
  bloom: 'postprocess:bloom_anim',
  distortion: 'postprocess:distortion_anim',
  color_adjustments: 'postprocess:color_adjustments_anim',
  split_toning: 'postprocess:split_toning_anim',
  player_anim: 'player:anim',
  player_rig: 'player:rig',
};
const LEGACY_POSTPROCESS_TO_ANIM: Record<string, string> = {
  'postprocess:bloom': 'postprocess:bloom_anim',
  'postprocess:distortion': 'postprocess:distortion_anim',
  'postprocess:color_adjustments': 'postprocess:color_adjustments_anim',
  'postprocess:split_toning': 'postprocess:split_toning_anim',
};
const KNOWN_ANIM_SLOT_TYPES = new Set(['player_anim', 'item_anim', 'bloom', 'distortion', 'color_adjustments', 'split_toning']);

function isAnimationRuntimeSlot(slot: Pick<TimelineSlotData, 'targetType' | 'tracks'>, editorSchema: TimelineEditorSchema | null): boolean {
  const clean = (slot.targetType ?? '').trim();
  if (clean) {
    if (KNOWN_ANIM_SLOT_TYPES.has(clean) || clean === ANIMATION_RUNTIME_FULL_TYPE || clean === 'AnimationRuntime') return true;
    if (resolveSlotTargetFullTypeName(clean, editorSchema) === ANIMATION_RUNTIME_FULL_TYPE) return true;
  }
  return (slot.tracks ?? []).some((tr) => tr.kind === 'animation');
}

function isAnimationRuntimeTarget(target: LiveLinkTargetInfo): boolean {
  return target.kind === 'animation_runtime'
    || target.type === ANIMATION_RUNTIME_FULL_TYPE
    || target.type === 'AnimationRuntime';
}

function inferSlotTargetKey(slot: Pick<TimelineSlotData, 'slotId' | 'targetType'>): string {
  const explicit = (slot.targetType ?? '').trim();
  if (explicit) return explicit;
  const id = (slot.slotId ?? '').trim();
  const match = /^([a-z_]+)_\d+$/i.exec(id);
  return match ? match[1].toLowerCase() : '';
}

function resolveSlotLiveTargetId(
  slot: TimelineSlotData,
  slotMappings: Record<string, string>,
  targets: readonly LiveLinkTargetInfo[],
  editorSchema: TimelineEditorSchema | null,
): string | null {
  const requiresAnim = isAnimationRuntimeSlot(slot, editorSchema);
  const accept = (id: string | undefined | null): string | null => {
    if (!id) return null;
    const hit = targets.find((t) => t.id === id);
    if (!hit) return null;
    if (requiresAnim && !isAnimationRuntimeTarget(hit)) return null;
    return hit.id;
  };

  const explicit = (slotMappings[slot.slotId] ?? '').trim();
  if (explicit) return accept(explicit);

  const slotKey = inferSlotTargetKey(slot);
  const byType = DEFAULT_SLOT_TARGET_BY_TYPE[slotKey];
  if (byType) {
    const matched = accept(byType);
    if (matched) return matched;
  }

  if (requiresAnim) {
    const upgraded = LEGACY_POSTPROCESS_TO_ANIM[slot.slotId];
    if (upgraded) {
      const matched = accept(upgraded);
      if (matched) return matched;
    }
  }

  return accept(slot.slotId);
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

async function collectInlineAnimClips(
  doc: TimelineData,
  tree: readonly AssetTreeNode[],
  cache: Map<string, Record<string, unknown>>,
  opts?: { isCancelled?: () => boolean; getCacheEpoch?: () => number },
): Promise<CollectedInlineClips> {
  const isCancelled = opts?.isCancelled ?? (() => false);
  const getCacheEpoch = opts?.getCacheEpoch ?? (() => 0);
  const refs = new Set<string>();
  for (const slot of doc.slots ?? []) {
    for (const tr of slot.tracks ?? []) {
      if (tr.kind === 'animation') for (const c of tr.clips ?? []) if (c.clip?.trim()) refs.add(c.clip.trim());
    }
  }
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
      clips[targetCanonical] = JSON.stringify(memHit.entry.document);
      resolvedPaths.set(canonicalLower, targetCanonical);
      const memDuration = (memHit.entry.document as { duration?: unknown }).duration;
      if (typeof memDuration === 'number' && memDuration > 0) {
        setAnimDuration(canonical, memDuration);
        if (targetCanonical !== canonical) setAnimDuration(targetCanonical, memDuration);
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
      // Re-check in-memory store after await so a stale disk read never overrides newer in-memory edits.
      const postAwaitMem = findInMemoryDoc(useEditorStore.getState(), refKey, targetKey);
      if (postAwaitMem && postAwaitMem.entry.document !== null) {
        cache.delete(cacheKey);
        clips[targetCanonical] = JSON.stringify(postAwaitMem.entry.document);
        resolvedPaths.set(canonicalLower, targetCanonical);
        const memDuration = (postAwaitMem.entry.document as { duration?: unknown }).duration;
        if (typeof memDuration === 'number' && memDuration > 0) {
          setAnimDuration(canonical, memDuration);
          if (targetCanonical !== canonical) setAnimDuration(targetCanonical, memDuration);
        }
        continue;
      }
      if (getCacheEpoch() === startEpoch) {
        cache.set(cacheKey, parsed);
      }
    }
    clips[targetCanonical] = parsed;
    resolvedPaths.set(canonicalLower, targetCanonical);
    if (typeof parsed.duration === 'number' && parsed.duration > 0) {
      setAnimDuration(canonical, parsed.duration);
      if (targetCanonical !== canonical) setAnimDuration(targetCanonical, parsed.duration);
    }
  }
  return { clips, resolvedPaths };
}

function buildSanitizedTimeline(doc: TimelineData, resolvedPaths?: ReadonlyMap<string, string>): Record<string, unknown> {
  return {
    ...doc, wrap: normalizeWrapMode(doc.wrap),
    slots: (doc.slots ?? []).map((slot) => ({
      ...slot,
      tracks: (slot.tracks ?? []).map((tr) => {
        if (tr.kind === 'animation') {
          return {
            ...tr,
            clips: (tr.clips ?? []).map((c) => {
              const canonical = toCanonicalAssetPath(c.clip ?? '');
              const clip = canonical ? (resolvedPaths?.get(canonical.toLowerCase()) ?? canonical) : '';
              return { ...c, clip, wrap: normalizeWrapMode(c.wrap) };
            }),
          };
        }
        return tr;
      }),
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
  const slotMappings = useEditorStore((s) => s.liveLink.timelineSlotMappings);
  const schemaSnap = useEditorStore((s) => s.timelineSchema.snapshot);
  const editorSchema = schemaSnap?.status === 'ready' ? schemaSnap.schema : null;
  const linkedAnimRevisionsKey = useEditorStore((s) => {
    if (s.activeKind !== 'timeline' || !s.document) return '';
    const tlDoc = s.document as TimelineData;
    const refKeys = new Set<string>();
    for (const slot of tlDoc.slots ?? []) {
      for (const tr of slot.tracks ?? []) {
        if (tr.kind !== 'animation') continue;
        for (const c of tr.clips ?? []) {
          const key = canonicalDocKey(c.clip ?? '');
          if (key) refKeys.add(key);
        }
      }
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
  const currentTime = useTimelineStore((s) => s.currentTime);
  const playing = useTimelineStore((s) => s.playing);
  const speed = useTimelineStore((s) => s.speed);
  const liveSyncNonce = useTimelineStore((s) => s.liveSyncNonce);

  const doc = activeKind === 'timeline' && document ? (document as TimelineData) : null;
  const docSlots = doc?.slots ?? [];
  const matchedTargetsKey = docSlots
    .map((slot) => {
      const targetId = resolveSlotLiveTargetId(slot, slotMappings, targets, editorSchema);
      return targetId ? `${slot.slotId}=${targetId}` : '';
    })
    .filter(Boolean)
    .join('|');
  const targetsReady = docSlots.length === 0 ? true : matchedTargetsKey.length > 0;
  const active = doc !== null && connState === 'connected' && inWorld && syncEnabled && targetsReady;

  const [assetTreeRev, setAssetTreeRev] = useState(0);
  const pushedRef = useRef(false);
  const pushSeqRef = useRef(0);
  const cacheRef = useRef(new Map<string, Record<string, unknown>>());
  const cacheEpochRef = useRef(0);
  const prevAssetTreeRef = useRef(assetTree);
  const pushTimerRef = useRef<number | null>(null);
  const scrubTimerRef = useRef<number | null>(null);
  const prevEdgeRef = useRef<{ playing: boolean; speed: number; liveSyncNonce: number }>({ playing, speed, liveSyncNonce });
  const prevWorldRef = useRef<string>(worldName);

  const cancelPendingScrub = () => {
    if (scrubTimerRef.current !== null) { window.clearTimeout(scrubTimerRef.current); scrubTimerRef.current = null; }
  };

  useEffect(() => {
    if (prevAssetTreeRef.current === assetTree) return;
    prevAssetTreeRef.current = assetTree;
    cacheEpochRef.current += 1;
    cacheRef.current.clear();
    setAssetTreeRev((v) => v + 1);
  }, [assetTree]);

  // Resolve referenced .anim durations even when Live Link is off so auto-duration clips draw accurately
  useEffect(() => {
    if (!doc || !rpcConnected || active) return;
    let cancelled = false;
    void collectInlineAnimClips(doc, assetTree, cacheRef.current, {
      isCancelled: () => cancelled,
      getCacheEpoch: () => cacheEpochRef.current,
    });
    return () => { cancelled = true; };
  }, [doc, assetTree, rpcConnected, active, linkedAnimRevisionsKey]);

  // Debounced full preview push when enabled, world/targets recover, document, or slot mappings change
  useEffect(() => {
    if (pushTimerRef.current !== null) { window.clearTimeout(pushTimerRef.current); pushTimerRef.current = null; }
    if (!active || !doc) {
      pushSeqRef.current++;
      cancelPendingScrub();
      if (pushedRef.current) { pushedRef.current = false; stopIfInWorldConnected(); }
      prevWorldRef.current = worldName;
      return;
    }

    const worldSwitched = prevWorldRef.current !== worldName;
    prevWorldRef.current = worldName;
    if (worldSwitched) pushedRef.current = false;

    const delay = pushedRef.current ? 200 : 0;
    const seq = ++pushSeqRef.current;
    let cancelled = false;
    pushTimerRef.current = window.setTimeout(async () => {
      pushTimerRef.current = null;
      cancelPendingScrub();
      const latestState = useEditorStore.getState();
      const latestSchema = latestState.timelineSchema.snapshot?.status === 'ready' ? latestState.timelineSchema.snapshot.schema : null;
      const slots: Record<string, string> = {};
      for (const slot of doc.slots ?? []) {
        const resolved = resolveSlotLiveTargetId(slot, slotMappings, latestState.liveLink.targets, latestSchema);
        if (resolved) slots[slot.slotId] = resolved;
      }
      const { clips, resolvedPaths } = await collectInlineAnimClips(doc, latestState.assetTree, cacheRef.current, {
        isCancelled: () => cancelled || seq !== pushSeqRef.current,
        getCacheEpoch: () => cacheEpochRef.current,
      });
      if (cancelled || seq !== pushSeqRef.current) return;
      const tl = useTimelineStore.getState();
      const res = await useEditorStore.getState().pushTimelinePreview({
        timeline: buildSanitizedTimeline(doc, resolvedPaths), slots, clips: Object.keys(clips).length > 0 ? clips : undefined,
        time: tl.currentTime, playing: tl.playing, speed: tl.speed,
      });
      if (cancelled || seq !== pushSeqRef.current) return;
      // Preserve pushedRef when a re-push fails to compile so disabling sync still stops any previously active preview.
      if (res !== null) pushedRef.current = true;
    }, delay);
    return () => { cancelled = true; if (pushTimerRef.current !== null) { window.clearTimeout(pushTimerRef.current); pushTimerRef.current = null; } };
  }, [active, doc, slotMappings, worldName, matchedTargetsKey, linkedAnimRevisionsKey, assetTreeRev]);

  useEffect(() => {
    const prev = prevEdgeRef.current; prevEdgeRef.current = { playing, speed, liveSyncNonce };
    if (prev.playing !== playing || prev.speed !== speed || prev.liveSyncNonce !== liveSyncNonce) {
      cancelPendingScrub();
      if (active && pushedRef.current) {
        void useEditorStore.getState().pushPreviewTime({ time: useTimelineStore.getState().currentTime, playing, speed });
      }
    }
  }, [active, playing, speed, liveSyncNonce]);

  useEffect(() => {
    if (!active || !pushedRef.current || playing || scrubTimerRef.current !== null) return;
    scrubTimerRef.current = window.setTimeout(() => {
      scrubTimerRef.current = null;
      const tl = useTimelineStore.getState();
      if (!tl.playing && pushedRef.current) void useEditorStore.getState().pushPreviewTime({ time: tl.currentTime, playing: false, speed: tl.speed });
    }, 33);
  }, [active, playing, currentTime]);

  useEffect(() => () => {
    pushSeqRef.current++;
    if (pushTimerRef.current !== null) window.clearTimeout(pushTimerRef.current);
    if (scrubTimerRef.current !== null) window.clearTimeout(scrubTimerRef.current);
    if (pushedRef.current) { pushedRef.current = false; stopIfInWorldConnected(); }
  }, []);
}
