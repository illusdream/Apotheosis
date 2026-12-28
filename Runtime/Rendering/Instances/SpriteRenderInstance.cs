#nullable enable

using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Rendering.Commands;
using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace Apotheosis.Runtime.Rendering.Instances
{
    /// <summary>基于硬件实例化合批的持久化 2D 精灵渲染实例，内置对象池与受保护共享材质懒解析。</summary>
    public sealed partial class SpriteRenderInstance : RenderInstance
    {
        private const int MaxPooledInstances = 512;
        private static readonly Vector2 DefaultPivot = new(0.5f, 0.5f);
        private static readonly object _poolLock = new();
        private static readonly BoundedObjectPool<SpriteRenderInstance> _pool = new(32, MaxPooledInstances, static () => new SpriteRenderInstance());

        private bool _isPooled;
        private Texture2D? _texture;
        private bool _useWorldLight = true;
        private BlendState _blendState = BlendState.AlphaBlend;
        private SamplerState _samplerState = SamplerState.PointClamp;
        private MaterialHandle _resolvedMaterial;
        private int _resolvedMaterialEpoch = -1;
        private bool _materialDirty = true;

        /// <summary>手动构造一个非池化的精灵渲染实例，可配合 <see cref="RenderInstanceModule.Register"/> 使用。</summary>
        public SpriteRenderInstance()
        {
            Target = RenderTargetHandle.Invalid;
        }

        /// <summary>精灵绘制贴图。</summary>
        public Texture2D? Texture
        {
            get => _texture;
            set
            {
                if (!ReferenceEquals(_texture, value))
                {
                    _texture = value;
                    _materialDirty = true;
                }
            }
        }

        /// <summary>是否启用世界光照着色（默认 <c>true</c>）。</summary>
        public bool UseWorldLight
        {
            get => _useWorldLight;
            set
            {
                if (_useWorldLight != value)
                {
                    _useWorldLight = value;
                    _materialDirty = true;
                }
            }
        }

        /// <summary>混合状态（默认 <see cref="BlendState.AlphaBlend"/>）。</summary>
        public BlendState BlendState
        {
            get => _blendState;
            set
            {
                BlendState next = value ?? BlendState.AlphaBlend;
                if (!ReferenceEquals(_blendState, next))
                {
                    _blendState = next;
                    _materialDirty = true;
                }
            }
        }

        /// <summary>采样器状态（默认 <see cref="SamplerState.PointClamp"/>）。</summary>
        public SamplerState SamplerState
        {
            get => _samplerState;
            set
            {
                SamplerState next = value ?? SamplerState.PointClamp;
                if (!ReferenceEquals(_samplerState, next))
                {
                    _samplerState = next;
                    _materialDirty = true;
                }
            }
        }

        /// <summary>可选绑定的 3D 变换节点句柄。</summary>
        public TransformHandle TransformNodeHandle { get; set; }

        /// <summary>局部空间变换偏移。</summary>
        public Transform3D LocalTransform { get; set; } = Transform3D.Identity;

        /// <summary>世界像素尺寸。</summary>
        [Bindable]
        public Vector2 Size { get; set; }

        /// <summary>归一化锚点（默认 <c>(0.5, 0.5)</c> 中心对齐）。</summary>
        [Bindable]
        public Vector2 Pivot { get; set; } = DefaultPivot;

        /// <summary>归一化 UV 矩形 <c>(u0, v0, du, dv)</c>。</summary>
        [Bindable]
        public Vector4 UvRect { get; set; } = InstanceData.FullUvRect;

        /// <summary>线性/HDR 乘色（默认 <c>(1, 1, 1, 1)</c>）。</summary>
        [Bindable]
        public Vector4 Color { get; set; } = Vector4.One;

        /// <summary>是否沿局部锚点水平镜像翻转。</summary>
        [Bindable]
        public bool FlipX { get; set; }

        /// <summary>是否沿局部锚点垂直镜像翻转。</summary>
        [Bindable]
        public bool FlipY { get; set; }

        /// <summary>从内部对象池借用并注册一个精灵渲染实例，返回代际句柄。</summary>
        public static RenderInstanceHandle Create(RenderTargetHandle target, Texture2D? texture, TransformHandle transformNodeHandle = default, Vector2? size = null,
            byte subLayer = 0, sbyte sortOrder = 0, bool useWorldLight = true, BlendState? blendState = null, SamplerState? samplerState = null)
        {
            if (Main.dedServ || RenderManager.IsUnloading)
                return RenderInstanceHandle.Invalid;

            SpriteRenderInstance inst;
            lock (_poolLock)
                inst = _pool.Rent();

            inst._isPooled = true;
            inst.Target = target;
            inst.SubLayer = subLayer;
            inst.SortOrder = sortOrder;
            inst.Visible = true;
            inst.TransformNodeHandle = transformNodeHandle;
            inst.LocalTransform = Transform3D.Identity;
            inst.UseWorldLight = useWorldLight;
            inst.BlendState = blendState ?? BlendState.AlphaBlend;
            inst.SamplerState = samplerState ?? SamplerState.PointClamp;
            inst.Texture = texture;
            inst.Pivot = DefaultPivot;
            inst.UvRect = InstanceData.FullUvRect;
            inst.Color = Vector4.One;
            inst.FlipX = false;
            inst.FlipY = false;

            if (size.HasValue)
                inst.Size = size.Value;
            else if (texture is { IsDisposed: false })
                inst.Size = new Vector2(texture.Width, texture.Height);
            else
                inst.Size = Vector2.Zero;

            try
            {
                RenderInstanceHandle handle = RenderManager.Instances.Register(inst);
                if (!handle.IsValid)
                    inst.ReturnToPool();

                return handle;
            }
            catch
            {
                inst.ReturnToPool();
                throw;
            }
        }

        /// <summary>向内置渲染目标从内部对象池借用并注册一个精灵渲染实例。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static RenderInstanceHandle Create(BuiltInRenderTarget target, Texture2D? texture, TransformHandle transformNodeHandle = default, Vector2? size = null,
            byte subLayer = 0, sbyte sortOrder = 0, bool useWorldLight = true, BlendState? blendState = null, SamplerState? samplerState = null)
            => Create(BuiltInRenderTargets.Get(target), texture, transformNodeHandle, size, subLayer, sortOrder, useWorldLight, blendState, samplerState);

        /// <summary>切换贴图，可选同步尺寸为贴图宽高。</summary>
        public SpriteRenderInstance SetTexture(Texture2D? texture, bool syncSize = false)
        {
            Texture = texture;
            if (syncSize)
            {
                if (texture is { IsDisposed: false })
                    Size = new Vector2(texture.Width, texture.Height);
                else
                    Size = Vector2.Zero;
            }

            return this;
        }

        /// <summary>设置归一化 UV 区域及可选像素尺寸。</summary>
        public SpriteRenderInstance SetRegion(Vector4 uvRect, Vector2? size = null)
        {
            UvRect = uvRect;
            if (size.HasValue)
                Size = size.Value;

            return this;
        }

        /// <summary>按当前贴图像素坐标设置裁切矩形，默认同步更新精灵尺寸。</summary>
        public SpriteRenderInstance SetSourceRect(Rectangle sourceRect, bool syncSize = true)
        {
            if (_texture is { IsDisposed: false, Width: > 0, Height: > 0 })
            {
                float invW = 1f / _texture.Width;
                float invH = 1f / _texture.Height;
                UvRect = new Vector4(sourceRect.X * invW, sourceRect.Y * invH, sourceRect.Width * invW, sourceRect.Height * invH);
            }
            else
            {
                UvRect = InstanceData.FullUvRect;
            }

            if (syncSize)
                Size = new Vector2(sourceRect.Width, sourceRect.Height);

            return this;
        }

        /// <summary>使用标准 RGBA <see cref="Microsoft.Xna.Framework.Color"/> 设置颜色。</summary>
        public SpriteRenderInstance SetColor(Color color)
        {
            Color = color.ToVector4();
            return this;
        }

        /// <summary>使用线性/HDR <see cref="Vector4"/> 设置颜色。</summary>
        public SpriteRenderInstance SetColor(Vector4 color)
        {
            Color = color;
            return this;
        }

        /// <inheritdoc />
        protected internal override void OnSubmit(RenderCommandModule commands)
        {
            if (!Visible || _texture is null || _texture.IsDisposed || !(Size.X > 0f) || !(Size.Y > 0f))
                return;

            // 绑定了宿主变换节点但已失效时直接隐藏，严禁回退到原点
            TransformNode? node = null;
            if (TransformNodeHandle != TransformHandle.Invalid && !TransformNodeHandle.TryGetNode(out node))
                return;

            InstancedBatcher? batcher = InstancedBatcher.Instance;
            if (batcher is null)
                return;

            if (!EnsureMaterialResolved())
                return;

            MeshHandle quad = RenderManager.Meshes.UnitQuad2D;
            if (!quad.IsValid)
                return;

            // XNA 行向量：T(-pivotOffset) * S(sx, sy, 1) * Local * NodeWorld
            float sx = FlipX ? -Size.X : Size.X;
            float sy = FlipY ? -Size.Y : Size.Y;
            float pivotOffsetX = Pivot.X - 0.5f;
            float pivotOffsetY = Pivot.Y - 0.5f;
            var quadMatrix = new Matrix(
                sx, 0f, 0f, 0f,
                0f, sy, 0f, 0f,
                0f, 0f, 1f, 0f,
                -pivotOffsetX * sx, -pivotOffsetY * sy, 0f, 1f);

            Matrix worldMatrix = LocalTransform == Transform3D.Identity
                ? quadMatrix
                : quadMatrix * LocalTransform.ToMatrix();

            if (node is not null)
                worldMatrix *= node.WorldMatrix;

            InstanceData data = InstanceData.FromMatrix(in worldMatrix, Color, UvRect);
            batcher.Submit(Target, _resolvedMaterial, quad, in data, SubLayer, SortOrder);
        }

        /// <inheritdoc />
        protected internal override void OnReleased()
        {
            if (Handle.IsValid)
                return;

            if (_isPooled)
                ReturnToPool();
        }

        private bool EnsureMaterialResolved()
        {
            int epoch = RenderManager.Materials.Epoch;
            if (_materialDirty || !_resolvedMaterial.IsValid || _resolvedMaterialEpoch != epoch)
            {
                Texture2D texture = _texture!;
                _resolvedMaterial = _useWorldLight
                    ? RenderManager.Materials.GetOrCreateLitInstancedMaterial(texture, _blendState, _samplerState)
                    : RenderManager.Materials.GetOrCreateInstancedMaterial(texture, _blendState, _samplerState);
                _resolvedMaterialEpoch = epoch;
                _materialDirty = false;
            }

            return _resolvedMaterial.IsValid;
        }

        private void ReturnToPool()
        {
            ResetForPool();
            if (RenderManager.IsUnloading)
                return;

            lock (_poolLock)
                _pool.Return(this);
        }

        private void ResetForPool()
        {
            _isPooled = false;
            Handle = RenderInstanceHandle.Invalid;
            Target = RenderTargetHandle.Invalid;
            SubLayer = 0;
            SortOrder = 0;
            Visible = true;
            _texture = null;
            _useWorldLight = true;
            _blendState = BlendState.AlphaBlend;
            _samplerState = SamplerState.PointClamp;
            _resolvedMaterial = MaterialHandle.Invalid;
            _resolvedMaterialEpoch = -1;
            _materialDirty = true;
            TransformNodeHandle = default;
            LocalTransform = Transform3D.Identity;
            Size = Vector2.Zero;
            Pivot = DefaultPivot;
            UvRect = InstanceData.FullUvRect;
            Color = Vector4.One;
            FlipX = false;
            FlipY = false;
        }
    }
}
