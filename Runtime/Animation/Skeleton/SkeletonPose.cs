#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Foundation.Transform.Pooling;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Skeleton
{
    /// <summary>骨架实例的局部姿态和最近一次求值的世界矩阵。</summary>
    public sealed class SkeletonPose
    {
        private readonly Transform3D[] _local;
        private readonly Matrix[] _world;
        // 懒分配数组：未请求任何挂点变换节点时保持 null，零额外开销。
        private TransformHandle[]? _socketNodes;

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
            SyncSocketTransforms();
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

        /// <summary>按挂点索引获取或懒创建对应的独立世界空间变换节点句柄。</summary>
        public TransformHandle GetOrCreateSocketTransform(int socketIndex)
        {
            int socketCount = Asset.SocketCount;
            if ((uint)socketIndex >= (uint)socketCount)
                return TransformHandle.Invalid;

            _socketNodes ??= new TransformHandle[socketCount];
            TransformHandle existing = _socketNodes[socketIndex];
            if (existing.TryGetNode(out _))
                return existing;

            // 借出独立无父级节点，直接以挂点世界矩阵分解结果作为其 LocalTransform。
            Matrix socketWorld = GetSocketWorldMatrix(socketIndex);
            TransformNode node = TransformNodePool.Rent(Transform3D.DecomposeMatrix(in socketWorld), Asset.SocketsSpan[socketIndex].Name);
            TransformHandle handle = node.GetHandle();
            _socketNodes[socketIndex] = handle;
            return handle;
        }

        /// <summary>按挂点名称获取或懒创建对应的独立世界空间变换节点句柄。</summary>
        public TransformHandle GetOrCreateSocketTransform(string socketName)
        {
            if (string.IsNullOrEmpty(socketName) || !Asset.TryGetSocketIndex(socketName, out int socketIndex))
                return TransformHandle.Invalid;

            return GetOrCreateSocketTransform(socketIndex);
        }

        /// <summary>检查指定索引的挂点变换节点是否已懒创建且仍有效。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasSocketTransform(int socketIndex)
            => _socketNodes is not null && (uint)socketIndex < (uint)_socketNodes.Length && _socketNodes[socketIndex].TryGetNode(out _);

        /// <summary>仅覆写已懒创建的独立挂点 <see cref="TransformNode"/> 世界 2D 变换（不修改骨骼世界矩阵 <c>_world[]</c>，下次 <see cref="UpdateWorldTransforms()"/> 会按骨架矩阵刷新）。</summary>
        public void SetSocketWorldTransform(int socketIndex, Vector2 worldPosition, float worldRotation, Vector2 worldScale)
        {
            if (_socketNodes is null || (uint)socketIndex >= (uint)_socketNodes.Length)
                return;

            TransformHandle handle = _socketNodes[socketIndex];
            if (handle == TransformHandle.Invalid)
                return;

            if (handle.TryGetNode(out TransformNode? node))
                node.LocalTransform = Transform3D.From2D(worldPosition, worldRotation, worldScale);
            else
                _socketNodes[socketIndex] = TransformHandle.Invalid;
        }

        /// <summary>清理并归还所有已创建的挂点变换节点到对象池。</summary>
        public void ReleaseSocketTransforms(TransformCleanupReason reason = TransformCleanupReason.Manual)
        {
            if (_socketNodes is null)
                return;

            TransformHandle[] nodes = _socketNodes;
            _socketNodes = null;
            for (int i = 0; i < nodes.Length; i++)
            {
                if (nodes[i].TryGetNode(out TransformNode? node))
                    node.Cleanup(reason);
            }
        }

        private void SyncSocketTransforms()
        {
            if (_socketNodes is null)
                return;

            for (int i = 0; i < _socketNodes.Length; i++)
            {
                TransformHandle handle = _socketNodes[i];
                if (handle == TransformHandle.Invalid)
                    continue;

                if (handle.TryGetNode(out TransformNode? node))
                {
                    Matrix socketWorld = GetSocketWorldMatrix(i);
                    node.LocalTransform = Transform3D.DecomposeMatrix(in socketWorld);
                }
                else
                {
                    _socketNodes[i] = TransformHandle.Invalid;
                }
            }
        }
    }
}
