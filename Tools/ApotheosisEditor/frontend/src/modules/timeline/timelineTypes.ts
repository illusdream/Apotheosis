import type {
  AssetTreeNode, BlendEnvelopeData, ClipBlendMode, CurveInterpolation, EaseType, KeyframeData, KnownValueType,
  PropertyClipData, TimelineAnimationClipData, TimelineAnimationTrackData, TimelineData, TimelineEditorSchema,
  TimelineEventNodeData, TimelineEventTrackData, TimelineFieldSchema, TimelineHostSchema, TimelinePolymorphicNodeSchema,
  TimelinePropertyHostSchema, TimelinePropertyTrackData, TimelineSlotData, TimelineTargetSchema,
  TimelineTrackData, TimelineWindowNodeData, TimelineWindowTrackData, TransitionMode, WrapMode,
} from '../../types/assets';
import { buildCompressedCategoryTree, type CompressedCategoryFolder } from '../../components/PropertyPickerTree';
import type { LiveLinkPropertySchema, LiveLinkTypeSchema } from '../../types/livelink';
import type { LiveLinkStoreState } from '../../store/editorStore';
import type { KeyRef } from '../animation/animationEval';
import type { CurveTimeTransform } from '../animation/AnimationInlineCurveDrawer';

export type SafeWrapMode = 'Clamp' | 'Loop';
export type TrackKind = TimelineTrackData['kind'];
export type TimelineSelection =
  | { kind: 'timeline' }
  | { kind: 'slot'; slotIdx: number }
  | { kind: 'track'; slotIdx: number; trackIdx: number }
  | { kind: 'propertyClip' | 'animationClip' | 'event' | 'window'; slotIdx: number; trackIdx: number; itemIdx: number }
  | { kind: 'inlineAnimTrack'; slotIdx: number; trackIdx: number; itemIdx: number; animPath: string; animTrackIdx: number }
  | { kind: 'inlineAnimKeys'; slotIdx: number; trackIdx: number; itemIdx: number; animPath: string; selectedKeys: KeyRef[] };

export const SAFE_WRAP_MODES: readonly SafeWrapMode[] = ['Clamp', 'Loop'];
export const PLAYBACK_SPEEDS: readonly number[] = [0.25, 0.5, 1, 2];
export const BLEND_MODES: readonly ClipBlendMode[] = ['Override', 'Additive'];
export const TRANSITION_MODES: readonly TransitionMode[] = ['CrossFade', 'Inertialize'];
export const INTERP_MODES: readonly CurveInterpolation[] = ['Ease', 'Step', 'Hermite'];
export const EASE_TYPES: readonly EaseType[] = ['Linear', 'InQuad', 'OutQuad', 'InOutQuad', 'InCubic', 'OutCubic', 'InOutCubic', 'SmoothStep', 'Bell'];
export const VALUE_TYPES: readonly KnownValueType[] = ['float', 'angle', 'vec2', 'vec3', 'vec4', 'quat', 'color', 'bool', 'int', 'string', 'CompositeArmStretchAmount', 'transform3d'];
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

export function editorPropertyHostToLiveLinkSchema(host: TimelinePropertyHostSchema): LiveLinkTypeSchema {
  return {
    type: host.fullTypeName,
    name: host.typeName,
    properties: (host.properties ?? []).map((p) => ({
      id: p.name,
      valueType: p.valueType,
      canRead: p.canRead,
      canWrite: p.canWrite,
    })),
  };
}

export function resolveSlotTargetFullTypeName(
  targetType: string | null | undefined,
  editorSchema: TimelineEditorSchema | null | undefined,
): string | null {
  const clean = (targetType ?? '').trim();
  if (!clean) return null;
  if (editorSchema) {
    const byKey = editorSchema.targets.find((t) => t.key === clean);
    if (byKey) return byKey.fullTypeName;
    const byFullOrName = editorSchema.targets.find((t) => t.fullTypeName === clean || t.typeName === clean);
    if (byFullOrName) return byFullOrName.fullTypeName;
    const byPropHost = editorSchema.properties.find((h) => h.fullTypeName === clean || h.typeName === clean);
    if (byPropHost) return byPropHost.fullTypeName;
  }
  return clean;
}

