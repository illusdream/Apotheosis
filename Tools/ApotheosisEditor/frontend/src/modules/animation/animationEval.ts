import type {
  AnimationClipData, AnimationTrackData, EaseType, KeyframeData, KnownValueType,
  Quat, SkeletonData, Vec2, Vec3, Vec4, WrapMode,
} from '../../types/assets';
import {
  IDENTITY_MAT4, mulMat4, normalizeTransform, quatFromEuler, quatNormalize, quatToEuler, transformToMatrix, type Mat4,
} from '../skeleton/skeletonMath';
import { frameToSec, secToFrame } from '../../utils/frameTime';
import { reorderArray } from '../../utils/reorder';

export type SafeWrapMode = 'Clamp' | 'Loop';
export type UiInterpMode = 'Linear' | 'Step' | 'Cubic' | 'Ease';
export interface KeyRef { trackIndex: number; keyIndex: number; }
export interface SummaryKeyCluster { time: number; refs: KeyRef[]; }

export interface EvaluatedBone2D {
  name: string; parent: string | null; length: number; matrix: Mat4; parentMatrix: Mat4;
  wx: number; wy: number; wRot: number; sx: number; sy: number; tipX: number; tipY: number;
  localPos: Vec3; localRot: number; localScale: Vec3;
  parentWRot: number; parentSx: number; parentSy: number;
}
export interface EvaluatedSocket2D { name: string; bone: string; wx: number; wy: number; }
export interface EvaluatedPose2D { bones: EvaluatedBone2D[]; byName: Map<string, EvaluatedBone2D>; sockets: EvaluatedSocket2D[]; }

export const RAD_TO_DEG = 180 / Math.PI;
export const DEG_TO_RAD = Math.PI / 180;
export const EASE_TYPES: readonly EaseType[] = ['Linear', 'InQuad', 'OutQuad', 'InOutQuad', 'InCubic', 'OutCubic', 'InOutCubic', 'SmoothStep', 'Bell'];

const TYPE_COLORS: Record<string, string> = {
  float: '#3F51B5', double: '#3F51B5', int: '#5C6BC0', angle: '#F57C00',
  vec2: '#009688', vec3: '#00897B', vec4: '#00796B', quat: '#EF6C00', color: '#D81B60',
  bool: '#7E57C2', string: '#607D8B', CompositeArmStretchAmount: '#0288D1',
};

export const trackColor = (type: string): string => TYPE_COLORS[type] ?? '#607D8B';
export const normalizeWrap = (w?: WrapMode | string): SafeWrapMode => (w === 'Loop' || w === 'PingPong' ? 'Loop' : 'Clamp');
export const asNum = (v: unknown, fb = 0): number => { const n = Number(v); return Number.isFinite(n) ? n : fb; };
export const asVec = (v: unknown, len: number, fb = 0): number[] => Array.from({ length: len }, (_, i) => (Array.isArray(v) ? asNum(v[i], fb) : fb));

export function quatToEulerRad(q: unknown): Vec3 {
  if (!Array.isArray(q) || q.length < 4) return [0, 0, 0];
  return quatToEuler(quatNormalize([asNum(q[0], 0), asNum(q[1], 0), asNum(q[2], 0), asNum(q[3], 1)]));
}
export function quatToAngleZ(q: unknown): number { return quatToEulerRad(q)[2]; }
export function angleZToQuat(rad: number): Quat { return quatNormalize([0, 0, Math.sin(rad * 0.5), Math.cos(rad * 0.5)]); }

export function defaultValueForType(type: KnownValueType): unknown {
  if (type === 'bool') return false;
  if (type === 'vec2') return [0, 0] as Vec2;
  if (type === 'vec3') return [0, 0, 0] as Vec3;
  if (type === 'vec4') return [0, 0, 0, 0] as Vec4;
  if (type === 'quat') return [0, 0, 0, 1] as Quat;
  if (type === 'color') return [255, 255, 255, 255];
  if (type === 'CompositeArmStretchAmount') return 'Full';
  return type === 'string' ? '' : 0;
}

