#nullable enable

using System;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Foundation.Transform.Pooling;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Skeleton.Adapters
{
    /// <summary>按需为 <see cref="SkeletonPose"/> 的挂点维护并同步池化 <see cref="TransformNode"/>。</summary>
    public sealed class SkeletonSocketTransforms
    {
        private readonly SkeletonPose _pose;
        // 懒分配数组：未请求任何挂点节点时保持 null，零额外开销。
        private TransformHandle[]? _socketNodes;

        /// <summary>为指定骨架姿态创建挂点变换节点适配器。</summary>
        public SkeletonSocketTransforms(SkeletonPose pose)
        {
            ArgumentNullException.ThrowIfNull(pose);
            _pose = pose;
        }

        /// <summary>按挂点索引获取或懒创建对应的独立世界空间变换节点句柄。</summary>
        public TransformHandle GetOrCreate(int socketIndex)
        {
            int socketCount = _pose.Asset.SocketCount;
            if ((uint)socketIndex >= (uint)socketCount)
                return TransformHandle.Invalid;

            _socketNodes ??= new TransformHandle[socketCount];
            TransformHandle existing = _socketNodes[socketIndex];
            if (existing.TryGetNode(out _))
                return existing;

            // 借出无父级节点，直接以挂点世界矩阵分解结果作为其 LocalTransform。
            Matrix socketWorld = _pose.GetSocketWorldMatrix(socketIndex);
            TransformNode node = TransformNodePool.Rent(Transform3D.DecomposeMatrix(in socketWorld), _pose.Asset.SocketsSpan[socketIndex].Name);
            TransformHandle handle = node.GetHandle();
            _socketNodes[socketIndex] = handle;
            return handle;
        }

        /// <summary>按挂点名称获取或懒创建对应的独立世界空间变换节点句柄。</summary>
        public TransformHandle GetOrCreate(string socketName)
        {
            if (string.IsNullOrEmpty(socketName) || !_pose.Asset.TryGetSocketIndex(socketName, out int index))
                return TransformHandle.Invalid;

            return GetOrCreate(index);
        }

        /// <summary>将所有已创建的挂点变换节点同步为骨架当前世界矩阵。</summary>
        public void SyncAll()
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
                    Matrix socketWorld = _pose.GetSocketWorldMatrix(i);
                    node.LocalTransform = Transform3D.DecomposeMatrix(in socketWorld);
                }
                else
                {
                    _socketNodes[i] = TransformHandle.Invalid;
                }
            }
        }

        /// <summary>清理并归还所有已创建的挂点变换节点到对象池。</summary>
        public void ReleaseAll(TransformCleanupReason reason = TransformCleanupReason.Manual)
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
    }
}
