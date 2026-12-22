#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Transform;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Apotheosis.Runtime.Rendering.Geometry
{
    /// <summary>纯不可变静态常驻 GPU 网格资产。</summary>
    public sealed class StaticMesh : IStaticGpuMesh
    {
        private readonly UnifiedVertex[] _vertices;
        private readonly int[] _indices;
        private VertexBuffer? _vertexBuffer;
        private IndexBuffer? _indexBuffer;
        private bool _disposed;

        /// <summary>该静态网格是否已被释放。</summary>
        public bool IsDisposed => _disposed;

        public PrimitiveType PrimitiveType { get; }
        public bool IsEmpty => _vertices.Length == 0 || _indices.Length == 0;
        public bool IsStatic => true;

        public VertexBuffer? VertexBuffer => _vertexBuffer;
        public IndexBuffer? IndexBuffer => _indexBuffer;
        public int VertexCount => _vertices.Length;
        public int IndexCount => _indices.Length;

        public StaticMesh(ReadOnlySpan<UnifiedVertex> vertices, ReadOnlySpan<int> indices, PrimitiveType primitiveType = PrimitiveType.TriangleList)
        {
            _vertices = vertices.ToArray();
            _indices = indices.ToArray();
            PrimitiveType = primitiveType;
        }

        public ReadOnlySpan<UnifiedVertex> GetVertices() => _vertices;
        public ReadOnlySpan<int> GetIndices() => _indices;

        public bool EnsureGpuReady(GraphicsDevice graphicsDevice)
        {
            if (_disposed || IsEmpty || graphicsDevice.IsDisposed)
                return false;

            // 检测缓冲缺失、已释放或跨 GraphicsDevice 重置重建，防止复用旧设备无效缓冲
            if (_vertexBuffer is null || _vertexBuffer.IsDisposed || !ReferenceEquals(_vertexBuffer.GraphicsDevice, graphicsDevice))
            {
                VertexBuffer? oldVb = _vertexBuffer;
                _vertexBuffer = null;
                GpuResourceHelper.DisposeSafe(oldVb);
                _vertexBuffer = new VertexBuffer(graphicsDevice, UnifiedVertex.Declaration, _vertices.Length, BufferUsage.WriteOnly);
                _vertexBuffer.SetData(_vertices);
            }

            if (_indexBuffer is null || _indexBuffer.IsDisposed || !ReferenceEquals(_indexBuffer.GraphicsDevice, graphicsDevice))
            {
                IndexBuffer? oldIb = _indexBuffer;
                _indexBuffer = null;
                GpuResourceHelper.DisposeSafe(oldIb);
                _indexBuffer = new IndexBuffer(graphicsDevice, IndexElementSize.ThirtyTwoBits, _indices.Length, BufferUsage.WriteOnly);
                _indexBuffer.SetData(_indices);
            }

            return true;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            VertexBuffer? vb = _vertexBuffer;
            IndexBuffer? ib = _indexBuffer;
            _vertexBuffer = null;
            _indexBuffer = null;

            // 经由主线程安全释放 GPU 缓冲，防止后台线程卸载或误调违反 FNA 线程约束
            GpuResourceHelper.DisposeOnMainThread(vb);
            GpuResourceHelper.DisposeOnMainThread(ib);
        }
    }

    /// <summary>池化托管的共享静态网格实例代理，通过句柄引用底层 <see cref="StaticMesh"/> 并独立驱动世界变换。</summary>
    public sealed class StaticMeshInstance : IStaticGpuMesh
    {
        // 直接持有底层 StaticMesh 实例，避免每帧查表并杜绝槽位复用导致的 ABA 串模
        private StaticMesh? _targetMesh;

        /// <summary>引用的底层共享静态网格句柄。</summary>
        public MeshHandle SharedMesh { get; private set; }

        /// <summary>可选绑定的 3D 变换节点句柄。</summary>
        public TransformHandle TransformNodeHandle { get; set; }

        /// <summary>可选局部变换偏移。</summary>
        public Transform3D LocalTransform { get; set; } = Transform3D.Identity;

        /// <summary>是否启用 <see cref="LocalTransform"/>。</summary>
        public bool UseLocalTransform { get; set; }

        internal StaticMeshInstance() { }

        public StaticMeshInstance(MeshHandle sharedMesh, TransformHandle transformNodeHandle = default)
        {
            SharedMesh = sharedMesh;
            TransformNodeHandle = transformNodeHandle;
            if (RenderManager.Meshes.TryGet(sharedMesh, out IMesh? raw) && raw is StaticMesh sm && !sm.IsDisposed)
                _targetMesh = sm;
        }

        internal void Initialize(MeshHandle sharedMesh, StaticMesh targetMesh, TransformHandle transformNodeHandle, Transform3D localTransform, bool useLocalTransform)
        {
            SharedMesh = sharedMesh;
            _targetMesh = targetMesh;
            TransformNodeHandle = transformNodeHandle;
            LocalTransform = localTransform;
            UseLocalTransform = useLocalTransform;
        }

        internal void ResetForPool()
        {
            _targetMesh = null;
            SharedMesh = MeshHandle.Invalid;
            TransformNodeHandle = default;
            LocalTransform = Transform3D.Identity;
            UseLocalTransform = false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private StaticMesh? GetActiveMesh() => _targetMesh is { IsDisposed: false } mesh ? mesh : null;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool HasExpiredTransformNode() => TransformNodeHandle != TransformHandle.Invalid && !TransformNodeHandle.TryGetNode(out _);

        public void PrepareForDraw() { }

        public PrimitiveType PrimitiveType => GetActiveMesh()?.PrimitiveType ?? PrimitiveType.TriangleList;

        public bool IsEmpty => HasExpiredTransformNode() || GetActiveMesh() is not { IsEmpty: false };

        public bool IsStatic => true;

        public VertexBuffer? VertexBuffer => GetActiveMesh()?.VertexBuffer;
        public IndexBuffer? IndexBuffer => GetActiveMesh()?.IndexBuffer;
        public int VertexCount => GetActiveMesh()?.VertexCount ?? 0;
        public int IndexCount => GetActiveMesh()?.IndexCount ?? 0;

        public bool TryGetWorldMatrix(out Matrix worldMatrix)
        {
            if (TransformNodeHandle != TransformHandle.Invalid)
            {
                if (TransformNodeHandle.TryGetNode(out TransformNode? node))
                {
                    // XNA 行向量约定：先应用局部偏移，再乘以挂点世界矩阵
                    worldMatrix = UseLocalTransform ? LocalTransform.ToMatrix() * node.WorldMatrix : node.WorldMatrix;
                    return true;
                }

                // 宿主变换节点已失效，严禁回退到 LocalTransform 或单位矩阵
                worldMatrix = default;
                return false;
            }

            if (UseLocalTransform)
            {
                worldMatrix = LocalTransform.ToMatrix();
                return true;
            }

            worldMatrix = default;
            return false;
        }

        public ReadOnlySpan<UnifiedVertex> GetVertices()
        {
            StaticMesh? mesh = GetActiveMesh();
            return mesh is not null ? mesh.GetVertices() : ReadOnlySpan<UnifiedVertex>.Empty;
        }

        public ReadOnlySpan<int> GetIndices()
        {
            StaticMesh? mesh = GetActiveMesh();
            return mesh is not null ? mesh.GetIndices() : ReadOnlySpan<int>.Empty;
        }

        public bool EnsureGpuReady(GraphicsDevice graphicsDevice)
        {
            StaticMesh? mesh = GetActiveMesh();
            return mesh is not null && mesh.EnsureGpuReady(graphicsDevice);
        }

        // 仅断开代理引用，绝不释放底层共享 StaticMesh 的 GPU 缓冲
        public void Dispose()
        {
            _targetMesh = null;
            SharedMesh = MeshHandle.Invalid;
        }
    }
}
