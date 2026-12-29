import type {
  AssetTreeNode, BlendEnvelopeData, ClipBlendMode, EaseType, KnownValueType,
  TimelineAnimationClipData, TimelineAnimationTrackData, TimelineData, TimelineEditorSchema,
  TimelineEventNodeData, TimelineEventTrackData, TimelineFieldSchema, TimelineInputData,
  TimelineInputMemberSchema, TimelineInputSchema, TimelinePolymorphicNodeSchema,
  TimelineTrackData, TimelineWindowNodeData, TimelineWindowTrackData, TransitionMode, WrapMode,
} from '../../types/assets';
import type { KeyRef } from '../animation/animationEval';
import type { CurveTimeTransform } from '../animation/AnimationInlineCurveDrawer';
import { EDITOR_FPS, frameToSec, secToFrame, secToSignedFrame, snapFrame } from '../../utils/frameTime';
export {
  buildMoveIndexMap, computeKeyPermutation, computeReferencePermutation, remapRecordKeys,
  reorderArray, resolveVisibleReorderSlot, type ReorderArrayResult,
} from '../../utils/reorder';

export type SafeWrapMode = 'Clamp' | 'Loop';
export type TrackKind = TimelineTrackData['kind'];
export type TrackScope = 'global' | number;

export type TimelineSelection =
  | { kind: 'timeline' }
  | { kind: 'globalGroup' }
  | { kind: 'input'; inputIdx: number }
  | { kind: 'track'; scope: TrackScope; trackIdx: number }
  | { kind: 'animationClip'; inputIdx: number; trackIdx: number; itemIdx: number }
  | { kind: 'event'; scope: TrackScope; trackIdx: number; itemIdx: number }
  | { kind: 'window'; scope: TrackScope; trackIdx: number; itemIdx: number }
  | { kind: 'inlineAnimTrack'; inputIdx: number; trackIdx: number; itemIdx: number; animPath: string; animTrackIdx: number }
  | { kind: 'inlineAnimKeys'; inputIdx: number; trackIdx: number; itemIdx: number; animPath: string; selectedKeys: KeyRef[] };

export const SAFE_WRAP_MODES: readonly SafeWrapMode[] = ['Clamp', 'Loop'];
export const PLAYBACK_SPEEDS: readonly number[] = [0.25, 0.5, 1, 2];
export const BLEND_MODES: readonly ClipBlendMode[] = ['Override', 'Additive'];
export const TRANSITION_MODES: readonly TransitionMode[] = ['CrossFade', 'Inertialize'];
export const EASE_TYPES: readonly EaseType[] = ['Linear', 'InQuad', 'OutQuad', 'InOutQuad', 'InCubic', 'OutCubic', 'InOutCubic', 'SmoothStep', 'Bell'];
export const TRACK_META: Record<TrackKind, { label: string; badge: string; color: string }> = {
  animation: { label: '动画轨', badge: 'A', color: '#009688' },
  event: { label: '事件轨', badge: 'E', color: '#F57C00' },
  window: { label: '窗口轨', badge: 'W', color: '#7E57C2' },
};

export interface TimelineHashColor {
  readonly solid: string;
  readonly border: string;
  readonly softBg: string;
  readonly text: string;
}

