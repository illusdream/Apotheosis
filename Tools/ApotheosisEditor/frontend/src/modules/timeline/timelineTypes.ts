import type {
  AssetTreeNode, BlendEnvelopeData, ClipBlendMode, CurveInterpolation, EaseType, KeyframeData, KnownValueType,
  PropertyClipData, TimelineAnimationClipData, TimelineAnimationTrackData, TimelineData, TimelineEventNodeData,
  TimelineEventTrackData, TimelinePropertyTrackData, TimelineSlotData, TimelineTrackData, TimelineWindowNodeData,
  TimelineWindowTrackData, TransitionMode, WrapMode,
} from '../../types/assets';
import type { LiveLinkPropertySchema, LiveLinkTypeSchema } from '../../types/livelink';
import type { LiveLinkStoreState } from '../../store/editorStore';

export type SafeWrapMode = 'Clamp' | 'Loop';
export type TrackKind = TimelineTrackData['kind'];
export type TimelineSelection =
  | { kind: 'timeline' }
  | { kind: 'slot'; slotIdx: number }
  | { kind: 'track'; slotIdx: number; trackIdx: number }
  | { kind: 'propertyClip' | 'animationClip' | 'event' | 'window'; slotIdx: number; trackIdx: number; itemIdx: number };

export const SAFE_WRAP_MODES: readonly SafeWrapMode[] = ['Clamp', 'Loop'];
export const PLAYBACK_SPEEDS: readonly number[] = [0.25, 0.5, 1, 2];
export const BLEND_MODES: readonly ClipBlendMode[] = ['Override', 'Additive'];
export const TRANSITION_MODES: readonly TransitionMode[] = ['CrossFade', 'Inertialize'];
export const INTERP_MODES: readonly CurveInterpolation[] = ['Ease', 'Step', 'Hermite'];
export const EASE_TYPES: readonly EaseType[] = ['Linear', 'InQuad', 'OutQuad', 'InOutQuad', 'InCubic', 'OutCubic', 'InOutCubic', 'SmoothStep', 'Bell'];
export const VALUE_TYPES: readonly KnownValueType[] = ['float', 'angle', 'vec2', 'vec3', 'quat', 'color', 'bool', 'int', 'string', 'CompositeArmStretchAmount', 'transform3d'];
export const TRACK_META: Record<TrackKind, { label: string; badge: string; color: string }> = {
  property: { label: '属性轨', badge: 'P', color: '#3F51B5' },
  animation: { label: '动画轨', badge: 'A', color: '#009688' },
  event: { label: '事件轨', badge: 'E', color: '#F57C00' },
  window: { label: '窗口轨', badge: 'W', color: '#7E57C2' },
};

const ASSETS_PREFIX = 'Assets/';

export const normalizeWrapMode = (wrap?: WrapMode | string): SafeWrapMode => (wrap === 'Loop' || wrap === 'PingPong' ? 'Loop' : 'Clamp');

/** Normalize slashes and strip leading `./`, `/`, and repeated `Assets/` prefixes to obtain the path relative to `Assets/`. */
export function normalizeAssetPath(path: string): string {
  let s = (path ?? '').trim().replace(/\\/g, '/').replace(/\/+/g, '/');
  while (true) {
    if (s.startsWith('./')) s = s.slice(2).replace(/^\/+/, '');
    else if (s.startsWith('/')) s = s.replace(/^\/+/, '');
    else if (s.toLowerCase().startsWith('assets/')) s = s.slice(ASSETS_PREFIX.length).replace(/^\/+/, '');
    else break;
  }
  return s;
}

/** Normalize an asset path to canonical `Assets/...` format matching runtime `JsonAssetManager` (never producing `Assets/Assets/...`). */
export function toCanonicalAssetPath(path: string): string {
  const rel = normalizeAssetPath(path);
  return rel ? `${ASSETS_PREFIX}${rel}` : '';
}

export const basenameOf = (path: string): string => { const n = normalizeAssetPath(path); const i = n.lastIndexOf('/'); return i >= 0 ? n.slice(i + 1) : n; };
export const roundTime = (t: number): number => Math.round(t * 10000) / 10000;
export const clampTime = (t: number, min = 0, max = Number.POSITIVE_INFINITY): number => (Number.isFinite(t) ? roundTime(Math.max(min, Math.min(max, t))) : min);

export function snapTime(t: number, enabled: boolean, step: number, targets: readonly number[], thresholdSec: number): { time: number; guide: number | null } {
  const safe = Math.max(0, t);
  if (!enabled) return { time: roundTime(safe), guide: null };
  let best: number | null = null;
  let dist = thresholdSec;
  for (const cand of targets) { const d = Math.abs(safe - cand); if (d <= dist) { dist = d; best = cand; } }
  if (best !== null) return { time: roundTime(best), guide: best };
  return { time: step > 0 ? roundTime(Math.max(0, Math.round(safe / step) * step)) : roundTime(safe), guide: null };
}

export function ensureEnvelope(env?: Partial<BlendEnvelopeData> | null): BlendEnvelopeData {
  return {
    easeIn: typeof env?.easeIn === 'number' && Number.isFinite(env.easeIn) ? Math.max(0, env.easeIn) : 0,
    easeOut: typeof env?.easeOut === 'number' && Number.isFinite(env.easeOut) ? Math.max(0, env.easeOut) : 0,
    easeInType: env?.easeInType ?? 'Linear',
    easeOutType: env?.easeOutType ?? 'Linear',
  };
}