export function evaluateEase(ease: EaseType | undefined, rawT: number): number {
  const t = !(rawT > 0) ? 0 : rawT >= 1 ? 1 : rawT;
  switch (ease) {
    case 'InQuad': return t * t;
    case 'OutQuad': { const i = 1 - t; return 1 - i * i; }
    case 'InOutQuad': return t < 0.5 ? 2 * t * t : 1 - ((-2 * t + 2) ** 2) * 0.5;
    case 'InCubic': return t * t * t;
    case 'OutCubic': { const i = 1 - t; return 1 - i * i * i; }
    case 'InOutCubic': return t < 0.5 ? 4 * t * t * t : 1 - ((-2 * t + 2) ** 3) * 0.5;
    case 'SmoothStep': return t * t * (3 - 2 * t);
    case 'Bell': return t <= 0 || t >= 1 ? 0 : Math.sin(t * Math.PI);
    default: return t;
  }
}

function wrapCurveTime(time: number, first: number, last: number, pre?: WrapMode, post?: WrapMode): number {
  const dur = last - first;
  if (!(dur > 0) || !Number.isFinite(time)) return first;
  if (time < first) return normalizeWrap(pre) === 'Loop' ? first + (((time - first) % dur) + dur) % dur : first;
  if (time > last) return normalizeWrap(post) === 'Loop' ? first + (((time - first) % dur) + dur) % dur : last;
  return time;
}

function wrapSignedRadians(rad: number): number {
  if (!Number.isFinite(rad)) return 0;
  const twoPi = Math.PI * 2;
  let wrapped = (rad + Math.PI) % twoPi;
  if (wrapped <= 0) wrapped += twoPi;
  return wrapped - Math.PI;
}

function shortestDeltaRadians(fromRad: number, toRad: number): number {
  if (!Number.isFinite(fromRad) || !Number.isFinite(toRad)) return 0;
  return wrapSignedRadians(toRad - fromRad);
}

function hermite(v0: number, m0: number, v1: number, m1: number, dt: number, u: number): number {
  const u2 = u * u, u3 = u2 * u;
  return (2 * u3 - 3 * u2 + 1) * v0 + (u3 - 2 * u2 + u) * dt * m0 + (-2 * u3 + 3 * u2) * v1 + (u3 - u2) * dt * m1;
}

function normQuat(q: number[]): Quat {
  const len = Math.hypot(q[0], q[1], q[2], q[3]);
  return len > 1e-6 ? [q[0] / len, q[1] / len, q[2] / len, q[3] / len] : [0, 0, 0, 1];
}

function slerpQuat(fromRaw: number[], toRaw: number[], t: number): Quat {
  const from = normQuat(fromRaw);
  let to = normQuat(toRaw);
  let dot = from[0] * to[0] + from[1] * to[1] + from[2] * to[2] + from[3] * to[3];
  if (dot < 0) {
    to = [-to[0], -to[1], -to[2], -to[3]];
    dot = -dot;
  }
  if (dot > 0.9999) {
    return normQuat([from[0] + (to[0] - from[0]) * t, from[1] + (to[1] - from[1]) * t, from[2] + (to[2] - from[2]) * t, from[3] + (to[3] - from[3]) * t]);
  }
  const theta = Math.acos(Math.max(-1, Math.min(1, dot)));
  const sinTheta = Math.sin(theta);
  const wa = Math.sin((1 - t) * theta) / sinTheta;
  const wb = Math.sin(t * theta) / sinTheta;
  return normQuat([from[0] * wa + to[0] * wb, from[1] * wa + to[1] * wb, from[2] * wa + to[2] * wb, from[3] * wa + to[3] * wb]);
}