export interface ResolvedSlotSchema {
  targetId: string | null;
  schema: LiveLinkTypeSchema | null;
  writableProps: LiveLinkPropertySchema[];
  source: 'online' | 'editor' | 'cache' | 'none';
}

export function resolveSlotSchema(
  slot: Pick<TimelineSlotData, 'slotId' | 'targetType'>,
  liveLink: LiveLinkStoreState,
  editorSchema?: TimelineEditorSchema | null,
  cachedSchemas?: readonly LiveLinkTypeSchema[],
): ResolvedSlotSchema {
  const mappedId = liveLink.timelineSlotMappings[slot.slotId] || slot.slotId;
  const target = liveLink.connectionState === 'connected'
    ? (liveLink.targets.find((t) => t.id === mappedId) ?? null)
    : null;

  const targetTypeClean = (slot.targetType ?? '').trim();
  const resolvedFull = resolveSlotTargetFullTypeName(targetTypeClean, editorSchema);

  // 1. Prioritize authoritative DLL-reflected editorSchema.properties matched by slot.targetType
  if (editorSchema && targetTypeClean) {
    const host = editorSchema.properties.find(
      (h) => h.fullTypeName === resolvedFull || h.fullTypeName === targetTypeClean || h.typeName === targetTypeClean,
    ) ?? null;
    if (host) {
      const schema = editorPropertyHostToLiveLinkSchema(host);
      return {
        targetId: target?.id ?? null,
        schema,
        writableProps: schema.properties.filter((p) => p.canWrite),
        source: 'editor',
      };
    }
  }

  // 2. Fallback to online LiveLink target schema (e.g. slots without explicit targetType)
  if (target) {
    const schema = liveLink.schemas.find((s) => s.type === target.type || s.name === target.type) ?? null;
    if (schema) {
      return {
        targetId: target.id,
        schema,
        writableProps: (schema.properties ?? []).filter((p) => p.canWrite),
        source: 'online',
      };
    }
  }

  // 3. Fallback to cached LiveLink schemas
  if (cachedSchemas && cachedSchemas.length > 0 && targetTypeClean) {
    const cached = cachedSchemas.find(
      (s) => s.type === resolvedFull || s.type === targetTypeClean || s.name === targetTypeClean,
    ) ?? null;
    if (cached) {
      return {
        targetId: target?.id ?? null,
        schema: cached,
        writableProps: (cached.properties ?? []).filter((p) => p.canWrite),
        source: 'cache',
      };
    }
  }

  return { targetId: target?.id ?? null, schema: null, writableProps: [], source: 'none' };
}

export function defaultValueForType(vt: KnownValueType): unknown {
  if (vt === 'bool') return false;
  if (vt === 'vec2') return [0, 0];
  if (vt === 'vec3') return [0, 0, 0];
  if (vt === 'vec4') return [0, 0, 0, 0];
  if (vt === 'quat') return [0, 0, 0, 1];
  if (vt === 'color') return [255, 255, 255, 255];
  if (vt === 'CompositeArmStretchAmount') return 'Full';
  if (vt === 'transform3d') return { pos: [0, 0, 0], rot: [0, 0, 0, 1], scale: [1, 1, 1] };
  return vt === 'string' ? '' : 0;
}

export function cloneJsonValue<T>(value: T): T {
  if (value === null || typeof value !== 'object') return value;
  if (Array.isArray(value)) return value.map((item) => cloneJsonValue(item)) as unknown as T;
  const out: Record<string, unknown> = {};
  for (const [k, v] of Object.entries(value as Record<string, unknown>)) out[k] = cloneJsonValue(v);
  return out as T;
}

