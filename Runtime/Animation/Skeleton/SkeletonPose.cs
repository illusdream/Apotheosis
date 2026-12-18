#nullable enable

using System;
using Apotheosis.Runtime.Foundation.Transform;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Skeleton
{
    /// <summary>骨架实例的局部姿态和最近一次求值的世界矩阵。</summary>
    public sealed class SkeletonPose
    {
        private readonly Transform3D[] _local;
        private readonly Matrix[] _world;

        public SkeletonAsset Asset { get; }
        public Transform3D RootTransform { get; set; } = Transform3D.Identity;
        public int BoneCount => _local.Length;
        public Span<Transform3D> LocalTransforms => _local;
        public ReadOnlySpan<Matrix> WorldMatrices => _world;

        public SkeletonPose(SkeletonAsset asset)
        {
            ArgumentNullException.ThrowIfNull(asset);
            Asset = asset;
            _local = new Transform3D[asset.BoneCount];
            _world = new Matrix[asset.BoneCount];
            ResetToRestPose();
            UpdateWorldTransforms();
        }

        public ref Transform3D GetLocalRef(int boneIndex) => ref _local[boneIndex];
        public void SetLocal(int boneIndex, in Transform3D transform) => _local[boneIndex] = transform;

        /// <summary>将所有骨骼的局部变换恢复为静止姿态。</summary>
        public void ResetToRestPose()
        {
            ReadOnlySpan<BoneDefinition> bones = Asset.BonesSpan;
            for (int i = 0; i < bones.Length; i++)
                _local[i] = bones[i].RestLocal;
        }

        /// <summary>从实例根变换更新所有骨骼的世界矩阵。</summary>
        public void UpdateWorldTransforms()
        {
            Matrix rootMatrix = RootTransform.ToMatrix();
            UpdateWorldTransforms(in rootMatrix);
        }

        /// <summary>使用外部根矩阵更新世界姿态，保留实例根变换。</summary>
        public void UpdateWorldTransforms(in Matrix rootWorldMatrix)
        {
            // +Y 向下，+Z 朝屏幕内。行向量按 S * R * T 构造局部矩阵，再右乘父骨世界矩阵。
            ReadOnlySpan<BoneDefinition> bones = Asset.BonesSpan;
            for (int i = 0; i < bones.Length; i++)
            {
                int parent = bones[i].ParentIndex;
                Matrix local = _local[i].ToMatrix();
                _world[i] = parent < 0 ? local * rootWorldMatrix : local * _world[parent];
            }
        }

        public Matrix GetWorldMatrix(int boneIndex) => _world[boneIndex];
        public Transform3D GetWorldTransform(int boneIndex) => Transform3D.DecomposeMatrix(in _world[boneIndex]);
        public Vector3 GetBoneWorldPosition(int boneIndex) => _world[boneIndex].Translation;

        /// <summary>取骨骼沿局部 +X 轴延伸后的世界末端。</summary>
        public Vector3 GetBoneTipWorldPosition(int boneIndex)
        {
            float length = Asset.BonesSpan[boneIndex].Length;
            ref readonly Matrix m = ref _world[boneIndex];
            return new Vector3(m.M11 * length + m.M41, m.M12 * length + m.M42, m.M13 * length + m.M43);
        }

        public SpriteTransform2D GetBoneSprite2D(int boneIndex, bool preferHorizontalFlip = false) => Transform3D.ExtractSprite2D(in _world[boneIndex], preferHorizontalFlip);

        public Matrix GetSocketWorldMatrix(int socketIndex)
        {
            ref readonly SocketDefinition socket = ref Asset.SocketsSpan[socketIndex];
            return socket.LocalOffset.ToMatrix() * _world[socket.BoneIndex];
        }

        public Vector3 GetSocketWorldPosition(int socketIndex)
        {
            ref readonly SocketDefinition socket = ref Asset.SocketsSpan[socketIndex];
            return Vector3.Transform(socket.LocalOffset.Position, _world[socket.BoneIndex]);
        }

        public SpriteTransform2D GetSocketSprite2D(int socketIndex, bool preferHorizontalFlip = false)
        {
            Matrix world = GetSocketWorldMatrix(socketIndex);
            return Transform3D.ExtractSprite2D(in world, preferHorizontalFlip);
        }
    }
}
