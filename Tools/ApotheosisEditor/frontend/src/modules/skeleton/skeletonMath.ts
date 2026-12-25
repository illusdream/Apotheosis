import type { Quat, SkeletonBoneData, SkeletonData, Transform3D, Vec3 } from '../../types/assets';

export type Mat4 = readonly [
  number, number, number, number, number, number, number, number,
  number, number, number, number, number, number, number, number,
];

export interface BoneWorldPose {
  name: string; parent: string | null; length: number; matrix: Mat4;
  x: number; y: number; z: number; tipX: number; tipY: number; tipZ: number;
  worldRotZ: number; scaleX: number; scaleY: number; depth: number;
}
export interface SocketWorldPose {
  name: string; bone: string; matrix: Mat4; x: number; y: number; z: number; worldRotZ: number; scaleX: number; scaleY: number;
}
export interface SkeletonWorldPose {
  bones: Map<string, BoneWorldPose>; sockets: Map<string, SocketWorldPose>; boneList: BoneWorldPose[]; socketList: SocketWorldPose[];
}

export const RAD_TO_DEG = 180 / Math.PI, DEG_TO_RAD = Math.PI / 180;
export const IDENTITY_MAT4: Mat4 = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
export const createIdentityTransform = (): Transform3D => ({ pos: [0, 0, 0], rot: [0, 0, 0, 1], scale: [1, 1, 1] });

export function quatNormalize(q: Quat): Quat {
  const l2 = q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3];
  if (l2 <= 1e-12) return [0, 0, 0, 1];
  const inv = 1 / Math.sqrt(l2);
  return [q[0] * inv, q[1] * inv, q[2] * inv, q[3] * inv];
}

const finiteOr = (v: unknown, fb: number): number => (typeof v === 'number' && Number.isFinite(v) ? v : fb);

export function normalizeTransform(t?: Partial<Transform3D> | null): Transform3D {
  return {
    pos: Array.isArray(t?.pos) ? [finiteOr(t.pos[0], 0), finiteOr(t.pos[1], 0), finiteOr(t.pos[2], 0)] : [0, 0, 0],
    rot: Array.isArray(t?.rot) ? quatNormalize([finiteOr(t.rot[0], 0), finiteOr(t.rot[1], 0), finiteOr(t.rot[2], 0), finiteOr(t.rot[3], 1)]) : [0, 0, 0, 1],
    scale: Array.isArray(t?.scale) ? [finiteOr(t.scale[0], 1), finiteOr(t.scale[1], 1), finiteOr(t.scale[2], 1)] : [1, 1, 1],
  };
}

const quatMul = (a: Quat, b: Quat): Quat => [
  a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1], a[3] * b[1] - a[0] * b[2] + a[1] * b[3] + a[2] * b[0],
  a[3] * b[2] + a[0] * b[1] - a[1] * b[0] + a[2] * b[3], a[3] * b[3] - a[0] * b[0] - a[1] * b[1] - a[2] * b[2],
];

/** Matches Transform3D.CreateRotationFromEuler: Qz * Qy * Qx (Rx * Ry * Rz in row-vector convention). */
export function quatFromEuler(rx: number, ry: number, rz: number): Quat {
  const qx: Quat = [Math.sin(rx * 0.5), 0, 0, Math.cos(rx * 0.5)];
  const qy: Quat = [0, Math.sin(ry * 0.5), 0, Math.cos(ry * 0.5)];
  const qz: Quat = [0, 0, Math.sin(rz * 0.5), Math.cos(rz * 0.5)];
  return quatNormalize(quatMul(quatMul(qz, qy), qx));
}

/** Matches Transform3D.ToEulerAngles (radians: [X=Pitch, Y=Yaw, Z=Roll]). */
export function quatToEuler(q: Quat): Vec3 {
  const [qx, qy, qz, qw] = quatNormalize(q);
  const xx = qx * qx, yy = qy * qy, zz = qz * qz, xy = qx * qy, xz = qx * qz, yz = qy * qz, xw = qx * qw, yw = qy * qw, zw = qz * qw;
  const m11 = 1 - 2 * (yy + zz), m12 = 2 * (xy + zw), m13 = 2 * (xz - yw), m22 = 1 - 2 * (xx + zz), m23 = 2 * (yz + xw), m32 = 2 * (yz - xw), m33 = 1 - 2 * (xx + yy);
  const sinY = Math.max(-1, Math.min(1, -m13)), cosY = Math.hypot(m11, m12);
  return cosY > 1e-9 ? [Math.atan2(m23, m33), Math.atan2(sinY, cosY), Math.atan2(m12, m11)] : [Math.atan2(-m32, m22), Math.sign(sinY || 1) * Math.PI * 0.5, 0];
}

export function transformToMatrix(t?: Partial<Transform3D> | null): Mat4 {
  const { pos, rot: [qx, qy, qz, qw], scale: [sx, sy, sz] } = normalizeTransform(t);
  const xx = qx * qx, yy = qy * qy, zz = qz * qz, xy = qx * qy, xz = qx * qz, yz = qy * qz, xw = qx * qw, yw = qy * qw, zw = qz * qw;
  return [
    (1 - 2 * (yy + zz)) * sx, 2 * (xy + zw) * sx, 2 * (xz - yw) * sx, 0,
    2 * (xy - zw) * sy, (1 - 2 * (xx + zz)) * sy, 2 * (yz + xw) * sy, 0,
    2 * (xz + yw) * sz, 2 * (yz - xw) * sz, (1 - 2 * (xx + yy)) * sz, 0,
    pos[0], pos[1], pos[2], 1,
  ];
}

