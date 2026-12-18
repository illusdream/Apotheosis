#nullable enable

using System;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Skeleton.IK
{
    /// <summary>从动画混合槽采样骨链及其祖先的局部姿态。</summary>
    internal sealed class SkeletonChainSampler
    {
        private readonly SkeletonPose _pose;
        private readonly BoneSlot[] _slots;
        private readonly int _start;

        internal int Count => _slots.Length - _start;
        internal BoneDefinition Root => _slots[_start].Bone;
        internal BoneDefinition Tip => _slots[^1].Bone;

        internal SkeletonChainSampler(SkeletonPose pose, int root, int tip, string? propertyPrefix)
        {
            ArgumentNullException.ThrowIfNull(pose);
            _pose = pose;
            SkeletonAsset asset = pose.Asset;
            int count = IkSolvers.GetChainLength(asset, root, tip);
            if (count == 0)
                throw new ArgumentException("根骨和末骨必须位于同一条有效祖先链上。", nameof(tip));

            for (int i = asset.GetBone(root).ParentIndex; i >= 0; i = asset.GetBone(i).ParentIndex)
                _start++;

            string prefix = AnimationBinder<SkeletonPose>.NormalizePropertyPrefix(propertyPrefix);
            if (prefix.Length > 0)
                prefix += ".";
            _slots = new BoneSlot[_start + count];
            int index = tip;
            for (int i = _slots.Length - 1; i >= 0; i--)
            {
                BoneDefinition bone = asset.GetBone(index);
                _slots[i] = new BoneSlot(bone, prefix + bone.Name);
                index = bone.ParentIndex;
            }
        }

        internal string RotationSlot(int slotIndex) => _slots[_start + slotIndex].Rotation;

        internal Transform3D SampleLocal(in AnimationModifierContext context, int slotIndex)
        {
            ref readonly BoneSlot slot = ref _slots[_start + slotIndex];
            Transform3D local = slot.Bone.RestLocal;
            if (context.TryGet(slot.Position, out Vector3 position))
                local.Position = position;
            if (context.TryGet(slot.Rotation, out Quaternion rotation))
                local.Rotation = MathUtils.NormalizeSafe(rotation);
            if (context.TryGet(slot.Scale, out Vector3 scale))
                local.Scale = scale;
            return local;
        }

        internal Matrix ComputeParentWorldMatrix(in AnimationModifierContext context, in Matrix rootMatrix)
        {
            // 槽索引以 IK 根骨为零，负索引是从骨架根到其父骨的祖先。
            Matrix parent = rootMatrix;
            for (int i = -_start; i < 0; i++)
                parent = SampleLocal(context, i).ToMatrix() * parent;
            return parent;
        }

        internal bool TryGetInverseParent(in AnimationModifierContext context, Matrix? rootOverride, out Matrix inverse)
        {
            Matrix root = rootOverride ?? _pose.RootTransform.ToMatrix();
            return IkSolvers.TryInvert(ComputeParentWorldMatrix(context, root), out inverse);
        }

        internal static int ResolveBone(SkeletonPose pose, string name)
        {
            ArgumentNullException.ThrowIfNull(pose);
            return pose.Asset.GetBoneIndex(name);
        }

        private readonly struct BoneSlot(BoneDefinition bone, string path)
        {
            internal readonly BoneDefinition Bone = bone;
            internal readonly string Position = path + ".Position";
            internal readonly string Rotation = path + ".Rotation";
            internal readonly string Scale = path + ".Scale";
        }
    }

    /// <summary>将双骨链末端引向世界目标的动画修饰器。</summary>
    public sealed class TwoBoneIkModifier : AnimationModifier
    {
        private readonly SkeletonChainSampler _chain;

        public Vector3 TargetPosition { get; set; }
        public Vector3 PoleDirection { get; set; } = Vector3.UnitY;
        public bool UseLocalPoleDirection { get; set; } = true;
        public Matrix? RootMatrixOverride { get; set; }

        public TwoBoneIkModifier(SkeletonPose pose, int upperBoneIndex, int lowerBoneIndex, string? propertyPrefix = null)
        {
            _chain = new SkeletonChainSampler(pose, upperBoneIndex, lowerBoneIndex, propertyPrefix);
            if (_chain.Count != 2)
                throw new ArgumentException("下臂必须是上臂的直接子骨。", nameof(lowerBoneIndex));
        }

        public TwoBoneIkModifier(SkeletonPose pose, string upperBoneName, string lowerBoneName, string? propertyPrefix = null)
            : this(pose, SkeletonChainSampler.ResolveBone(pose, upperBoneName), SkeletonChainSampler.ResolveBone(pose, lowerBoneName), propertyPrefix) { }

        public override void Apply(in AnimationModifierContext context)
        {
            if (!_chain.TryGetInverseParent(context, RootMatrixOverride, out Matrix inverse))
                return;

            Transform3D upper = _chain.SampleLocal(context, 0);
            Transform3D lower = _chain.SampleLocal(context, 1);
            Vector3 target = Vector3.Transform(TargetPosition, inverse);
            Vector3 pole = UseLocalPoleDirection ? PoleDirection : Vector3.TransformNormal(PoleDirection, inverse);
            if (!IkSolvers.SolveTwoBoneRotations(upper, lower, _chain.Tip.Length, target, pole, out Quaternion first, out Quaternion second))
                return;

            context.BlendOverride(_chain.RotationSlot(0), first, Weight);
            context.BlendOverride(_chain.RotationSlot(1), second, Weight);
        }
    }

    /// <summary>使单骨朝向世界目标并限制偏角的动画修饰器。</summary>
    public sealed class AimModifier : AnimationModifier
    {
        private readonly SkeletonChainSampler _chain;

        public Vector3 TargetPosition { get; set; }
        public Vector3 LocalAimAxis { get; set; } = Vector3.UnitX;
        public float MaxAngleRadians { get; set; } = float.PositiveInfinity;
        public Matrix? RootMatrixOverride { get; set; }

        public AimModifier(SkeletonPose pose, int boneIndex, string? propertyPrefix = null)
            => _chain = new SkeletonChainSampler(pose, boneIndex, boneIndex, propertyPrefix);

        public AimModifier(SkeletonPose pose, string boneName, string? propertyPrefix = null)
            : this(pose, SkeletonChainSampler.ResolveBone(pose, boneName), propertyPrefix) { }

        public override void Apply(in AnimationModifierContext context)
        {
            if (!_chain.TryGetInverseParent(context, RootMatrixOverride, out Matrix inverse))
                return;

            Transform3D local = _chain.SampleLocal(context, 0);
            Vector3 target = Vector3.Transform(TargetPosition, inverse);
            if (IkSolvers.SolveAimRotation(local, target, LocalAimAxis, _chain.Root.RestLocal.Rotation, out Quaternion solved, MaxAngleRadians))
                context.BlendOverride(_chain.RotationSlot(0), solved, Weight);
        }
    }

    /// <summary>用 FABRIK 将多节骨链末端引向世界目标的动画修饰器。</summary>
    public sealed class FabrikModifier : AnimationModifier
    {
        private readonly SkeletonChainSampler _chain;
        private readonly Vector3[] _joints;
        private readonly float[] _lengths;
        private readonly Transform3D[] _locals;

        public Vector3 TargetPosition { get; set; }
        public int MaxIterations { get; set; } = 8;
        public float Tolerance { get; set; } = 0.01f;
        public Matrix? RootMatrixOverride { get; set; }

        public FabrikModifier(SkeletonPose pose, int rootBoneIndex, int tipBoneIndex, string? propertyPrefix = null)
        {
            _chain = new SkeletonChainSampler(pose, rootBoneIndex, tipBoneIndex, propertyPrefix);
            if (_chain.Count < 2)
                throw new ArgumentException("骨链至少需要两根骨骼。", nameof(tipBoneIndex));

            _joints = new Vector3[_chain.Count + 1];
            _lengths = new float[_chain.Count];
            _locals = new Transform3D[_chain.Count];
        }

        public FabrikModifier(SkeletonPose pose, string rootBoneName, string tipBoneName, string? propertyPrefix = null)
            : this(pose, SkeletonChainSampler.ResolveBone(pose, rootBoneName), SkeletonChainSampler.ResolveBone(pose, tipBoneName), propertyPrefix) { }

        public override void Apply(in AnimationModifierContext context)
        {
            if (!_chain.TryGetInverseParent(context, RootMatrixOverride, out Matrix inverse))
                return;

            for (int i = 0; i < _locals.Length; i++)
                _locals[i] = _chain.SampleLocal(context, i);
            Vector3 target = Vector3.Transform(TargetPosition, inverse);
            if (!IkSolvers.SolveFabrikRotations(_locals, _joints, _lengths, _chain.Tip.Length, target, MaxIterations, Tolerance))
                return;

            for (int i = 0; i < _locals.Length; i++)
                context.BlendOverride(_chain.RotationSlot(i), _locals[i].Rotation, Weight);
        }
    }
}