export function evaluateTrack(track: AnimationTrackData, rawTime: number): unknown {
  const keys = track.curve?.keys;
  const vt = track.type;
  const normVal = (v: unknown) => (vt === 'int' ? Math.round(asNum(v)) : vt === 'quat' ? normQuat(asVec(v, 4)) : v);
  if (!keys?.length) return defaultValueForType(vt);
  if (keys.length === 1) return normVal(keys[0].v);

  const first = keys[0].t, last = keys[keys.length - 1].t;
  const t = wrapCurveTime(rawTime, first, last, track.curve.preWrap, track.curve.postWrap);
  if (t <= first) return normVal(keys[0].v);
  if (t >= last) return normVal(keys[keys.length - 1].v);

  let lo = 0, hi = keys.length - 1;
  while (lo + 1 < hi) { const m = (lo + hi) >> 1; if (keys[m].t <= t) lo = m; else hi = m; }
  const k0 = keys[lo], k1 = keys[hi], dt = k1.t - k0.t;
  if (!(dt > 0) || k0.mode === 'Step') return normVal(k0.v);

  const u = (t - k0.t) / dt;
  if (k0.mode === 'Hermite') {
    if (vt === 'float' || vt === 'double') {
      return hermite(asNum(k0.v), asNum(k0.out), asNum(k1.v), asNum(k1.in), dt, u);
    }
    if (vt === 'angle') {
      // 对齐 Runtime AngleCurveEvaluator：先按最短弧展开终点再执行 Hermite，最后折返至 (-pi, pi]。
      const start = asNum(k0.v);
      const target = start + shortestDeltaRadians(start, asNum(k1.v));
      return wrapSignedRadians(hermite(start, asNum(k0.out), target, asNum(k1.in), dt, u));
    }
    if (vt === 'quat') {
      // 对齐 Runtime QuaternionCurveEvaluator：先归一化，点积为负时同步翻转终点与入切线。
      const a = normQuat(asVec(k0.v, 4));
      let b = normQuat(asVec(k1.v, 4));
      const mo = asVec(k0.out, 4);
      let mi = asVec(k1.in, 4);
      if (a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3] < 0) {
        b = [-b[0], -b[1], -b[2], -b[3]];
        mi = [-mi[0], -mi[1], -mi[2], -mi[3]];
      }
      return normQuat(a.map((av, i) => hermite(av, mo[i], b[i], mi[i], dt, u)));
    }
    if (vt === 'vec2' || vt === 'vec3' || vt === 'vec4' || vt === 'color') {
      const len = vt === 'vec2' ? 2 : vt === 'vec3' ? 3 : 4;
      const a = asVec(k0.v, len), b = asVec(k1.v, len), mo = asVec(k0.out, len), mi = asVec(k1.in, len);
      const out = a.map((av, i) => hermite(av, mo[i], b[i], mi[i], dt, u));
      return vt === 'color' ? out.map((c) => Math.max(0, Math.min(255, Math.round(c)))) : out;
    }
    // 离散类型（含 int / bool / string / enum）对齐 DiscreteCurveEvaluator：u < 0.5 取前值否则取后值。
    return normVal(u < 0.5 ? k0.v : k1.v);
  }

  const e = evaluateEase(k0.ease, u);
  if (vt === 'float' || vt === 'double') {
    return asNum(k0.v) + (asNum(k1.v) - asNum(k0.v)) * e;
  }
  if (vt === 'angle') {
    const a = asNum(k0.v), b = asNum(k1.v);
    return wrapSignedRadians(a + shortestDeltaRadians(a, b) * e);
  }
  if (vt === 'vec2' || vt === 'vec3' || vt === 'vec4' || vt === 'color') {
    const len = vt === 'vec2' ? 2 : vt === 'vec3' ? 3 : 4;
    const a = asVec(k0.v, len), b = asVec(k1.v, len);
    const out = a.map((av, i) => av + (b[i] - av) * e);
    return vt === 'color' ? out.map((c) => Math.max(0, Math.min(255, Math.round(c)))) : out;
  }
  if (vt === 'quat') {
    return slerpQuat(asVec(k0.v, 4), asVec(k1.v, 4), e);
  }
  return normVal(e < 0.5 ? k0.v : k1.v);
}

