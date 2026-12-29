export type Vec2 = [number, number];
export type Vec3 = [number, number, number];
export type Vec4 = [number, number, number, number];
export type Quat = [number, number, number, number];
export type ColorRgba = [number, number, number, number];
export interface Transform3D { pos: Vec3; rot: Quat; scale: Vec3; }

export type WrapMode = 'Clamp' | 'Loop' | 'PingPong';
export type CurveInterpolation = 'Step' | 'Ease' | 'Hermite';
export type EaseType = 'Linear' | 'InQuad' | 'OutQuad' | 'InOutQuad' | 'InCubic' | 'OutCubic' | 'InOutCubic' | 'SmoothStep' | 'Bell';
export type ClipBlendMode = 'Override' | 'Additive';
export type TransitionMode = 'CrossFade' | 'Inertialize';
export type CompositeArmStretchAmount = 'Full' | 'ThreeQuarters' | 'Quarter' | 'None';
export const COMPOSITE_ARM_STRETCH_VALUES: readonly CompositeArmStretchAmount[] = ['Full', 'ThreeQuarters', 'Quarter', 'None'];

export type KnownValueType =
  | 'bool' | 'int' | 'float' | 'double' | 'string' | 'angle'
  | 'vec2' | 'vec3' | 'vec4' | 'quat' | 'color' | 'transform3d'
  | 'CompositeArmStretchAmount' | (string & {});

// .skel (Runtime/Animation/Serialization/SkeletonData.cs)
export interface SkeletonBoneData { Name: string; Parent: string | null; Length: number; Rest: Transform3D; }
export interface SkeletonSocketData { Name: string; Bone: string; Offset: Transform3D; }
export interface SkeletonData { version?: number; Name: string; Bones: SkeletonBoneData[]; Sockets: SkeletonSocketData[]; }

// .anim (Runtime/Animation/AnimationClip.cs & Curves/*.cs)
export interface KeyframeData<T = unknown> { t: number; v: T; mode: CurveInterpolation; ease?: EaseType; in?: T; out?: T; }
export interface AnimationCurveData<T = unknown> { keys: KeyframeData<T>[]; preWrap: WrapMode; postWrap: WrapMode; }
export interface AnimationTrackData<T = unknown> { type: KnownValueType; property: string; curve: AnimationCurveData<T>; }
export interface AnimationClipData { version?: number; name: string; wrap: WrapMode; duration: number; tracks: AnimationTrackData[]; }

// .timeline (Runtime/Timeline/Serialization/TimelineData.cs & Tracks/*.cs)
export interface BlendEnvelopeData { easeIn: number; easeOut: number; easeInType: EaseType; easeOutType: EaseType; }
export interface TimelineEventNodeData { $type?: string; type?: string; t: number; [key: string]: unknown; }
export interface TimelineEventTrackData { kind: 'event'; name: string; target?: string | null; muted: boolean; events: TimelineEventNodeData[]; }
export interface TimelineWindowNodeData { $type?: string; type?: string; start: number; end: number; [key: string]: unknown; }
export interface TimelineWindowTrackData { kind: 'window'; name: string; target?: string | null; muted: boolean; windows: TimelineWindowNodeData[]; }
export interface TimelineAnimationClipData {
  clip: string; start: number; duration: number; clipIn: number; speed: number; weight: number;
  blend: ClipBlendMode; wrap: WrapMode; envelope: BlendEnvelopeData;
}
export interface TimelineAnimationTrackData {
  kind: 'animation'; name: string; target?: string | null; muted: boolean; layer: number; blend: ClipBlendMode;
  mask?: string[] | null; fadeIn: number; fadeOut: number; ease: EaseType; transition: TransitionMode;
  clips: TimelineAnimationClipData[];
}
export type TimelineTrackData =
  | TimelineEventTrackData | TimelineWindowTrackData | TimelineAnimationTrackData;
export interface TimelineInputData { id: string; type: string; tracks: TimelineTrackData[]; }
export interface TimelineData { name: string; duration?: number; wrap: WrapMode; tracks: TimelineTrackData[]; inputs: TimelineInputData[]; }

export interface TimelineGlobalTargetSchema {
  typeName: string;
  fullTypeName: string;
}

export interface TimelineInputMemberSchema {
  key: string;
  leafTypeName: string;
  leafFullTypeName: string;
  isAnimationRuntime: boolean;
  summary: string | null;
}

export interface TimelineInputSchema {
  typeId: string;
  defaultId: string;
  baseTypeId: string | null;
  resetOnComplete: boolean;
  typeName: string;
  fullTypeName: string;
  summary: string | null;
  members: TimelineInputMemberSchema[];
}

export type TimelineFieldValueType =
  | 'bool' | 'byte' | 'short' | 'ushort' | 'int' | 'float' | 'double' | 'string'
  | 'vec2' | 'dir2' | 'vec3' | 'vec4' | 'color' | 'enum'
  | 'soundRef' | 'projectileRef' | 'json' | (string & {});

export interface ContentRefOption {
  id: string;
  label: string;
  summary?: string | null;
}

export interface ContentRefCatalog {
  vanillaSounds: ContentRefOption[];
  modSounds: ContentRefOption[];
  vanillaProjectiles: ContentRefOption[];
  modProjectiles: ContentRefOption[];
}

export interface TimelineFieldSchema {
  name: string;
  valueType: TimelineFieldValueType;
  nullable: boolean;
  enumValues: string[] | null;
  hasDefault?: boolean;
  defaultValue?: unknown;
  summary: string | null;
}

export interface TimelinePolymorphicNodeSchema {
  typeId: string;
  typeName: string;
  category: string;
  isGlobalCompatible: boolean;
  compatibleMembers: string[];
  targetTypeNames: string[];
  summary: string | null;
  fields: TimelineFieldSchema[];
}

export interface TimelinePropertyMemberSchema {
  name: string;
  valueType: string;
  canRead: boolean;
  canWrite: boolean;
  declaringType?: string;
}

export interface TimelinePropertyHostSchema {
  typeName: string;
  fullTypeName: string;
  category: string;
  properties: TimelinePropertyMemberSchema[];
}

export interface TimelineEditorSchema {
  globalTarget: TimelineGlobalTargetSchema;
  inputs: TimelineInputSchema[];
  events: TimelinePolymorphicNodeSchema[];
  windows: TimelinePolymorphicNodeSchema[];
  properties: TimelinePropertyHostSchema[];
}

export type TimelineSchemaStatus = 'ready' | 'not_built' | 'error';

export interface TimelineSchemaSnapshot {
  status: TimelineSchemaStatus;
  message: string | null;
  generatedAtUtc: string | null;
  schema: TimelineEditorSchema | null;
}

export type AssetKind = 'skel' | 'anim' | 'timeline';
export type AssetDocument = SkeletonData | AnimationClipData | TimelineData;
export type AssetTemplate = 'empty' | 'vanillaPlayer';
export interface AssetTreeNode { name: string; path: string; isDir: boolean; kind?: AssetKind | null; children?: AssetTreeNode[]; }
export interface WorkspaceInfo { rootPath: string; assetsRoot?: string; name?: string; }

export function inferAssetKind(path: string | null | undefined): AssetKind | null {
  if (!path) return null;
  const lower = path.toLowerCase();
  if (lower.endsWith('.skel')) return 'skel';
  if (lower.endsWith('.anim')) return 'anim';
  if (lower.endsWith('.timeline')) return 'timeline';
  return null;
}
