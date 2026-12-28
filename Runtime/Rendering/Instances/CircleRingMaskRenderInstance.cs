#nullable enable

using System;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Rendering.Commands;
using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.States;
using Apotheosis.Runtime.Rendering.Targets;
using Apotheosis.Shaders;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace Apotheosis.Runtime.Rendering.Instances
{
    /// <summary>基于硬件实例化合批的圆形柔边擦除遮罩渲染实例，内置对象池与全局共享受保护材质。</summary>
    public sealed partial class CircleRingMaskRenderInstance : RingMaskRenderInstance
    {
        private const int MaxPooledInstances = 512;
        private static readonly object _poolLock = new();
        private static readonly BoundedObjectPool<CircleRingMaskRenderInstance> _pool = new(32, MaxPooledInstances, static () => new CircleRingMaskRenderInstance());

        private static readonly object _materialLock = new();
        private static EpochCachedHandle<MaterialHandle> _sharedMaterial;

        private bool _isPooled;

        /// <summary>手动构造一个非池化的圆形擦除遮罩渲染实例，可配合 <see cref="RenderInstanceModule.Register"/> 使用。</summary>
        public CircleRingMaskRenderInstance() { }

        /// <summary>核心全擦半径（像素）。</summary>
        [Bindable]
        public float Radius { get; set; }

        /// <summary>外圈柔边羽化宽度（像素）。</summary>
        [Bindable]
        public float Feather { get; set; }

        private static MaterialHandle SharedMaterial
            => _sharedMaterial.GetOrCreate(_materialLock, static () => RenderManager.IsUnloading, static () => RenderManager.Materials.Epoch, CreateSharedMaterial);

        /// <summary>从内部对象池借用并注册一个圆形擦除遮罩渲染实例，失败或卸载期间返回 <c>null</c>。</summary>
        public static CircleRingMaskRenderInstance? Create(float radius = 0f, float feather = 0f, float opacity = 1f,
            TransformHandle transformNodeHandle = default, RenderTargetHandle? target = null, byte subLayer = 0, sbyte sortOrder = 0)
        {
            if (Main.dedServ || RenderManager.IsUnloading)
                return null;

            CircleRingMaskRenderInstance instance;
            lock (_poolLock)
                instance = _pool.Rent();

            instance._isPooled = true;
            instance.Target = target ?? RenderManager.Sigil.Mask;
            instance.SubLayer = subLayer;
            instance.SortOrder = sortOrder;
            instance.Visible = true;
            instance.TransformNodeHandle = transformNodeHandle;
            instance.LocalTransform = Transform3D.Identity;
            instance.Opacity = opacity;
            instance.Radius = radius;
            instance.Feather = feather;

            try
            {
                RenderInstanceHandle handle = RenderManager.Instances.Register(instance);
                if (!handle.IsValid)
                {
                    instance.ReturnToPool();
                    return null;
                }

                return instance;
            }
            catch
            {
                instance.ReturnToPool();
                throw;
            }
        }

        /// <inheritdoc />
        protected internal override void OnSubmit(RenderCommandModule commands)
        {
            if (!Visible)
                return;

            float radius = MathF.Max(Radius, 0f);
            float feather = MathF.Max(Feather, 0f);
            float opacity = Math.Clamp(Opacity, 0f, 1f);
            float outerRadius = radius + feather;
            if (!float.IsFinite(outerRadius) || !(outerRadius > 0f) || !float.IsFinite(opacity) || !(opacity > 0f))
                return;

            InstancedBatcher? batcher = InstancedBatcher.Instance;
            if (batcher is null)
                return;

            MaterialHandle materialHandle = SharedMaterial;
            if (!materialHandle.IsValid)
                return;

            MeshHandle quad = RenderManager.Meshes.UnitQuad2D;
            if (!quad.IsValid)
                return;

            float diameter = outerRadius * 2f;
            Matrix quadMatrix = Matrix.CreateScale(diameter, diameter, 1f);
            if (!TryBuildWorldMatrix(in quadMatrix, out Matrix worldMatrix))
                return;

            // Custom: (innerNorm, invFeatherWidth, opacity, 0)，供 PS 无分支求值圆形柔边遮罩
            float innerNorm = radius / outerRadius;
            float invFeatherWidth = feather > 1e-5f ? outerRadius / feather : 1e5f;
            var maskParams = new Vector4(innerNorm, invFeatherWidth, opacity, 0f);
            InstanceData data = InstanceData.FromMatrix(in worldMatrix, Vector4.One, maskParams);
            batcher.Submit(Target, materialHandle, quad, in data, SubLayer, SortOrder);
        }

        /// <inheritdoc />
        protected internal override void OnReleased()
        {
            if (Handle.IsValid)
                return;

            if (_isPooled)
                ReturnToPool();
        }

        private static MaterialHandle CreateSharedMaterial()
        {
            return RenderManager.Materials.CreateProtected(
                Assets.Shaders.Core.CircleRingMask,
                Core_CircleRingMaskShader.Technique_InstancedTech,
                Core_CircleRingMaskShader.Pass_InstancedTech_DefaultPass,
                RenderBlendStates.EraseMaskBlend, DepthStencilState.None, RasterizerState.CullNone,
                fallbackToMagicPixel: false);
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
            ResetMaskDefaults();
            Radius = 0f;
            Feather = 0f;
        }
    }
}