export function evaluateSkeletonPose(
  skel: SkeletonData, clip: AnimationClipData, time: number,
  mutedTracks: Record<string, boolean>, soloTrack: string | null,
): EvaluatedPose2D {
  const vals = new Map<string, { type: KnownValueType; value: unknown }>();
  for (const tr of clip.tracks ?? []) {
    if (soloTrack ? tr.property !== soloTrack : mutedTracks[tr.property]) continue;
    vals.set(tr.property, { type: tr.type, value: evaluateTrack(tr, time) });
  }
  const rawByName = new Map(skel.Bones.map((b) => [b.Name, b]));
  const byName = new Map<string, EvaluatedBone2D>();
  const visiting = new Set<string>();

  const solve = (name: string): EvaluatedBone2D | null => {
    const cached = byName.get(name);
    if (cached) return cached;
    const b = rawByName.get(name);
    if (!b || visiting.has(name)) return null;
    visiting.add(name);
    const p = b.Parent ? solve(b.Parent) : null;
    const rest = normalizeTransform(b.Rest);
    const posE = vals.get(`${b.Name}.Position`), rotE = vals.get(`${b.Name}.Rotation`), sclE = vals.get(`${b.Name}.Scale`);
    const localPos = (posE ? asVec(posE.value, 3, 0) : rest.pos) as Vec3;
    const localScale = (sclE ? asVec(sclE.value, 3, 1) : rest.scale) as Vec3;
    const localRotQuat: Quat = rotE
      ? (rotE.type === 'quat' ? normQuat(asVec(rotE.value, 4, 0)) : angleZToQuat(asNum(rotE.value)))
      : rest.rot;
    const localRot = quatToAngleZ(localRotQuat);

    // 复用与 Runtime SkeletonPose.cs 一致的 4x4 矩阵前向运动学 (S * R * T) * parentMatrix，避免非均匀缩放下 Z 轴旋转改变骨长
    const parentMatrix = p ? p.matrix : IDENTITY_MAT4;
    const localMatrix = transformToMatrix({ pos: localPos, rot: localRotQuat, scale: localScale });
    const matrix = p ? mulMat4(localMatrix, parentMatrix) : localMatrix;
    const len = Number.isFinite(b.Length) ? b.Length : 0;
    const wx = matrix[12], wy = matrix[13];
    const bone: EvaluatedBone2D = {
      name: b.Name, parent: b.Parent, length: len, matrix, parentMatrix,
      wx, wy, wRot: Math.atan2(matrix[1], matrix[0]),
      sx: Math.hypot(matrix[0], matrix[1]), sy: Math.hypot(matrix[4], matrix[5]),
      tipX: matrix[0] * len + wx, tipY: matrix[1] * len + wy,
      localPos, localRot, localScale,
      parentWRot: p?.wRot ?? 0, parentSx: p?.sx ?? 1, parentSy: p?.sy ?? 1,
    };
    visiting.delete(name);
    byName.set(name, bone);
    return bone;
  };

  const bones = skel.Bones.map((b) => solve(b.Name)).filter((b): b is EvaluatedBone2D => b !== null);
  const sockets: EvaluatedSocket2D[] = [];
  for (const sock of skel.Sockets ?? []) {
    const b = byName.get(sock.Bone);
    if (!b) continue;
    const sm = mulMat4(transformToMatrix(sock.Offset), b.matrix);
    sockets.push({ name: sock.Name, bone: sock.Bone, wx: sm[12], wy: sm[13] });
  }
  return { bones, byName, sockets };
}

export function getNumericChannels(type: KnownValueType): Array<{ label: string; color: string }> {
  switch (type) {
    case 'float': case 'double': case 'int': return [{ label: 'V', color: '#3F51B5' }];
    case 'angle': return [{ label: 'Deg', color: '#F57C00' }];
    case 'quat': return [{ label: 'RotX°', color: '#3F51B5' }, { label: 'RotY°', color: '#009688' }, { label: 'RotZ°', color: '#F57C00' }];
    case 'vec2': return [{ label: 'X', color: '#3F51B5' }, { label: 'Y', color: '#009688' }];
    case 'vec3': return [{ label: 'X', color: '#3F51B5' }, { label: 'Y', color: '#009688' }, { label: 'Z', color: '#F57C00' }];
    case 'vec4': return [{ label: 'X', color: '#3F51B5' }, { label: 'Y', color: '#009688' }, { label: 'Z', color: '#F57C00' }, { label: 'W', color: '#7E57C2' }];
    case 'color': return [{ label: 'R', color: '#F57C00' }, { label: 'G', color: '#009688' }, { label: 'B', color: '#3F51B5' }, { label: 'A', color: '#616161' }];
    default: return [];
  }
}