export function mulMat4(a: Mat4, b: Mat4): Mat4 {
  const out = new Array<number>(16);
  for (let r = 0; r < 4; r++) {
    const r4 = r * 4, a0 = a[r4], a1 = a[r4 + 1], a2 = a[r4 + 2], a3 = a[r4 + 3];
    for (let c = 0; c < 4; c++) out[r4 + c] = a0 * b[c] + a1 * b[4 + c] + a2 * b[8 + c] + a3 * b[12 + c];
  }
  return out as unknown as Mat4;
}

/** Computes forward-kinematics world poses for all bones and sockets in a SkeletonData. */
export function computeSkeletonWorldPose(skel: SkeletonData | null | undefined): SkeletonWorldPose {
  const bones = new Map<string, BoneWorldPose>(), sockets = new Map<string, SocketWorldPose>();
  const boneList: BoneWorldPose[] = [], socketList: SocketWorldPose[] = [];
  if (!skel) return { bones, sockets, boneList, socketList };

  const byName = new Map((skel.Bones ?? []).map((b) => [b.Name, b])), visiting = new Set<string>();
  const resolveBone = (name: string): BoneWorldPose | null => {
    const cached = bones.get(name);
    if (cached) return cached;
    const def = byName.get(name);
    if (!def || visiting.has(name)) return null;
    visiting.add(name);
    const parentPose = def.Parent ? resolveBone(def.Parent) : null;
    visiting.delete(name);
    const local = transformToMatrix(def.Rest), m = parentPose ? mulMat4(local, parentPose.matrix) : local;
    const len = Number.isFinite(def.Length) ? def.Length : 0;
    const pose: BoneWorldPose = {
      name: def.Name, parent: def.Parent ?? null, length: len, matrix: m,
      x: m[12], y: m[13], z: m[14], tipX: m[0] * len + m[12], tipY: m[1] * len + m[13], tipZ: m[2] * len + m[14],
      worldRotZ: Math.atan2(m[1], m[0]), scaleX: Math.hypot(m[0], m[1]), scaleY: Math.hypot(m[4], m[5]),
      depth: parentPose ? parentPose.depth + 1 : 0,
    };
    bones.set(name, pose); return pose;
  };
  for (const b of skel.Bones ?? []) { const p = resolveBone(b.Name); if (p) boneList.push(p); }
  for (const s of skel.Sockets ?? []) {
    const parent = bones.get(s.Bone), local = transformToMatrix(s.Offset), m = parent ? mulMat4(local, parent.matrix) : local;
    const sp: SocketWorldPose = { name: s.Name, bone: s.Bone, matrix: m, x: m[12], y: m[13], z: m[14], worldRotZ: Math.atan2(m[1], m[0]), scaleX: Math.hypot(m[0], m[1]), scaleY: Math.hypot(m[4], m[5]) };
    sockets.set(s.Name, sp); socketList.push(sp);
  }
  return { bones, sockets, boneList, socketList };
}

export function worldDeltaToParentLocal(m: Mat4, dwx: number, dwy: number): [number, number] {
  const det = m[0] * m[5] - m[1] * m[4];
  return Math.abs(det) < 1e-6 ? [dwx, dwy] : [(dwx * m[5] - dwy * m[4]) / det, (-dwx * m[1] + dwy * m[0]) / det];
}
export const worldPointToParentLocal = (m: Mat4, wx: number, wy: number): [number, number] => worldDeltaToParentLocal(m, wx - m[12], wy - m[13]);
export const mat2DDet = (m: Mat4): number => m[0] * m[5] - m[1] * m[4];
export const roundNum = (v: number, digits = 3): number => { const f = 10 ** digits, r = Math.round(v * f) / f; return Object.is(r, -0) ? 0 : r; };

export function isDescendantBone(bones: readonly SkeletonBoneData[], candidate: string | null, ancestor: string): boolean {
  const seen = new Set<string>();
  for (let cur = candidate; cur; cur = bones.find((b) => b.Name === cur)?.Parent ?? null) {
    if (cur === ancestor) return true;
    if (seen.has(cur)) return false;
    seen.add(cur);
  }
  return false;
}

/** Keeps parent bones before child bones to satisfy runtime SkeletonData.ToAsset() ordering. */
export function topoSortBones(bones: readonly SkeletonBoneData[]): SkeletonBoneData[] {
  const byName = new Map(bones.map((b) => [b.Name, b])), visited = new Set<string>(), visiting = new Set<string>(), out: SkeletonBoneData[] = [];
  const visit = (b: SkeletonBoneData) => {
    if (visited.has(b.Name) || visiting.has(b.Name)) return;
    visiting.add(b.Name);
    if (b.Parent) { const p = byName.get(b.Parent); if (p) visit(p); }
    visiting.delete(b.Name); visited.add(b.Name); out.push(b);
  };
  for (const b of bones) visit(b);
  return out;
}

export function uniqueName(base: string, existing: Iterable<string>): string {
  const set = new Set(existing);
  if (!set.has(base)) return base;
  let i = 1;
  while (set.has(`${base}_${i}`)) i++;
  return `${base}_${i}`;
}
