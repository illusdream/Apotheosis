#nullable enable

using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Core;
using Apotheosis.Runtime.Particles.Systems;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Apotheosis.Shaders;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;

namespace Apotheosis.Content.Particles
{
    /// <summary>像素化色阶雾粒子硬件实例化渲染系统（对应 <c>FogParticle.fx / InstancedTech</c> 与 <c>UnitQuad2D</c>）。</summary>
    public sealed class FogRenderSystem : InstancedShaderRenderSystemBase<FogRenderData>
    {
        private MeshHandle _cachedUnitQuad;
        private MaterialHandle _material;

        public override void InitializeOnMainThread()
        {
            if (Main.dedServ || RenderManager.IsUnloading || _material.IsValid)
                return;

            Asset<Texture2D> asset = Assets.Particles.Fog;
            asset.Wait();
            Texture2D? tex = asset.Value;

            MaterialHandle handle = RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.FogParticle,
                Particles_FogParticleShader.Technique_InstancedTech, Particles_FogParticleShader.Pass_InstancedTech_DefaultPass,
                BlendState.AlphaBlend, DepthStencilState.None, RasterizerState.CullNone, SamplerState.LinearClamp, fallbackToMagicPixel: false);
            if (!handle.IsValid)
                return;

            if (RenderManager.Materials.TryGet(handle, out ManagedMaterial? mat))
            {
                // 世界像素粒度 2px 贴合泰拉 2x2 像素块感；LinearClamp 采样源贴图可在旋转时抑制像素闪烁且保持横平竖直硬边缘
                mat.PrimaryTextureSlot = Particles_FogParticleShader.Slot_uImage0;
                mat.SetTexture(Particles_FogParticleShader.Slot_uImage0, tex);
                mat.SetFloat(Particles_FogParticleShader.Slot_uWorldPixelSize, 2f);
                mat.SetFloat(Particles_FogParticleShader.Slot_uPosterizeSteps, 5f);
                mat.SetFloat(Particles_FogParticleShader.Slot_uAlphaGain, 1.9f);
                mat.SetFloat(Particles_FogParticleShader.Slot_uRadialFadeStart, 0.60f);
                mat.SetFloat(Particles_FogParticleShader.Slot_uVelocityScale, 180f);
                mat.SetFloat(Particles_FogParticleShader.Slot_uVelocityDissolveStrength, 0.7f);
                mat.SetFloat(Particles_FogParticleShader.Slot_uDissolveSoftness, 0.24f);
                mat.SetFloat(Particles_FogParticleShader.Slot_uFadeInEnd, 0.15f);
                mat.SetFloat(Particles_FogParticleShader.Slot_uEdgeNoiseStrength, 0.38f);
                mat.SetFloat(Particles_FogParticleShader.Slot_uEdgeNoiseScale, 6f);
                mat.SetFloat(Particles_FogParticleShader.Slot_uWarpStrength, 0.14f);
                mat.SetFloat(Particles_FogParticleShader.Slot_uWarpNoiseScale, 3.5f);
            }

            _material = handle;
        }

        protected override void OnBeginPack() => _cachedUnitQuad = RenderManager.Meshes.UnitQuad2D;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override MeshHandle ResolveBaseMesh(in ParticleRenderBase render, in FogRenderData shaderData) => _cachedUnitQuad;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override Vector4 PackCustomData(in ParticleSpatial spatial, in ParticleLife life, in ParticleRenderBase render, in FogRenderData shaderData, in ParticleRenderContext ctx)
        {
            // Custom 布局：[x=整数部形态索引(0..3)+小数部异或噪声种子(0..0.995), y=Life归一化进度(customData1), z=世界速度X(customData2), w=世界速度Y(customData3)]
            Vector3 vel = ctx.IsLocalSpace ? Vector3.TransformNormal(spatial.Velocity, ctx.OriginWorldMatrix) : spatial.Velocity;
            float seed = float.IsFinite(shaderData.NoiseSeed) ? System.Math.Clamp(shaderData.NoiseSeed, 0f, 0.995f) : 0f;
            float packedVariantSeed = (shaderData.VariantIndex & 3) + seed;
            return new Vector4(packedVariantSeed, life.NormalizedAge, vel.X, vel.Y);
        }

        protected override void SubmitBucket(RenderTargetHandle target, MaterialHandle material, MeshHandle instancedMesh, byte subLayer, sbyte sortOrder)
        {
            if (!_material.IsValid)
                return;

            RenderManager.Commands.Submit(target, _material, instancedMesh, subLayer, sortOrder);
        }

        protected override void OnDisposeResources()
        {
            if (!RenderManager.IsUnloading && _material.IsValid)
                RenderManager.Materials.ReleaseProtected(_material);

            _material = MaterialHandle.Invalid;
        }
    }
}