export function readChannelValue(type: KnownValueType, v: unknown, ch: number): number {
  if (type === 'angle') return asNum(v) * RAD_TO_DEG;
  if (type === 'quat') {
    const euler = quatToEulerRad(v);
    return (euler[ch] ?? euler[2]) * RAD_TO_DEG;
  }
  return type === 'vec2' || type === 'vec3' || type === 'vec4' || type === 'color' ? (Array.isArray(v) ? asNum(v[ch]) : 0) : asNum(v);
}

export function writeChannelValue(type: KnownValueType, prev: unknown, ch: number, num: number): unknown {
  if (type === 'int') return Math.round(num);
  if (type === 'angle') return num * DEG_TO_RAD;
  if (type === 'quat') {
    const euler = quatToEulerRad(prev);
    const idx = ch >= 0 && ch <= 2 ? ch : 2;
    euler[idx] = num * DEG_TO_RAD;
    return quatFromEuler(euler[0], euler[1], euler[2]);
  }
  if (type === 'vec2' || type === 'vec3' || type === 'vec4' || type === 'color') {
    const arr = asVec(prev, type === 'vec2' ? 2 : type === 'vec3' ? 3 : 4);
    arr[ch] = type === 'color' ? Math.max(0, Math.min(255, Math.round(num))) : num;
    return arr;
  }
  return num;
}

// Convert quaternion derivative dq to [drx/dt, dry/dt, drz/dt] (rad/s) for Qz * Qy * Qx Euler convention.
function quatTangentToEulerRates(q: Quat, dq: number[]): Vec3 {
  const [qx, qy, qz, qw] = q;
  const [dx, dy, dz, dw] = dq;
  const wx = 2 * (dx * qw - dw * qx - dy * qz + dz * qy);
  const wy = 2 * (dy * qw - dw * qy + dx * qz - dz * qx);
  const wz = 2 * (dz * qw - dw * qz - dx * qy + dy * qx);
  const [, ry, rz] = quatToEuler(q);
  const cz = Math.cos(rz), sz = Math.sin(rz), cy = Math.cos(ry), sy = Math.sin(ry);
  const dry = -sz * wx + cz * wy;
  const drx = Math.abs(cy) > 1e-4 ? (cz * wx + sz * wy) / cy : 0;
  const drz = wz + sy * drx;
  return [drx, dry, drz];
}

// Convert Euler angular rates [drx/dt, dry/dt, drz/dt] (rad/s) back to quaternion derivative dq.
function eulerRatesToQuatTangent(q: Quat, rates: Vec3): Quat {
  const [qx, qy, qz, qw] = q;
  const [, ry, rz] = quatToEuler(q);
  const cz = Math.cos(rz), sz = Math.sin(rz), cy = Math.cos(ry), sy = Math.sin(ry);
  const [drx, dry, drz] = rates;
  const wx = cz * cy * drx - sz * dry;
  const wy = sz * cy * drx + cz * dry;
  const wz = -sy * drx + drz;
  return [
    Number((0.5 * (wx * qw + wy * qz - wz * qy)).toFixed(5)),
    Number((0.5 * (-wx * qz + wy * qw + wz * qx)).toFixed(5)),
    Number((0.5 * (wx * qy - wy * qx + wz * qw)).toFixed(5)),
    Number((0.5 * (-wx * qx - wy * qy - wz * qz)).toFixed(5)),
  ];
}

export function readChannelTangent(type: KnownValueType, tan: unknown, ch: number, keyValue?: unknown): number {
  if (type === 'angle') return asNum(tan) * RAD_TO_DEG;
  if (type === 'quat') {
    const q = normQuat(asVec(keyValue, 4));
    const rates = quatTangentToEulerRates(q, asVec(tan, 4, 0));
    return (rates[ch] ?? rates[2]) * RAD_TO_DEG;
  }
  return type === 'vec2' || type === 'vec3' || type === 'vec4' || type === 'color' ? (Array.isArray(tan) ? asNum(tan[ch]) : 0) : asNum(tan);
}

