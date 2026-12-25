import { useEffect, useRef } from 'react';
import { assetsApi } from '../../api/rpcClient';
import { useEditorStore } from '../../store/editorStore';
import type { AssetTreeNode, TimelineData } from '../../types/assets';
import { useTimelineStore } from './timelineStore';
import { collectAnimNodes, normalizeAssetPath, normalizeWrapMode, toCanonicalAssetPath } from './timelineTypes';

interface CollectedInlineClips {
  clips: Record<string, Record<string, unknown>>;
  resolvedPaths: Map<string, string>;
}

async function collectInlineAnimClips(
  doc: TimelineData, tree: readonly AssetTreeNode[], cache: Map<string, Record<string, unknown>>,
): Promise<CollectedInlineClips> {
  const refs = new Set<string>();
  for (const slot of doc.slots ?? []) {
    for (const tr of slot.tracks ?? []) {
      if (tr.kind === 'animation') for (const c of tr.clips ?? []) if (c.clip?.trim()) refs.add(c.clip.trim());
    }
  }
  const clips: Record<string, Record<string, unknown>> = {};
  const resolvedPaths = new Map<string, string>();
  if (refs.size === 0) return { clips, resolvedPaths };
  const animNodes = collectAnimNodes(tree);
  const setAnimDuration = useTimelineStore.getState().setAnimDuration;

  for (const ref of refs) {
    const canonical = toCanonicalAssetPath(ref);
    if (!canonical) continue;
    const canonicalLower = canonical.toLowerCase();
    const rel = normalizeAssetPath(ref);
    const relLower = rel.toLowerCase();
    const matched = animNodes.find((n) => n.path.toLowerCase() === canonicalLower)
      ?? animNodes.find((n) => n.path.toLowerCase().endsWith(`/${relLower}`) || n.name.toLowerCase() === relLower);

    const targetCanonical = matched ? matched.path : canonical;
    const readPath = matched ? matched.rawPath : rel;
    const cacheKey = targetCanonical.toLowerCase();
    let parsed = cache.get(cacheKey);
    if (!parsed) {
      try {
        parsed = await assetsApi.readFile<Record<string, unknown>>(readPath);
        cache.set(cacheKey, parsed);
      } catch {
        continue;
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
        if (tr.kind === 'property' && tr.clips) {
          return { ...tr, clips: { ...tr.clips, items: (tr.clips.items ?? []).map((c) => ({ ...c, curve: c.curve ? { ...c.curve, preWrap: normalizeWrapMode(c.curve.preWrap), postWrap: normalizeWrapMode(c.curve.postWrap) } : c.curve })) } };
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
  const currentTime = useTimelineStore((s) => s.currentTime);
  const playing = useTimelineStore((s) => s.playing);
  const speed = useTimelineStore((s) => s.speed);
  const liveSyncNonce = useTimelineStore((s) => s.liveSyncNonce);

  const doc = activeKind === 'timeline' && document ? (document as TimelineData) : null;
  const docSlots = doc?.slots ?? [];
  const matchedTargetsKey = docSlots
    .map((slot) => {
      const targetId = slotMappings[slot.slotId] || slot.slotId;
      return targets.some((t) => t.id === targetId) ? `${slot.slotId}=${targetId}` : '';
    })
    .filter(Boolean)
    .join('|');
  const targetsReady = docSlots.length === 0 ? true : matchedTargetsKey.length > 0;
  const active = doc !== null && connState === 'connected' && inWorld && syncEnabled && targetsReady;

  const pushedRef = useRef(false);
  const pushSeqRef = useRef(0);
  const cacheRef = useRef(new Map<string, Record<string, unknown>>());
  const pushTimerRef = useRef<number | null>(null);
  const scrubTimerRef = useRef<number | null>(null);
  const prevEdgeRef = useRef<{ playing: boolean; speed: number; liveSyncNonce: number }>({ playing, speed, liveSyncNonce });
  const prevWorldRef = useRef<string>(worldName);

  const cancelPendingScrub = () => {
    if (scrubTimerRef.current !== null) { window.clearTimeout(scrubTimerRef.current); scrubTimerRef.current = null; }
  };

  useEffect(() => { cacheRef.current.clear(); }, [assetTree]);

  // Resolve referenced .anim durations even when Live Link is off so auto-duration clips draw accurately
  useEffect(() => {
    if (!doc || !rpcConnected || active) return;
    void collectInlineAnimClips(doc, assetTree, cacheRef.current);
  }, [doc, assetTree, rpcConnected, active]);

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
      const slots: Record<string, string> = {};
      for (const slot of doc.slots ?? []) { const m = slotMappings[slot.slotId]; if (m) slots[slot.slotId] = m; }
      const { clips, resolvedPaths } = await collectInlineAnimClips(doc, useEditorStore.getState().assetTree, cacheRef.current);
      if (cancelled || seq !== pushSeqRef.current) return;
      const tl = useTimelineStore.getState();
      const res = await useEditorStore.getState().pushTimelinePreview({
        timeline: buildSanitizedTimeline(doc, resolvedPaths), slots, clips: Object.keys(clips).length > 0 ? clips : undefined,
        time: tl.currentTime, playing: tl.playing, speed: tl.speed,
      });
      if (cancelled || seq !== pushSeqRef.current) return;
      pushedRef.current = res !== null;
    }, delay);
    return () => { cancelled = true; if (pushTimerRef.current !== null) { window.clearTimeout(pushTimerRef.current); pushTimerRef.current = null; } };
  }, [active, doc, slotMappings, worldName, matchedTargetsKey]);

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
