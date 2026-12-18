#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Skeleton
{
    /// <summary>选择要绑定的骨骼局部变换通道。</summary>
    [Flags]
    public enum BoneBindingChannels : byte
    {
        /// <summary>不绑定任何通道。</summary>
        None = 0,
        /// <summary>三维位置。</summary>
        Position = 1 << 0,
        /// <summary>四元数旋转。</summary>
        Rotation = 1 << 1,
        /// <summary>三维缩放。</summary>
        Scale = 1 << 2,
        /// <summary>全部三维变换通道。</summary>
        All = Position | Rotation | Scale
    }

    /// <summary>按骨骼索引读写局部三维位置。</summary>
    public sealed class BonePositionBinding : IValueReader<SkeletonPose, Vector3>, IValueWriter<SkeletonPose, Vector3>
    {
        private readonly int _boneIndex;

        public string PropertyId { get; }
        public Type TargetType => typeof(SkeletonPose);
        public Type ValueType => typeof(Vector3);

        public BonePositionBinding(int boneIndex, string propertyId)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(boneIndex);
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            _boneIndex = boneIndex;
            PropertyId = propertyId;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 Get(SkeletonPose target) => target.GetLocalRef(_boneIndex).Position;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(SkeletonPose target, Vector3 value) => target.GetLocalRef(_boneIndex).Position = value;

        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<SkeletonPose, Vector3>(this, this);
        }
    }

    /// <summary>按骨骼索引读写局部四元数旋转。</summary>
    public sealed class BoneRotationBinding : IValueReader<SkeletonPose, Quaternion>, IValueWriter<SkeletonPose, Quaternion>
    {
        private readonly int _boneIndex;

        public string PropertyId { get; }
        public Type TargetType => typeof(SkeletonPose);
        public Type ValueType => typeof(Quaternion);

        public BoneRotationBinding(int boneIndex, string propertyId)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(boneIndex);
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            _boneIndex = boneIndex;
            PropertyId = propertyId;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Quaternion Get(SkeletonPose target) => target.GetLocalRef(_boneIndex).Rotation;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(SkeletonPose target, Quaternion value) => target.GetLocalRef(_boneIndex).Rotation = MathUtils.NormalizeSafe(value);

        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<SkeletonPose, Quaternion>(this, this);
        }
    }

    /// <summary>按骨骼索引读写局部三维缩放。</summary>
    public sealed class BoneScaleBinding : IValueReader<SkeletonPose, Vector3>, IValueWriter<SkeletonPose, Vector3>
    {
        private readonly int _boneIndex;

        public string PropertyId { get; }
        public Type TargetType => typeof(SkeletonPose);
        public Type ValueType => typeof(Vector3);

        public BoneScaleBinding(int boneIndex, string propertyId)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(boneIndex);
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            _boneIndex = boneIndex;
            PropertyId = propertyId;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 Get(SkeletonPose target) => target.GetLocalRef(_boneIndex).Scale;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(SkeletonPose target, Vector3 value) => target.GetLocalRef(_boneIndex).Scale = value;

        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<SkeletonPose, Vector3>(this, this);
        }
    }

    /// <summary>为姿态绑定骨骼动画通道。</summary>
    public static class SkeletonBindingExtensions
    {
        /// <summary>绑定当前目标的全部骨骼。</summary>
        public static void BindSkeleton(this AnimationBinder<SkeletonPose> binder, BoneBindingChannels channels = BoneBindingChannels.All)
            => binder.BindSkeleton(GetTargetAsset(binder), channels);

        /// <summary>按指定骨架绑定全部骨骼，可先于设置目标调用。</summary>
        public static void BindSkeleton(this AnimationBinder<SkeletonPose> binder, SkeletonAsset asset, BoneBindingChannels channels = BoneBindingChannels.All)
        {
            ArgumentNullException.ThrowIfNull(binder);
            ArgumentNullException.ThrowIfNull(asset);
            ValidateAsset(binder, asset);
            for (int i = 0; i < asset.BoneCount; i++)
                binder.BindBone(asset, i, channels);
        }

        /// <summary>按当前目标的骨骼索引绑定通道。</summary>
        public static void BindBone(this AnimationBinder<SkeletonPose> binder, int boneIndex, BoneBindingChannels channels = BoneBindingChannels.All)
            => binder.BindBone(GetTargetAsset(binder), boneIndex, channels);

        /// <summary>按指定骨架的骨骼索引绑定通道，可先于设置目标调用。</summary>
        public static void BindBone(this AnimationBinder<SkeletonPose> binder, SkeletonAsset asset, int boneIndex, BoneBindingChannels channels = BoneBindingChannels.All)
        {
            ArgumentNullException.ThrowIfNull(binder);
            ArgumentNullException.ThrowIfNull(asset);
            ValidateAsset(binder, asset);
            ArgumentOutOfRangeException.ThrowIfNegative(boneIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(boneIndex, asset.BoneCount);

            // 只在绑定时生成局部路径，实例前缀由 AnimationBinder 统一处理。
            string name = asset.BonesSpan[boneIndex].Name;
            if ((channels & BoneBindingChannels.Position) != 0)
                binder.Bind(new BonePositionBinding(boneIndex, $"{name}.Position"));
            if ((channels & BoneBindingChannels.Rotation) != 0)
                binder.Bind(new BoneRotationBinding(boneIndex, $"{name}.Rotation"));
            if ((channels & BoneBindingChannels.Scale) != 0)
                binder.Bind(new BoneScaleBinding(boneIndex, $"{name}.Scale"));
        }

        /// <summary>按当前目标的骨骼名称绑定通道。</summary>
        public static void BindBone(this AnimationBinder<SkeletonPose> binder, string boneName, BoneBindingChannels channels = BoneBindingChannels.All)
        {
            SkeletonAsset asset = GetTargetAsset(binder);
            binder.BindBone(asset, asset.GetBoneIndex(boneName), channels);
        }

        private static void ValidateAsset(AnimationBinder<SkeletonPose> binder, SkeletonAsset asset)
        {
            if (binder.Target is not null && !ReferenceEquals(binder.Target.Asset, asset))
                throw new ArgumentException("骨架资产必须与当前目标姿态一致。", nameof(asset));
        }

        private static SkeletonAsset GetTargetAsset(AnimationBinder<SkeletonPose> binder)
        {
            ArgumentNullException.ThrowIfNull(binder);
            return binder.Target?.Asset ?? throw new InvalidOperationException("请先设置目标姿态，或显式提供骨架资产。");
        }
    }
}