export function writeChannelTangent(type: KnownValueType, prev: unknown, ch: number, slope: number, keyValue?: unknown): unknown {
  if (type === 'int') return Math.round(slope);
  if (type === 'angle') return slope * DEG_TO_RAD;
  if (type === 'quat') {
    const q = normQuat(asVec(keyValue, 4));
    const rates = quatTangentToEulerRates(q, asVec(prev, 4, 0));
    const idx = ch >= 0 && ch <= 2 ? ch : 2;
    rates[idx] = slope * DEG_TO_RAD;
    return eulerRatesToQuatTangent(q, rates);
  }
  if (type === 'vec2' || type === 'vec3' || type === 'vec4' || type === 'color') {
    const arr = asVec(prev, type === 'vec2' ? 2 : type === 'vec3' ? 3 : 4);
    arr[ch] = slope;
    return arr;
  }
  return slope;
}

export const toUiInterpMode = (k: KeyframeData): UiInterpMode => (k.mode === 'Step' ? 'Step' : k.mode === 'Hermite' ? 'Cubic' : (!k.ease || k.ease === 'Linear' ? 'Linear' : 'Ease'));

export function applyUiInterpMode(key: KeyframeData, ui: UiInterpMode, type?: KnownValueType): KeyframeData {
  const cleanInt = (next: KeyframeData): KeyframeData => {
    if (type !== 'int') return next;
    const { in: _in, out: _out, ...rest } = next;
    return { ...rest, v: Math.round(asNum(rest.v)) };
  };
  if (ui === 'Step') return cleanInt({ ...key, mode: 'Step', ease: undefined });
  if (ui === 'Cubic') return cleanInt({ ...key, mode: 'Hermite', ease: undefined });
  if (ui === 'Linear') return cleanInt({ ...key, mode: 'Ease', ease: 'Linear' });
  return cleanInt({ ...key, mode: 'Ease', ease: key.ease && key.ease !== 'Linear' ? key.ease : 'InOutQuad' });
}

export function collectSummaryClusters(clip: AnimationClipData, eps = 1e-4): SummaryKeyCluster[] {
  const flat: Array<{ time: number; ref: KeyRef }> = [];
  (clip.tracks ?? []).forEach((tr, ti) => (tr.curve?.keys ?? []).forEach((k, ki) => flat.push({ time: k.t, ref: { trackIndex: ti, keyIndex: ki } })));
  flat.sort((a, b) => a.time - b.time);
  const out: SummaryKeyCluster[] = [];
  for (const item of flat) {
    const last = out[out.length - 1];
    if (last && Math.abs(last.time - item.time) <= eps) last.refs.push(item.ref);
    else out.push({ time: item.time, refs: [item.ref] });
  }
  return out;
}

export function upsertTrackKeyframe(
  clip: AnimationClipData, property: string, type: KnownValueType, rawTime: number, value: unknown,
): { nextClip: AnimationClipData; trackIndex: number; keyIndex: number } {
  const targetFrame = secToFrame(rawTime);
  const t = frameToSec(targetFrame);
  const tracks = [...(clip.tracks ?? [])];
  let trackIndex = tracks.findIndex((tr) => tr.property === property);
  if (trackIndex < 0) {
    trackIndex = tracks.length;
    tracks.push({ type, property, curve: { keys: [], preWrap: 'Clamp', postWrap: 'Clamp' } });
  }
  const tr = tracks[trackIndex], rawKeys = tr.curve?.keys ?? [];
  const exist = rawKeys.findIndex((k) => secToFrame(k.t) === targetFrame);
  let nk: KeyframeData;
  if (exist >= 0) {
    nk = { ...rawKeys[exist], t, v: value };
  } else {
    const discrete = type === 'bool' || type === 'int' || type === 'string' || type === 'CompositeArmStretchAmount';
    nk = { t, v: value, mode: discrete ? 'Step' : 'Ease', ...(discrete ? {} : { ease: 'InOutQuad' as const }) };
  }
  // Overwrite any existing key(s) on targetFrame so each track keeps at most 1 key per integer frame.
  const keys = rawKeys.filter((k) => secToFrame(k.t) !== targetFrame);
  keys.push(nk);
  keys.sort((a, b) => a.t - b.t);
  const keyIndex = keys.indexOf(nk);
  tracks[trackIndex] = { ...tr, curve: { ...(tr.curve ?? { preWrap: 'Clamp', postWrap: 'Clamp' }), keys } };
  const nextDuration = typeof clip.duration === 'number' && clip.duration > 0 ? Math.max(clip.duration, t) : clip.duration;
  return { nextClip: { ...clip, duration: nextDuration, tracks }, trackIndex, keyIndex };
}