export function nextSlotIdForTargetType(
  targetType: string,
  existingSlots: readonly TimelineSlotData[],
  ignoreSlotIdx = -1,
  host?: TimelineHostSchema | null,
): string {
  const clean = targetType.trim();
  const used = new Set<string>();
  existingSlots.forEach((s, idx) => {
    if (idx !== ignoreSlotIdx && s.slotId) used.add(s.slotId);
  });
  if (clean) {
    if (host) {
      const hostSlot = (host.slots ?? []).find((hs) => hs.targetType === clean && hs.slotId && !used.has(hs.slotId));
      if (hostSlot) return hostSlot.slotId;
    }
    let idx = 0;
    while (used.has(`${clean}_${idx}`)) idx++;
    return `${clean}_${idx}`;
  }
  let n = existingSlots.length + 1;
  while (used.has(`slot_${n}`)) n++;
  return `slot_${n}`;
}

export function isAutoGeneratedSlotId(slotId: string, oldTargetType?: string | null): boolean {
  const id = (slotId ?? '').trim();
  if (!id) return true;
  if (/^slot_\d+$/.test(id)) return true;
  const old = (oldTargetType ?? '').trim();
  if (old) {
    const prefix = `${old}_`;
    if (id.startsWith(prefix) && /^\d+$/.test(id.slice(prefix.length))) return true;
  }
  return false;
}

export function createSlot(
  targetType?: string,
  existingSlots: readonly TimelineSlotData[] = [],
  host?: TimelineHostSchema | null,
): TimelineSlotData {
  const cleanTarget = (targetType ?? '').trim();
  return {
    slotId: nextSlotIdForTargetType(cleanTarget, existingSlots, -1, host),
    targetType: cleanTarget,
    tracks: [],
  };
}

export function createPropertyClip(start: number, duration: number, valueType: KnownValueType): PropertyClipData {
  const dur = clampTime(Math.max(0.05, duration), 0.05);
  const v0 = defaultValueForType(valueType);
  const v1 = valueType === 'float' || valueType === 'double' ? 1 : cloneJsonValue(v0);
  const keys: KeyframeData[] = [{ t: 0, v: v0, mode: 'Ease', ease: 'Linear' }, { t: dur, v: v1, mode: 'Ease', ease: 'Linear' }];
  return { start: clampTime(start), duration: dur, clipIn: 0, speed: 1, weight: 1, blend: 'Override', envelope: ensureEnvelope(null), curve: { keys, preWrap: 'Clamp', postWrap: 'Clamp' } };
}

export const createAnimationClip = (start: number, duration = 0.5, clipPath = ''): TimelineAnimationClipData => ({
  clip: toCanonicalAssetPath(clipPath), start: clampTime(start), duration: clampTime(duration, 0),
  clipIn: 0, speed: 1, weight: 1, blend: 'Override', wrap: 'Clamp', envelope: ensureEnvelope(null),
});

export function makeInlineClipKey(slotIdx: number, trackIdx: number, itemIdx: number): string {
  return `${slotIdx}:${trackIdx}:${itemIdx}`;
}

export function makeInlineCurveKey(clipKey: string, animProperty: string): string {
  return `${clipKey}::${animProperty}`;
}

/** Build bidirectional display<->anim time transform aligned with TimelineAnimationTrack.cs:32-78. */
export function createInlineClipTimeTransform(clip: TimelineAnimationClipData): CurveTimeTransform {
  const speed = typeof clip.speed === 'number' && Number.isFinite(clip.speed) ? clip.speed : 1;
  const clipIn = typeof clip.clipIn === 'number' && Number.isFinite(clip.clipIn) ? clip.clipIn : 0;
  const start = typeof clip.start === 'number' && Number.isFinite(clip.start) ? clip.start : 0;
  return {
    toDisplayTime: (animTime: number) => (speed === 0 ? start : start + (animTime - clipIn) / speed),
    toAnimTime: (displayTime: number) => clipIn + (displayTime - start) * speed,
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
  if (field.valueType === 'byte' || field.valueType === 'short' || field.valueType === 'ushort') return 0;
  if (field.valueType === 'json') return undefined;
  return defaultValueForType(field.valueType as KnownValueType);
}

export function restoreNonNullDefaultForField(field: TimelineFieldSchema): unknown {
  if (hasFieldDefault(field) && field.defaultValue !== null && field.defaultValue !== undefined) {
    return cloneJsonValue(field.defaultValue);
  }
  if (field.valueType === 'enum') return field.enumValues?.[0] ?? '';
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
    t: clampTime(t),
  };
}