// 18 curated high-contrast light-theme swatches (all solid backgrounds >= 4.5:1 for white text; text/softBg >= 7.9:1).
export const TIMELINE_HASH_PALETTE: readonly TimelineHashColor[] = [
  { solid: '#1976D2', border: '#12569B', softBg: '#EAF3FC', text: '#0F467F' }, // Cobalt Blue
  { solid: '#0277BD', border: '#01558A', softBg: '#E8F5FC', text: '#014673' }, // Ocean Blue
  { solid: '#00838F', border: '#005F68', softBg: '#E7F6F8', text: '#004E56' }, // Deep Cyan
  { solid: '#00796B', border: '#00574D', softBg: '#E7F5F3', text: '#004940' }, // Teal
  { solid: '#1E824C', border: '#156138', softBg: '#E9F6EF', text: '#11502E' }, // Emerald
  { solid: '#2E7D32', border: '#1F5B23', softBg: '#ECF6ED', text: '#1A4D1E' }, // Forest Green
  { solid: '#5D7A1E', border: '#445A15', softBg: '#F2F6E7', text: '#394C11' }, // Olive
  { solid: '#A66300', border: '#7D4A00', softBg: '#FDF4E6', text: '#6B3E00' }, // Warm Amber
  { solid: '#BF5212', border: '#913C0B', softBg: '#FDF0E8', text: '#7A3209' }, // Burnt Orange
  { solid: '#D13B32', border: '#A32A22', softBg: '#FDECEB', text: '#89221C' }, // Coral Red
  { solid: '#C62845', border: '#991B33', softBg: '#FCEBEF', text: '#81162B' }, // Crimson
  { solid: '#AD1457', border: '#820D40', softBg: '#FAE9F1', text: '#6D0A35' }, // Rose Berry
  { solid: '#9C27B0', border: '#741B84', softBg: '#F6EBF8', text: '#61166F' }, // Magenta
  { solid: '#6A42C2', border: '#4F2E98', softBg: '#F1ECFA', text: '#41257E' }, // Violet
  { solid: '#3949AB', border: '#283582', softBg: '#ECEEF9', text: '#202B6B' }, // Indigo
  { solid: '#3B6288', border: '#2A4866', softBg: '#EDF2F7', text: '#223B54' }, // Slate Blue
  { solid: '#9E4F2F', border: '#773A21', softBg: '#F8EFEA', text: '#64301B' }, // Terracotta
  { solid: '#873A72', border: '#642854', softBg: '#F6ECF3', text: '#542046' }, // Plum
];

/** Compute an unsigned 32-bit FNV-1a hash for deterministic timeline coloring. */
export function fnv1a32(text: string): number {
  let hash = 0x811c9dc5;
  for (let i = 0; i < text.length; i++) {
    hash ^= text.charCodeAt(i);
    hash = Math.imul(hash, 0x01000193);
  }
  return hash >>> 0;
}

/** Resolve a stable palette color for a polymorphic Window node by its `$type`. */
export function getWindowHashColor(windowType: string): TimelineHashColor {
  const seed = `win:${windowType ?? ''}`;
  return TIMELINE_HASH_PALETTE[fnv1a32(seed) % TIMELINE_HASH_PALETTE.length];
}

/** Resolve a stable palette color for a track by scope (`'global'` or `input.id`), target, kind, and name. */
export function getTrackHashColor(scopeKey: string, track: TimelineTrackData): TimelineHashColor {
  const seed = `track:${scopeKey}|${track.target ?? ''}|${track.kind}|${track.name ?? ''}`;
  return TIMELINE_HASH_PALETTE[fnv1a32(seed) % TIMELINE_HASH_PALETTE.length];
}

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
export const clampTime = (t: number, min = 0, max = Number.POSITIVE_INFINITY): number => {
  const minF = secToFrame(min);
  const maxF = Number.isFinite(max) ? Math.max(minF, secToFrame(max)) : undefined;
  if (!Number.isFinite(t)) return frameToSec(minF);
  return frameToSec(snapFrame(t * EDITOR_FPS, 1, minF, maxF));
};