function groupRefs(refs: KeyRef[]): Map<number, Set<number>> {
  const map = new Map<number, Set<number>>();
  for (const r of refs) { const s = map.get(r.trackIndex) ?? new Set<number>(); s.add(r.keyIndex); map.set(r.trackIndex, s); }
  return map;
}

export function moveKeyframesByDelta(clip: AnimationClipData, refs: KeyRef[], deltaFrames: number): { nextClip: AnimationClipData; nextRefs: KeyRef[] } {
  const df = Math.round(deltaFrames);
  const byTrack = groupRefs(refs), nextRefs: KeyRef[] = [];
  const tracks = (clip.tracks ?? []).map((tr, ti) => {
    const set = byTrack.get(ti);
    if (!set) return tr;
    const rawKeys = tr.curve?.keys ?? [];
    const byFrame = new Map<number, { moved: boolean; key: KeyframeData }>();
    // Seed unmoved keys first, then apply moved keys so dragged keys overwrite same-frame collisions.
    for (let ki = 0; ki < rawKeys.length; ki++) {
      if (set.has(ki)) continue;
      const k = rawKeys[ki];
      byFrame.set(secToFrame(k.t), { moved: false, key: k });
    }
    for (let ki = 0; ki < rawKeys.length; ki++) {
      if (!set.has(ki)) continue;
      const k = rawKeys[ki];
      const targetFrame = Math.max(0, secToFrame(k.t) + df);
      byFrame.set(targetFrame, { moved: true, key: { ...k, t: frameToSec(targetFrame) } });
    }
    const merged = Array.from(byFrame.entries())
      .sort((a, b) => a[0] - b[0])
      .map(([, entry]) => entry);
    merged.forEach((x, ki) => { if (x.moved) nextRefs.push({ trackIndex: ti, keyIndex: ki }); });
    return { ...tr, curve: { ...tr.curve, keys: merged.map((x) => x.key) } };
  });
  return { nextClip: { ...clip, tracks }, nextRefs };
}

export function deleteKeyframes(clip: AnimationClipData, refs: KeyRef[]): AnimationClipData {
  const byTrack = groupRefs(refs);
  return {
    ...clip,
    tracks: (clip.tracks ?? []).map((tr, ti) => {
      const set = byTrack.get(ti);
      return set ? { ...tr, curve: { ...tr.curve, keys: (tr.curve?.keys ?? []).filter((_, ki) => !set.has(ki)) } } : tr;
    }),
  };
}

/** Reorder property tracks within an AnimationClipData using standard insertSlot (0..tracks.length) semantics. */
export function reorderAnimationTracks(
  clip: AnimationClipData,
  fromIdx: number,
  insertSlot: number,
): { nextClip: AnimationClipData; finalIdx: number; indexMap: number[] } | null {
  const res = reorderArray(clip.tracks ?? [], fromIdx, insertSlot);
  if (!res) return null;
  return {
    nextClip: { ...clip, tracks: res.next },
    finalIdx: res.finalIdx,
    indexMap: res.indexMap,
  };
}

/** Remap keyframe references after animation track reordering via bijective `indexMap[oldTrackIdx] = newTrackIdx`. */
export function remapKeyRefsByTrackMap(refs: readonly KeyRef[], indexMap: readonly number[]): KeyRef[] {
  let changed = false;
  const next = refs.map((r) => {
    const mapped = r.trackIndex >= 0 && r.trackIndex < indexMap.length ? indexMap[r.trackIndex] : undefined;
    if (mapped !== undefined && mapped !== r.trackIndex) {
      changed = true;
      return { ...r, trackIndex: mapped };
    }
    return r;
  });
  return changed ? next : refs.slice();
}
