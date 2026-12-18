#nullable enable

using System;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Skeleton.IK
{
    /// <summary>求解骨骼方向、双骨链和多骨链的逆运动学。</summary>
    public static class IkSolvers
    {
        private const float Epsilon = 1e-6f;

        /// <summary>求将一个方向转到另一个方向的最短弧旋转。</summary>
        public static Quaternion FromToRotation(Vector3 fromDirection, Vector3 toDirection)
        {
            if (!TryNormalize(fromDirection, out Vector3 from) || !TryNormalize(toDirection, out Vector3 to))
                return Quaternion.Identity;

            float dot = Vector3.Dot(from, to);
            if (dot > 1f - Epsilon)
                return Quaternion.Identity;
            if (dot < -1f + Epsilon)
            {
                // 投影 Z 轴而不是直接叉乘，确保平面掉头仍只绕 Z 轴旋转。
                if (!TryPerpendicular(from, Vector3.UnitZ, out Vector3 axis))
                    TryPerpendicular(from, Vector3.UnitY, out axis);
                return new Quaternion(axis, 0f);
            }

            Vector3 cross = Vector3.Cross(from, to);
            return MathUtils.NormalizeSafe(new Quaternion(cross.X, cross.Y, cross.Z, 1f + dot));
        }

        /// <summary>按目标位置与弯曲方向求双骨链的中间关节和末端。</summary>
        public static bool SolveTwoBone(Vector3 rootPos, float length1, float length2, Vector3 targetPos, Vector3 poleDirection, out Vector3 midPos, out Vector3 endPos)
        {
            midPos = endPos = rootPos;
            Vector3 offset = targetPos - rootPos;
            float distance = offset.Length();
            if (!(length1 > Epsilon && length2 > Epsilon) || !float.IsFinite(length1 + length2) || !float.IsFinite(distance))
                return false;

            Vector3 direction = distance > Epsilon ? offset / distance : Vector3.UnitX;
            if (!TryPerpendicular(direction, poleDirection, out Vector3 bend) && !TryPerpendicular(direction, Vector3.UnitY, out bend) && !TryPerpendicular(direction, Vector3.UnitZ, out bend))
                TryPerpendicular(direction, Vector3.UnitX, out bend);

            // 等长折叠时先作差，避免两大平方项相减吞掉极小的距离平方。
            double l1 = length1;
            double l2 = length2;
            double d = Math.Clamp(distance, Math.Abs(l1 - l2) + Epsilon, l1 + l2 - Epsilon);
            double cosA = Math.Clamp(((l1 - l2) * (l1 + l2) + d * d) / (2d * l1 * d), -1d, 1d);
            double sinA = Math.Sqrt(1d - cosA * cosA);
            midPos = rootPos + direction * (float)(l1 * cosA) + bend * (float)(l1 * sinA);
            endPos = rootPos + direction * (float)d;
            return true;
        }

        /// <summary>在上臂父空间求解双骨链的局部旋转。</summary>
        public static bool SolveTwoBoneRotations(in Transform3D upperLocal, in Transform3D lowerLocal, float lowerLength, Vector3 targetInUpperParent,
            Vector3 poleInUpperParent, out Quaternion solvedUpperRotation, out Quaternion solvedLowerRotation)
        {
            solvedUpperRotation = upperLocal.Rotation;
            solvedLowerRotation = lowerLocal.Rotation;
            if (!(lowerLocal.Position.LengthSquared() > 1e-10f) || !(lowerLength > Epsilon))
                return false;
            Vector3 offset = lowerLocal.Position;
            Vector3 upperAxis = offset * upperLocal.Scale;
            Vector3 lowerAxis = Vector3.UnitX * (lowerLength * lowerLocal.Scale.X);
            // 在父空间按实际关节偏移和刚体等比缩放求长度，反射符号保留到方向转换。
            float firstLength = upperAxis.Length();
            float upperScale = firstLength / offset.Length();
            if (!SolveTwoBone(upperLocal.Position, firstLength, lowerAxis.Length() * upperScale, targetInUpperParent, poleInUpperParent, out Vector3 mid, out Vector3 end))
                return false;

            solvedUpperRotation = Align(upperLocal.Rotation, upperAxis, mid - upperLocal.Position);
            Vector3 lowerDirection = Vector3.Transform(end - mid, Quaternion.Conjugate(solvedUpperRotation)) / upperLocal.Scale;
            if (!TryNormalize(lowerDirection, out Vector3 direction))
                return false;
            solvedLowerRotation = Align(lowerLocal.Rotation, lowerAxis, direction);
            return true;
        }

        /// <summary>将双骨链的末端引向世界目标。</summary>
        public static bool SolveTwoBone(SkeletonPose pose, int upperBoneIndex, int lowerBoneIndex, Vector3 targetWorldPos, Vector3 poleDirection, float weight = 1f,
            bool useLocalPoleDirection = true, Matrix? rootWorldMatrix = null)
        {
            ArgumentNullException.ThrowIfNull(pose);
            if (!(weight > 0f) || (uint)upperBoneIndex >= pose.BoneCount || (uint)lowerBoneIndex >= pose.BoneCount || pose.Asset.GetBone(lowerBoneIndex).ParentIndex != upperBoneIndex)
                return false;

            Matrix root = rootWorldMatrix ?? pose.RootTransform.ToMatrix();
            if (!TryGetInverseParent(pose, upperBoneIndex, root, out Matrix inverse))
                return false;

            ref Transform3D upper = ref pose.GetLocalRef(upperBoneIndex);
            ref Transform3D lower = ref pose.GetLocalRef(lowerBoneIndex);
            Vector3 target = Vector3.Transform(targetWorldPos, inverse);
            Vector3 pole = useLocalPoleDirection ? poleDirection : Vector3.TransformNormal(poleDirection, inverse);
            if (!SolveTwoBoneRotations(upper, lower, pose.Asset.GetBone(lowerBoneIndex).Length, target, pole, out Quaternion first, out Quaternion second))
                return false;

            BlendRotation(ref upper, first, weight);
            BlendRotation(ref lower, second, weight);
            pose.UpdateWorldTransforms(root);
            return true;
        }

        /// <summary>求单骨朝向目标的局部旋转，并限制相对参考旋转的偏角。</summary>
        public static bool SolveAimRotation(in Transform3D boneLocal, Vector3 targetInParent, Vector3 localAimAxis, Quaternion referenceLocalRotation, out Quaternion solvedRotation,
            float maxAngleRadians = float.PositiveInfinity)
        {
            solvedRotation = boneLocal.Rotation;
            if (!TryNormalize(localAimAxis * boneLocal.Scale, out Vector3 axis) || !TryNormalize(targetInParent - boneLocal.Position, out Vector3 direction))
                return false;

            if (float.IsFinite(maxAngleRadians))
            {
                Vector3 referenceDirection = Vector3.Transform(axis, MathUtils.NormalizeSafe(referenceLocalRotation));
                if (maxAngleRadians <= 0f)
                    direction = referenceDirection;
                else
                {
                    // 只限制朝向的摆动角度，当前绕瞄准轴的扭转不占用圆锥角度。
                    Vector3 swing = MathUtils.ToRotationVector(Align(Quaternion.Identity, referenceDirection, direction));
                    float angle = swing.Length();
                    if (angle > maxAngleRadians)
                        direction = Vector3.Transform(referenceDirection, MathUtils.FromRotationVector(swing * (maxAngleRadians / angle)));
                }
            }

            solvedRotation = Align(boneLocal.Rotation, axis, direction);
            return true;
        }

        /// <summary>使骨骼的局部轴朝向世界目标。</summary>
        public static bool SolveAim(SkeletonPose pose, int boneIndex, Vector3 targetWorldPos, Vector3 localAimAxis, float weight = 1f, float maxAngleRadians = float.PositiveInfinity,
            Matrix? rootWorldMatrix = null)
        {
            ArgumentNullException.ThrowIfNull(pose);
            Matrix root = rootWorldMatrix ?? pose.RootTransform.ToMatrix();
            if (!(weight > 0f) || (uint)boneIndex >= pose.BoneCount || !TryGetInverseParent(pose, boneIndex, root, out Matrix inverse))
                return false;

            ref Transform3D local = ref pose.GetLocalRef(boneIndex);
            Quaternion reference = pose.Asset.GetBone(boneIndex).RestLocal.Rotation;
            if (!SolveAimRotation(local, Vector3.Transform(targetWorldPos, inverse), localAimAxis, reference, out Quaternion solved, maxAngleRadians))
                return false;

            BlendRotation(ref local, solved, weight);
            pose.UpdateWorldTransforms(root);
            return true;
        }

        /// <summary>固定根关节，原地迭代求解多节链的关节位置。</summary>
        public static bool SolveFabrik(Span<Vector3> joints, ReadOnlySpan<float> lengths, Vector3 targetPos, int maxIterations = 8, float tolerance = 0.01f)
        {
            if (joints.Length < 2 || lengths.Length != joints.Length - 1)
                return false;

            float totalLength = 0f;
            foreach (float length in lengths)
            {
                if (!(length > 0f) || !float.IsFinite(length))
                    return false;
                totalLength += length;
            }

            Vector3 origin = joints[0];
            Vector3 offset = targetPos - origin;
            float distance = offset.Length();
            if (!float.IsFinite(distance) || !float.IsFinite(totalLength))
                return false;
            if (distance >= totalLength)
            {
                Vector3 direction = offset / distance;
                for (int i = 0; i < lengths.Length; i++)
                    joints[i + 1] = joints[i] + direction * lengths[i];
                return true;
            }

            // 整条链与可达目标共线时，给中间关节一个平面内偏移以打破直线死点。
            if (lengths.Length > 1 && Vector3.DistanceSquared(joints[^1], targetPos) > Epsilon * Epsilon)
            {
                Vector3 axis = distance > Epsilon ? offset / distance : Vector3.UnitX;
                int index = 1;
                while (index < joints.Length && Vector3.Cross(axis, joints[index] - origin).LengthSquared() <= Epsilon * Epsilon)
                    index++;
                if (index == joints.Length)
                {
                    if (!TryPerpendicular(axis, Vector3.UnitY, out Vector3 bend))
                        TryPerpendicular(axis, Vector3.UnitX, out bend);
                    joints[lengths.Length / 2] += bend * (totalLength * 0.25f);
                }
            }

            float toleranceSquared = tolerance * tolerance;
            int iterations = Math.Max(1, maxIterations);
            for (int iteration = 0; iteration < iterations; iteration++)
            {
                joints[^1] = targetPos;
                for (int i = lengths.Length - 1; i >= 0; i--)
                    joints[i] = Project(joints[i + 1], joints[i], lengths[i], -Vector3.UnitX);

                joints[0] = origin;
                for (int i = 0; i < lengths.Length; i++)
                    joints[i + 1] = Project(joints[i], joints[i + 1], lengths[i], Vector3.UnitX);
                if (Vector3.DistanceSquared(joints[^1], targetPos) <= toleranceSquared)
                    break;
            }
            return true;
        }

        /// <summary>沿根骨到末骨的祖先链求解世界目标。</summary>
        public static bool SolveFabrik(SkeletonPose pose, int rootBoneIndex, int tipBoneIndex, Vector3 targetWorldPos, float weight = 1f, int maxIterations = 8, float tolerance = 0.01f,
            Matrix? rootWorldMatrix = null)
        {
            ArgumentNullException.ThrowIfNull(pose);
            int count = GetChainLength(pose.Asset, rootBoneIndex, tipBoneIndex);
            Matrix root = rootWorldMatrix ?? pose.RootTransform.ToMatrix();
            if (!(weight > 0f) || count < 2 || !TryGetInverseParent(pose, rootBoneIndex, root, out Matrix inverse))
                return false;

            const int StackLimit = 128;
            Span<Transform3D> locals = count <= StackLimit ? stackalloc Transform3D[count] : new Transform3D[count];
            Span<Vector3> joints = count <= StackLimit ? stackalloc Vector3[count + 1] : new Vector3[count + 1];
            Span<float> lengths = count <= StackLimit ? stackalloc float[count] : new float[count];
            int index = tipBoneIndex;
            for (int i = count - 1; i >= 0; i--)
            {
                locals[i] = pose.GetLocalRef(index);
                index = pose.Asset.GetBone(index).ParentIndex;
            }

            if (!SolveFabrikRotations(locals, joints, lengths, pose.Asset.GetBone(tipBoneIndex).Length, Vector3.Transform(targetWorldPos, inverse), maxIterations, tolerance))
                return false;

            index = tipBoneIndex;
            for (int i = count - 1; i >= 0; i--)
            {
                BlendRotation(ref pose.GetLocalRef(index), locals[i].Rotation, weight);
                index = pose.Asset.GetBone(index).ParentIndex;
            }
            pose.UpdateWorldTransforms(root);
            return true;
        }

        internal static int GetChainLength(SkeletonAsset asset, int root, int tip)
        {
            if ((uint)root >= asset.BoneCount || (uint)tip >= asset.BoneCount)
                return 0;

            int count = 0;
            for (int index = tip; index >= 0; index = asset.GetBone(index).ParentIndex)
            {
                count++;
                if (index == root)
                    return count;
            }
            return 0;
        }

        internal static bool SolveFabrikRotations(Span<Transform3D> locals, Span<Vector3> joints, Span<float> lengths, float tipLength, Vector3 target, int maxIterations, float tolerance)
        {
            // 非末骨的实际长度由下一关节的位置决定，末骨才按 +X 和骨长延伸。
            Matrix parent = Matrix.Identity;
            for (int i = 0; i < locals.Length; i++)
            {
                parent = locals[i].ToMatrix() * parent;
                joints[i] = parent.Translation;
            }
            joints[^1] = Vector3.Transform(Vector3.UnitX * tipLength, parent);
            for (int i = 0; i < lengths.Length; i++)
                lengths[i] = Vector3.Distance(joints[i], joints[i + 1]);
            if (!SolveFabrik(joints, lengths, target, maxIterations, tolerance))
                return false;

            // 按已求出的完整旋转更新父空间，整条链求完后才由调用方混合权重。
            parent = Matrix.Identity;
            for (int i = 0; i < locals.Length; i++)
            {
                if (!TryInvert(parent, out Matrix inverse))
                    return false;
                Vector3 direction = Vector3.TransformNormal(joints[i + 1] - joints[i], inverse);
                Vector3 axis = i + 1 < locals.Length ? locals[i + 1].Position : Vector3.UnitX;
                locals[i].Rotation = Align(locals[i].Rotation, axis * locals[i].Scale, direction);
                parent = locals[i].ToMatrix() * parent;
            }
            return true;
        }

        private static Vector3 Project(Vector3 anchor, Vector3 point, float length, Vector3 fallback)
            => anchor + (TryNormalize(point - anchor, out Vector3 direction) ? direction : fallback) * length;

        private static Quaternion Align(Quaternion rotation, Vector3 axis, Vector3 target)
        {
            rotation = MathUtils.NormalizeSafe(rotation);
            Vector3 current = Vector3.Transform(axis, rotation);
            Quaternion delta = FromToRotation(current, target);
            // 同向和反向阈值内的微小残差会被骨长放大，补回短弧而不改变掉头轴的选择。
            if ((delta.W == 1f || delta.W == 0f) && TryNormalize(current, out Vector3 from) && TryNormalize(target, out Vector3 to))
            {
                Vector3 aligned = Vector3.Transform(from, delta);
                Quaternion residual = new(Vector3.Cross(aligned, to), 1f + Vector3.Dot(aligned, to));
                delta = residual * delta;
            }
            return MathUtils.NormalizeSafe(delta * rotation);
        }

        private static void BlendRotation(ref Transform3D local, Quaternion solved, float weight)
            => local.Rotation = weight >= 1f ? solved : QuaternionBlender.Instance.Lerp(local.Rotation, solved, weight);

        private static bool TryNormalize(Vector3 vector, out Vector3 direction)
        {
            float lengthSquared = vector.LengthSquared();
            if (!float.IsFinite(lengthSquared) || lengthSquared <= Epsilon * Epsilon)
            {
                direction = default;
                return false;
            }
            direction = vector / MathF.Sqrt(lengthSquared);
            return true;
        }

        private static bool TryPerpendicular(Vector3 direction, Vector3 pole, out Vector3 perpendicular)
            => TryNormalize(Vector3.Cross(Vector3.Cross(direction, pole), direction), out perpendicular);

        private static bool TryGetInverseParent(SkeletonPose pose, int index, in Matrix root, out Matrix inverse)
        {
            // 直接读取当前局部姿态，不依赖调用前是否已刷新世界矩阵。
            Matrix parent = Matrix.Identity;
            for (int i = pose.Asset.GetBone(index).ParentIndex; i >= 0; i = pose.Asset.GetBone(i).ParentIndex)
                parent *= pose.GetLocalRef(i).ToMatrix();
            return TryInvert(parent * root, out inverse);
        }

        internal static bool TryInvert(in Matrix matrix, out Matrix inverse)
        {
            float det = matrix.Determinant();
            if (!float.IsFinite(det) || MathF.Abs(det) <= 1e-12f)
            {
                inverse = default;
                return false;
            }
            inverse = Matrix.Invert(matrix);
            return true;
        }
    }
}