export function snapTime(t: number, enabled: boolean, snapFrames: number, targets: readonly number[], thresholdSec: number): { time: number; guide: number | null } {
  const safeFrame = Number.isFinite(t) && t > 0 ? t * EDITOR_FPS : 0;
  if (!enabled) return { time: frameToSec(Math.round(safeFrame)), guide: null };
  const thresholdFrames = Number.isFinite(thresholdSec) && thresholdSec > 0 ? thresholdSec * EDITOR_FPS : 0;
  let bestFrame: number | null = null;
  let bestDist = thresholdFrames;
  for (let i = 0; i < targets.length; i++) {
    const candFrame = secToFrame(targets[i]);
    const d = Math.abs(safeFrame - candFrame);
    if (d <= bestDist) { bestDist = d; bestFrame = candFrame; }
  }
  if (bestFrame !== null) {
    const sec = frameToSec(bestFrame);
    return { time: sec, guide: sec };
  }
  const step = Number.isFinite(snapFrames) && snapFrames >= 1 ? Math.round(snapFrames) : 1;
  return { time: frameToSec(snapFrame(safeFrame, step, 0)), guide: null };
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

export function defaultValueForType(vt: KnownValueType): unknown {
  if (vt === 'bool') return false;
  if (vt === 'vec2') return [0, 0];
  if (vt === 'dir2') return [1, 0];
  if (vt === 'vec3') return [0, 0, 0];
  if (vt === 'vec4') return [0, 0, 0, 0];
  if (vt === 'quat') return [0, 0, 0, 1];
  if (vt === 'color') return [255, 255, 255, 255];
  if (vt === 'CompositeArmStretchAmount') return 'Full';
  if (vt === 'transform3d') return { pos: [0, 0, 0], rot: [0, 0, 0, 1], scale: [1, 1, 1] };
  if (vt === 'soundRef' || vt === 'projectileRef') return '';
  return vt === 'string' ? '' : 0;
}

export function cloneJsonValue<T>(value: T): T {
  if (value === null || typeof value !== 'object') return value;
  if (Array.isArray(value)) return value.map((item) => cloneJsonValue(item)) as unknown as T;
  const out: Record<string, unknown> = {};
  for (const [k, v] of Object.entries(value as Record<string, unknown>)) out[k] = cloneJsonValue(v);
  return out as T;
}

export function isSameTrackScope(a: TrackScope, b: TrackScope): boolean {
  return a === b;
}

export function getTracksForScope(doc: TimelineData | null | undefined, scope: TrackScope): TimelineTrackData[] {
  if (!doc) return [];
  if (scope === 'global') return doc.tracks ?? [];
  return doc.inputs?.[scope]?.tracks ?? [];
}

export function getTrackAtScope(doc: TimelineData | null | undefined, scope: TrackScope, trackIdx: number): TimelineTrackData | undefined {
  return getTracksForScope(doc, scope)[trackIdx];
}

export function nextInputIdForSchema(
  defaultId: string,
  existingInputs: readonly TimelineInputData[],
  ignoreInputIdx = -1,
): string {
  const base = (defaultId ?? '').trim() || 'input';
  const used = new Set<string>();
  existingInputs.forEach((inp, idx) => {
    const clean = (inp.id ?? '').trim();
    if (idx !== ignoreInputIdx && clean) used.add(clean);
  });
  if (!used.has(base)) return base;
  let suffix = 2;
  while (used.has(`${base}_${suffix}`)) suffix++;
  return `${base}_${suffix}`;
}

export function createInput(
  schema: Pick<TimelineInputSchema, 'typeId' | 'defaultId'>,
  existingInputs: readonly TimelineInputData[] = [],
): TimelineInputData {
  return {
    id: nextInputIdForSchema(schema.defaultId, existingInputs),
    type: schema.typeId,
    tracks: [],
  };
}

export const createAnimationClip = (start: number, duration = 0.5, clipPath = ''): TimelineAnimationClipData => ({
  clip: toCanonicalAssetPath(clipPath), start: frameToSec(secToFrame(start)),
  duration: duration > 0 ? frameToSec(Math.max(1, secToFrame(duration))) : 0,
  clipIn: 0, speed: 1, weight: 1, blend: 'Override', wrap: 'Clamp', envelope: ensureEnvelope(null),
});

export function makeInlineClipKey(inputIdx: number, trackIdx: number, itemIdx: number): string {
  return `${inputIdx}:${trackIdx}:${itemIdx}`;
}

export function makeInlineCurveKey(clipKey: string, animProperty: string): string {
  return `${clipKey}::${animProperty}`;
}

export function makePinnedTrackKey(scope: TrackScope, trackIdx: number): string {
  return `${scope}:${trackIdx}`;
}

export function parsePinnedTrackKey(pinKey: string): { scope: TrackScope; trackIdx: number } | null {
  const sep = pinKey.indexOf(':');
  if (sep < 0) return null;
  const rawScope = pinKey.slice(0, sep);
  const trackIdx = Number(pinKey.slice(sep + 1));
  if (!Number.isInteger(trackIdx) || trackIdx < 0) return null;
  if (rawScope === 'global') return { scope: 'global', trackIdx };
  const inputIdx = Number(rawScope);
  if (!Number.isInteger(inputIdx) || inputIdx < 0) return null;
  return { scope: inputIdx, trackIdx };
}

/** Build bidirectional display<->anim time transform aligned with TimelineAnimationTrack.cs:32-78. */
export function createInlineClipTimeTransform(clip: TimelineAnimationClipData): CurveTimeTransform {
  const speed = typeof clip.speed === 'number' && Number.isFinite(clip.speed) ? clip.speed : 1;
  const startFrame = secToFrame(clip.start);
  const clipInFrame = secToSignedFrame(clip.clipIn);
  const startSec = frameToSec(startFrame);
  // Compute displayFrame <-> animFrame directly in frame domain so speed != 1 avoids float-sec rounding drift.
  const animFrameToDisplayFrame = (animFrame: number): number => (
    speed === 0 ? startFrame : startFrame + (animFrame - clipInFrame) / speed
  );
  const displayFrameToAnimFrame = (displayFrame: number): number => (
    clipInFrame + (displayFrame - startFrame) * speed
  );
  return {
    toDisplayTime: (animTime: number) => (speed === 0 ? startSec : animFrameToDisplayFrame(animTime * EDITOR_FPS) / EDITOR_FPS),
    toAnimTime: (displayTime: number) => displayFrameToAnimFrame(displayTime * EDITOR_FPS) / EDITOR_FPS,
    animFrameToDisplayFrame,
    displayFrameToAnimFrame,
    speedScale: speed,
  };
}

/** Effective clip duration in display time (falls back to animDuration when clip.duration === 0). */
export function resolveInlineClipDuration(clip: TimelineAnimationClipData, fallbackAnimDuration = 0.5): number {
  const explicit = typeof clip.duration === 'number' && Number.isFinite(clip.duration) && clip.duration > 0 ? clip.duration : 0;
  if (explicit > 0) return explicit;
  return Number.isFinite(fallbackAnimDuration) && fallbackAnimDuration > 0 ? fallbackAnimDuration : 0.5;
}

/** Whether a display-space timestamp lies inside a clip's active [start, start + duration] window. */
export function isDisplayTimeInsideClip(
  displayTime: number,
  clip: TimelineAnimationClipData,
  fallbackAnimDuration = 0.5,
): boolean {
  if (!Number.isFinite(displayTime)) return false;
  const start = typeof clip.start === 'number' && Number.isFinite(clip.start) ? clip.start : 0;
  const dur = resolveInlineClipDuration(clip, fallbackAnimDuration);
  return displayTime >= start - 1e-4 && displayTime <= start + dur + 1e-4;
}

export const TIMELINE_POLYMORPHIC_TYPE_KEY = '$type' as const;

export function getNodeTypeId(node: Record<string, unknown>): string {
  if (typeof node.$type === 'string') return node.$type;
  if (typeof node.type === 'string') return node.type;
  return '';
}

export function hasFieldDefault(field: TimelineFieldSchema): boolean {
  if (typeof field.hasDefault === 'boolean') return field.hasDefault;
  if (field.defaultValue !== undefined) return true;
  if (field.nullable) return true;
  return field.valueType !== 'json';
}

export function defaultValueForField(field: TimelineFieldSchema): unknown {
  if (field.defaultValue !== undefined) return cloneJsonValue(field.defaultValue);
  if (field.nullable) return null;
  if (field.valueType === 'enum') return field.enumValues?.[0] ?? '';
  if (field.valueType === 'dir2') return [1, 0];
  if (field.valueType === 'soundRef' || field.valueType === 'projectileRef') return '';
  if (field.valueType === 'byte' || field.valueType === 'short' || field.valueType === 'ushort') return 0;
  if (field.valueType === 'json') return undefined;
  return defaultValueForType(field.valueType as KnownValueType);
}

export function restoreNonNullDefaultForField(field: TimelineFieldSchema): unknown {
  if (hasFieldDefault(field) && field.defaultValue !== null && field.defaultValue !== undefined) {
    return cloneJsonValue(field.defaultValue);
  }
  if (field.valueType === 'enum') return field.enumValues?.[0] ?? '';
  if (field.valueType === 'dir2') return [1, 0];
  if (field.valueType === 'soundRef' || field.valueType === 'projectileRef') return '';
  if (field.valueType === 'byte' || field.valueType === 'short' || field.valueType === 'ushort') return 0;
  if (field.valueType === 'json') return {};
  return defaultValueForType(field.valueType as KnownValueType);
}

export function buildDefaultFieldsForNode(def: TimelinePolymorphicNodeSchema): Record<string, unknown> {
  const out: Record<string, unknown> = { [TIMELINE_POLYMORPHIC_TYPE_KEY]: def.typeId };
  for (const field of def.fields ?? []) {
    if (!hasFieldDefault(field)) continue;
    const val = defaultValueForField(field);
    if (val !== undefined) out[field.name] = val;
  }
  return out;
}

export function createEventNode(def: TimelinePolymorphicNodeSchema, t: number): TimelineEventNodeData {
  return {
    ...buildDefaultFieldsForNode(def),
    [TIMELINE_POLYMORPHIC_TYPE_KEY]: def.typeId,
    t: frameToSec(secToFrame(t)),
  };
}

export function createWindowNode(def: TimelinePolymorphicNodeSchema, start: number, end?: number): TimelineWindowNodeData {
  const startF = secToFrame(start);
  const endF = end !== undefined ? Math.max(startF, secToFrame(end)) : startF + 24;
  return {
    ...buildDefaultFieldsForNode(def),
    [TIMELINE_POLYMORPHIC_TYPE_KEY]: def.typeId,
    start: frameToSec(startF),
    end: frameToSec(endF),
  };
}

export function makeInputMemberKey(inputTypeId: string, memberKey: string): string {
  return `${inputTypeId}:${memberKey}`;
}

export function isNodeCompatibleWithTrack(
  def: TimelinePolymorphicNodeSchema,
  scope: TrackScope,
  inputTypeId?: string | null,
  trackTarget?: string | null,
): boolean {
  if (scope === 'global') return Boolean(def.isGlobalCompatible);
  const typeId = (inputTypeId ?? '').trim();
  const target = (trackTarget ?? '').trim();
  if (!typeId || !target) return false;
  return Array.isArray(def.compatibleMembers) && def.compatibleMembers.includes(makeInputMemberKey(typeId, target));
}

export function filterCompatibleNodes(
  defs: readonly TimelinePolymorphicNodeSchema[],
  scope: TrackScope,
  inputTypeId?: string | null,
  trackTarget?: string | null,
): TimelinePolymorphicNodeSchema[] {
  return defs.filter((def) => isNodeCompatibleWithTrack(def, scope, inputTypeId, trackTarget));
}

export function createTrack(kind: TrackKind, opts?: { name?: string; target?: string | null }): TimelineTrackData {
  const targetProp = opts?.target && opts.target.trim() ? { target: opts.target.trim() } : {};
  if (kind === 'animation') {
    return {
      kind: 'animation', name: opts?.name || 'Animation', ...targetProp, muted: false, layer: 1,
      blend: 'Override', mask: null, fadeIn: 0.1, fadeOut: 0.1, ease: 'Linear', transition: 'CrossFade', clips: [],
    } satisfies TimelineAnimationTrackData;
  }
  if (kind === 'event') return { kind: 'event', name: opts?.name || 'Events', ...targetProp, muted: false, events: [] } satisfies TimelineEventTrackData;
  return { kind: 'window', name: opts?.name || 'Windows', ...targetProp, muted: false, windows: [] } satisfies TimelineWindowTrackData;
}

export function computeTimelineDuration(doc: TimelineData, animDurations?: Readonly<Record<string, number>>): number {
  let maxEnd = typeof doc.duration === 'number' && Number.isFinite(doc.duration) && doc.duration > 0 ? doc.duration : 1;
  const scanTracks = (tracks?: readonly TimelineTrackData[]) => {
    for (const tr of tracks ?? []) {
      if (tr.kind === 'animation') {
        for (const c of tr.clips ?? []) {
          const canonical = toCanonicalAssetPath(c.clip ?? '');
          const clipDur = typeof c.duration === 'number' && Number.isFinite(c.duration) && c.duration > 0
            ? c.duration
            : (animDurations?.[canonical] ?? 0.5);
          maxEnd = Math.max(maxEnd, (c.start || 0) + Math.max(frameToSec(1), clipDur));
        }
      } else if (tr.kind === 'event') {
        for (const e of tr.events ?? []) maxEnd = Math.max(maxEnd, e.t || 0);
      } else {
        for (const w of tr.windows ?? []) maxEnd = Math.max(maxEnd, w.end || 0);
      }
    }
  };
  scanTracks(doc.tracks);
  for (const input of doc.inputs ?? []) scanTracks(input.tracks);
  return maxEnd;
}

export function findInputSchema(
  editorSchema: TimelineEditorSchema | null | undefined,
  typeId: string | null | undefined,
): TimelineInputSchema | null {
  const clean = (typeId ?? '').trim();
  if (!clean || !editorSchema) return null;
  return editorSchema.inputs.find((i) => i.typeId === clean) ?? null;
}

export function findInputMemberSchema(
  inputSchema: TimelineInputSchema | null | undefined,
  memberKey: string | null | undefined,
): TimelineInputMemberSchema | null {
  const clean = (memberKey ?? '').trim();
  if (!clean || !inputSchema) return null;
  return inputSchema.members.find((m) => m.key === clean) ?? null;
}

export function normalizeClrTypeName(name: string | null | undefined): string {
  return (name ?? '').trim().replace(/\+/g, '.');
}

/** Check whether a live target CLR type is assignable to an input schema's RootType (via TimelineInput inheritance chain). */
export function isLiveTargetCompatibleWithInput(
  liveTargetType: string,
  expectedInput: TimelineInputSchema,
  allInputs: readonly TimelineInputSchema[],
): boolean {
  const clean = normalizeClrTypeName(liveTargetType);
  if (!clean) return false;
  const expectedFull = normalizeClrTypeName(expectedInput.fullTypeName);
  if (clean === expectedFull || clean === expectedInput.typeName || clean === expectedInput.typeId) {
    return true;
  }

  const byTypeId = new Map<string, TimelineInputSchema>();
  let liveSchema: TimelineInputSchema | null = null;
  for (const inp of allInputs) {
    byTypeId.set(inp.typeId, inp);
    if (!liveSchema && (normalizeClrTypeName(inp.fullTypeName) === clean || inp.typeName === clean || inp.typeId === clean)) {
      liveSchema = inp;
    }
  }

  let cur: TimelineInputSchema | undefined = liveSchema ?? undefined;
  const visited = new Set<string>();
  while (cur && !visited.has(cur.typeId)) {
    if (cur.typeId === expectedInput.typeId) return true;
    visited.add(cur.typeId);
    cur = cur.baseTypeId ? byTypeId.get(cur.baseTypeId) : undefined;
  }
  return false;
}

export function getInputValidationIssue(
  input: TimelineInputData,
  inputIdx: number,
  allInputs: readonly TimelineInputData[],
  editorSchema: TimelineEditorSchema | null | undefined,
): string | null {
  const id = (input.id ?? '').trim();
  if (!id) return '输入 ID 不能为空';
  if (allInputs.some((other, idx) => idx !== inputIdx && (other.id ?? '').trim() === id)) {
    return `输入 ID "${id}" 与其他输入重复`;
  }
  const typeId = (input.type ?? '').trim();
  if (!typeId) return '输入类型不能为空';
  if (editorSchema && !findInputSchema(editorSchema, typeId)) {
    return `输入类型 "${typeId}" 未在 TimelineInputRegistry 中注册`;
  }
  return null;
}

export function getTrackTargetIssue(
  track: TimelineTrackData,
  scope: TrackScope,
  inputSchema: TimelineInputSchema | null,
  hasEditorSchema: boolean,
): string | null {
  if (scope === 'global') {
    if (track.kind === 'animation') return '全局轨（TimelineContext）不支持动画片段轨';
    return null;
  }
  const target = (track.target ?? '').trim();
  if (!target) return '未指定目标成员 (target)';
  if (!hasEditorSchema || !inputSchema) return null;
  const member = findInputMemberSchema(inputSchema, target);
  if (!member) return `成员 "${target}" 不存在于 ${inputSchema.typeId}`;
  if (track.kind === 'animation' && !member.isAnimationRuntime) {
    return `动画轨仅支持 AnimationRuntime 成员，当前 "${member.key}" 为 ${member.leafTypeName}`;
  }
  return null;
}

export interface TimelineInputTreeNode {
  input: TimelineInputSchema;
  depth: number;
  children: TimelineInputTreeNode[];
}

/** Build a C# inheritance tree of TimelineInputSchema preserving declaration order. */
export function buildInputInheritanceTree(inputs: readonly TimelineInputSchema[]): TimelineInputTreeNode[] {
  const nodeById = new Map<string, TimelineInputTreeNode>();
  for (const input of inputs) {
    nodeById.set(input.typeId, { input, depth: 0, children: [] });
  }
  const roots: TimelineInputTreeNode[] = [];
  for (const input of inputs) {
    const node = nodeById.get(input.typeId)!;
    const parent = input.baseTypeId ? nodeById.get(input.baseTypeId) : undefined;
    if (parent && parent !== node) parent.children.push(node);
    else roots.push(node);
  }
  const assignDepth = (list: TimelineInputTreeNode[], depth: number) => {
    for (const item of list) {
      item.depth = depth;
      assignDepth(item.children, depth + 1);
    }
  };
  assignDepth(roots, 0);
  return roots;
}

export function flattenInputInheritanceTree(nodes: readonly TimelineInputTreeNode[]): TimelineInputTreeNode[] {
  const out: TimelineInputTreeNode[] = [];
  const walk = (list: readonly TimelineInputTreeNode[]) => {
    for (const n of list) {
      out.push(n);
      if (n.children.length > 0) walk(n.children);
    }
  };
  walk(nodes);
  return out;
}

function parseStrictNonNegInt(raw: string): number | null {
  if (!/^\d+$/.test(raw)) return null;
  const n = Number(raw);
  return Number.isSafeInteger(n) ? n : null;
}

/** Remap an inline curve/drawer key (`inputIdx:trackIdx:itemIdx::property`) after reordering tracks within `scope`. */
export function remapInlineCurveKeyAfterTrackMove(key: string, scope: TrackScope, indexMap: readonly number[]): string {
  if (typeof scope !== 'number') return key;
  const sep = key.indexOf('::');
  if (sep < 0) return key;
  const parts = key.slice(0, sep).split(':');
  if (parts.length !== 3) return key;
  const inputIdx = parseStrictNonNegInt(parts[0]);
  const trackIdx = parseStrictNonNegInt(parts[1]);
  const itemIdx = parseStrictNonNegInt(parts[2]);
  if (inputIdx === null || trackIdx === null || itemIdx === null) return key;
  if (inputIdx !== scope || trackIdx >= indexMap.length) return key;
  const nextTrackIdx = indexMap[trackIdx];
  if (nextTrackIdx === undefined || nextTrackIdx === trackIdx) return key;
  return `${makeInlineClipKey(inputIdx, nextTrackIdx, itemIdx)}${key.slice(sep)}`;
}

/** Remap an inline curve/drawer key (`inputIdx:trackIdx:itemIdx::property`) after reordering `doc.inputs`. */
export function remapInlineCurveKeyAfterInputMove(key: string, indexMap: readonly number[]): string {
  const sep = key.indexOf('::');
  if (sep < 0) return key;
  const parts = key.slice(0, sep).split(':');
  if (parts.length !== 3) return key;
  const inputIdx = parseStrictNonNegInt(parts[0]);
  const trackIdx = parseStrictNonNegInt(parts[1]);
  const itemIdx = parseStrictNonNegInt(parts[2]);
  if (inputIdx === null || trackIdx === null || itemIdx === null) return key;
  if (inputIdx >= indexMap.length) return key;
  const nextInputIdx = indexMap[inputIdx];
  if (nextInputIdx === undefined || nextInputIdx === inputIdx) return key;
  return `${makeInlineClipKey(nextInputIdx, trackIdx, itemIdx)}${key.slice(sep)}`;
}