export function createWindowNode(def: TimelinePolymorphicNodeSchema, start: number, end?: number): TimelineWindowNodeData {
  const s = clampTime(start);
  const e = end !== undefined ? clampTime(Math.max(s, end), s) : clampTime(s + 0.4, s);
  return {
    ...buildDefaultFieldsForNode(def),
    [TIMELINE_POLYMORPHIC_TYPE_KEY]: def.typeId,
    start: s,
    end: e,
  };
}

export function isUniversalNode(def: TimelinePolymorphicNodeSchema): boolean {
  const target = (def.targetFullTypeName ?? '').trim();
  return !target || target === 'System.Object';
}

export function isNodeCompatibleWithSlot(
  def: TimelinePolymorphicNodeSchema,
  slotTargetType: string | null | undefined,
): boolean {
  const clean = (slotTargetType ?? '').trim();
  if (!clean) return true;
  if (isUniversalNode(def)) return true;
  return Array.isArray(def.compatibleTargets) && def.compatibleTargets.includes(clean);
}

export function partitionCompatibleNodes(
  defs: readonly TimelinePolymorphicNodeSchema[],
  slotTargetType: string | null | undefined,
): { compatible: TimelinePolymorphicNodeSchema[]; others: TimelinePolymorphicNodeSchema[] } {
  const clean = (slotTargetType ?? '').trim();
  if (!clean) return { compatible: [...defs], others: [] };
  const compatible: TimelinePolymorphicNodeSchema[] = [];
  const others: TimelinePolymorphicNodeSchema[] = [];
  for (const def of defs) {
    if (isNodeCompatibleWithSlot(def, clean)) compatible.push(def);
    else others.push(def);
  }
  return { compatible, others };
}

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

export type SlotHostBindingStatus =
  | { kind: 'no-host' }
  | { kind: 'bound' }
  | { kind: 'slot-id-mismatch'; expectedSlotIds: string[] }
  | { kind: 'unbound' };

/** Check whether a timeline slot matches the selected host's declared [TimelineProvidesSlot] bindings. */
export function getSlotHostBindingStatus(
  slot: Pick<TimelineSlotData, 'slotId' | 'targetType'>,
  host: TimelineHostSchema | null | undefined,
): SlotHostBindingStatus {
  if (!host) return { kind: 'no-host' };
  const rawTargetType = slot.targetType ?? '';
  const rawSlotId = slot.slotId ?? '';
  if (!rawTargetType.trim()) return { kind: 'unbound' };

  const matchingByType = (host.slots ?? []).filter((s) => s.targetType === rawTargetType);
  if (matchingByType.length === 0) return { kind: 'unbound' };
  if (rawSlotId.trim() && matchingByType.some((s) => s.slotId === rawSlotId)) return { kind: 'bound' };
  return { kind: 'slot-id-mismatch', expectedSlotIds: matchingByType.map((s) => s.slotId) };
}

export interface TargetCategoryFolderNode {
  key: string;
  path: string;
  label: string;
  targets: TimelineTargetSchema[];
  subfolders: TargetCategoryFolderNode[];
}

export interface FlattenedTargetCategoryGroup {
  key: string;
  label: string;
  targets: TimelineTargetSchema[];
}

function toTargetCategoryFolderNode(node: CompressedCategoryFolder<TimelineTargetSchema>): TargetCategoryFolderNode {
  return {
    key: `target-folder:${node.path}`,
    path: node.path,
    label: node.label,
    targets: node.items.slice().sort((a, b) => a.key.localeCompare(b.key)),
    subfolders: node.subfolders.map(toTargetCategoryFolderNode).sort((a, b) => a.label.localeCompare(b.label)),
  };
}