export function collectAnimNodes(tree: readonly AssetTreeNode[]): { path: string; rawPath: string; name: string }[] {
  const out: { path: string; rawPath: string; name: string }[] = [];
  const walk = (nodes: readonly AssetTreeNode[]) => {
    for (const n of nodes) {
      if (n.isDir) { if (n.children) walk(n.children); }
      else if (n.kind === 'anim' || n.path.toLowerCase().endsWith('.anim')) out.push({ path: toCanonicalAssetPath(n.path), rawPath: n.path, name: n.name });
    }
  };
  walk(tree);
  return out.sort((a, b) => a.path.localeCompare(b.path));
}

export function resolveSlotSchema(slotId: string, liveLink: LiveLinkStoreState): { targetId: string | null; schema: LiveLinkTypeSchema | null; writableProps: LiveLinkPropertySchema[] } {
  const mappedId = liveLink.timelineSlotMappings[slotId] || slotId;
  const target = liveLink.targets.find((t) => t.id === mappedId) ?? null;
  if (!target) return { targetId: null, schema: null, writableProps: [] };
  const schema = liveLink.schemas.find((s) => s.type === target.type || s.name === target.type) ?? null;
  return { targetId: target.id, schema, writableProps: (schema?.properties ?? []).filter((p) => p.canWrite) };
}

export function defaultValueForType(vt: KnownValueType): unknown {
  if (vt === 'bool') return false;
  if (vt === 'vec2') return [0, 0];
  if (vt === 'vec3') return [0, 0, 0];
  if (vt === 'quat') return [0, 0, 0, 1];
  if (vt === 'color') return [255, 255, 255, 255];
  if (vt === 'CompositeArmStretchAmount') return 'Full';
  if (vt === 'transform3d') return { pos: [0, 0, 0], rot: [0, 0, 0, 1], scale: [1, 1, 1] };
  return vt === 'string' ? '' : 0;
}

export function createSlot(existing: readonly TimelineSlotData[]): TimelineSlotData {
  let n = existing.length + 1;
  while (existing.some((s) => s.slotId === `slot_${n}`)) n++;
  return { slotId: `slot_${n}`, targetType: '', tracks: [] };
}

export function createPropertyClip(start: number, duration: number, valueType: KnownValueType): PropertyClipData {
  const dur = clampTime(Math.max(0.05, duration), 0.05);
  const v0 = defaultValueForType(valueType);
  const v1 = valueType === 'float' || valueType === 'double' ? 1 : v0;
  const keys: KeyframeData[] = [{ t: 0, v: v0, mode: 'Ease', ease: 'Linear' }, { t: dur, v: v1, mode: 'Ease', ease: 'Linear' }];
  return { start: clampTime(start), duration: dur, clipIn: 0, speed: 1, weight: 1, blend: 'Override', envelope: ensureEnvelope(null), curve: { keys, preWrap: 'Clamp', postWrap: 'Clamp' } };
}

export const createAnimationClip = (start: number, duration = 0.5, clipPath = ''): TimelineAnimationClipData => ({
  clip: toCanonicalAssetPath(clipPath), start: clampTime(start), duration: clampTime(duration, 0),
  clipIn: 0, speed: 1, weight: 1, blend: 'Override', wrap: 'Clamp', envelope: ensureEnvelope(null),
});

export const TIMELINE_POLYMORPHIC_TYPE_KEY = '$type' as const;
export const getNodeTypeKey = (node: Record<string, unknown>): '$type' | 'type' => ('$type' in node ? '$type' : ('type' in node ? 'type' : '$type'));
export const createEventNode = (t: number): TimelineEventNodeData => ({ [TIMELINE_POLYMORPHIC_TYPE_KEY]: 'Event', t: clampTime(t) });
export const createWindowNode = (start: number, duration = 0.4): TimelineWindowNodeData => { const s = clampTime(start); return { [TIMELINE_POLYMORPHIC_TYPE_KEY]: 'Window', start: s, end: clampTime(s + Math.max(0.05, duration), s) }; };

export function createTrack(kind: TrackKind, opts?: { name?: string; property?: string; valueType?: KnownValueType }): TimelineTrackData {
  if (kind === 'property') {
    const property = opts?.property ?? 'property';
    return { kind: 'property', name: opts?.name || property, muted: false, property, clips: { type: opts?.valueType ?? 'float', items: [] } } satisfies TimelinePropertyTrackData;
  }
  if (kind === 'animation') {
    return { kind: 'animation', name: opts?.name || 'Animation', muted: false, layer: 1, blend: 'Override', mask: null, fadeIn: 0.1, fadeOut: 0.1, ease: 'Linear', transition: 'CrossFade', clips: [] } satisfies TimelineAnimationTrackData;
  }
  if (kind === 'event') return { kind: 'event', name: opts?.name || 'Events', muted: false, events: [] } satisfies TimelineEventTrackData;
  return { kind: 'window', name: opts?.name || 'Windows', muted: false, windows: [] } satisfies TimelineWindowTrackData;
}

export function computeTimelineDuration(doc: TimelineData): number {
  let maxEnd = typeof doc.duration === 'number' && Number.isFinite(doc.duration) && doc.duration > 0 ? doc.duration : 1;
  for (const slot of doc.slots ?? []) {
    for (const tr of slot.tracks ?? []) {
      if (tr.kind === 'property') for (const c of tr.clips?.items ?? []) maxEnd = Math.max(maxEnd, (c.start || 0) + Math.max(0.05, c.duration || 0));
      else if (tr.kind === 'animation') for (const c of tr.clips ?? []) maxEnd = Math.max(maxEnd, (c.start || 0) + Math.max(0.25, c.duration || 0.5));
      else if (tr.kind === 'event') for (const e of tr.events ?? []) maxEnd = Math.max(maxEnd, e.t || 0);
      else for (const w of tr.windows ?? []) maxEnd = Math.max(maxEnd, w.end || 0);
    }
  }
  return maxEnd;
}