/** Parse TimelineTargetSchema[] into a compressed '/' folder tree matching PropertyPickerTree style. */
export function buildTargetCategoryTree(targets: readonly TimelineTargetSchema[]): TargetCategoryFolderNode[] {
  return buildCompressedCategoryTree(targets, (t) => t.category)
    .map(toTargetCategoryFolderNode)
    .sort((a, b) => a.label.localeCompare(b.label));
}

/** Flatten a target category folder tree into ordered path-labeled groups for menus and Autocomplete. */
export function flattenTargetCategoryTree(
  folders: readonly TargetCategoryFolderNode[],
  parentPrefix = '',
): FlattenedTargetCategoryGroup[] {
  const out: FlattenedTargetCategoryGroup[] = [];
  for (const folder of folders) {
    const displayLabel = parentPrefix ? `${parentPrefix} / ${folder.label}` : folder.label;
    if (folder.targets.length > 0) {
      out.push({ key: folder.key, label: displayLabel, targets: folder.targets });
    }
    if (folder.subfolders.length > 0) {
      out.push(...flattenTargetCategoryTree(folder.subfolders, displayLabel));
    }
  }
  return out;
}

export interface TimelineHostTreeNode {
  host: TimelineHostSchema;
  children: TimelineHostTreeNode[];
}

/** Build a C# inheritance tree of hosts using baseHostFullTypeName. */
export function buildHostInheritanceTree(hosts: readonly TimelineHostSchema[]): TimelineHostTreeNode[] {
  const nodeByFullName = new Map<string, TimelineHostTreeNode>();
  for (const host of hosts) {
    nodeByFullName.set(host.fullTypeName, { host, children: [] });
  }
  const roots: TimelineHostTreeNode[] = [];
  for (const host of hosts) {
    const node = nodeByFullName.get(host.fullTypeName)!;
    const parent = host.baseHostFullTypeName ? nodeByFullName.get(host.baseHostFullTypeName) : undefined;
    if (parent && parent !== node) parent.children.push(node);
    else roots.push(node);
  }
  const sortRecursive = (list: TimelineHostTreeNode[]) => {
    list.sort((a, b) => a.host.typeName.localeCompare(b.host.typeName) || a.host.fullTypeName.localeCompare(b.host.fullTypeName));
    for (const item of list) sortRecursive(item.children);
  };
  sortRecursive(roots);
  return roots;
}

/** Filter a host inheritance tree by class name / summary, keeping ancestor paths of matched descendants. */
export function filterHostInheritanceTree(nodes: readonly TimelineHostTreeNode[], rawQuery: string): TimelineHostTreeNode[] {
  const q = rawQuery.trim().toLowerCase();
  if (!q) return nodes as TimelineHostTreeNode[];
  const out: TimelineHostTreeNode[] = [];
  for (const node of nodes) {
    const selfMatch = node.host.typeName.toLowerCase().includes(q)
      || node.host.fullTypeName.toLowerCase().includes(q)
      || (node.host.summary ?? '').toLowerCase().includes(q);
    const filteredChildren = filterHostInheritanceTree(node.children, q);
    if (selfMatch || filteredChildren.length > 0) {
      out.push({ host: node.host, children: selfMatch ? node.children : filteredChildren });
    }
  }
  return out;
}

export interface NodeCategoryGroup {
  category: string;
  items: TimelinePolymorphicNodeSchema[];
}

/** Group polymorphic event/window nodes by category (alphabetical). */
export function groupNodesByCategory(nodes: readonly TimelinePolymorphicNodeSchema[]): NodeCategoryGroup[] {
  const byCategory = new Map<string, TimelinePolymorphicNodeSchema[]>();
  for (const node of nodes) {
    const cat = (node.category ?? '').trim() || 'General';
    let list = byCategory.get(cat);
    if (!list) {
      list = [];
      byCategory.set(cat, list);
    }
    list.push(node);
  }
  return Array.from(byCategory.entries())
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([category, items]) => ({ category, items }));
}
