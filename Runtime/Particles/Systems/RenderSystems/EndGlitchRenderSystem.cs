#nullable enable

using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Core;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Apotheosis.Shaders;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace Apotheosis.Runtime.Particles.Systems
{
    /// <summary>终焉撕裂故障粒子硬件实例化渲染系统（支持同网格零拷贝附加提交至 <c>PostProcess.BloomMask</c>）。</summary>
    public sealed class EndGlitchRenderSystem : InstancedShaderRenderSystemBase<EndGlitchRenderData>
    {
        private MeshHandle _cachedUnitQuad;
        private MaterialHandle _baseMaterial;
        private MaterialHandle _bloomMaterial;

        public override void InitializeOnMainThread()
        {
            if (Main.dedServ || RenderManager.IsUnloading || _baseMaterial.IsValid)
                return;

            // 成对创建 MainPass(AlphaBlend) 与 BloomPass(Additive)，由本系统零拷贝同步提交至 PostProcess.BloomMask
            MaterialHandle baseHandle = RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.EndGlitchParticle,
                Particles_EndGlitchParticleShader.Technique_InstancedTech, Particles_EndGlitchParticleShader.Pass_InstancedTech_MainPass,
                BlendState.AlphaBlend, DepthStencilState.None, RasterizerState.CullNone, SamplerState.PointClamp, fallbackToMagicPixel: false);
            if (!baseHandle.IsValid)
                return;

            MaterialHandle bloomHandle = RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.EndGlitchParticle,
                Particles_EndGlitchParticleShader.Technique_InstancedTech, Particles_EndGlitchParticleShader.Pass_InstancedTech_BloomPass,
                BlendState.Additive, DepthStencilState.None, RasterizerState.CullNone, SamplerState.PointClamp, fallbackToMagicPixel: false);

            ApplyEndGlitchParams(baseHandle);
            ApplyEndGlitchParams(bloomHandle);

            _baseMaterial = baseHandle;
            _bloomMaterial = bloomHandle;
        }

        protected override void OnBeginPack() => _cachedUnitQuad = RenderManager.Meshes.UnitQuad2D;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override MeshHandle ResolveBaseMesh(in ParticleRenderBase render, in EndGlitchRenderData shaderData) => _cachedUnitQuad;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override Vector4 PackCustomData(in ParticleSpatial spatial, in ParticleLife life, in ParticleRenderBase render, in EndGlitchRenderData shaderData, in ParticleRenderContext ctx)
        {
            // Custom 布局：[x=粒子固定随机种子(0..1), y=Life归一化进度, z=保留, w=保留]
            float seed = float.IsFinite(shaderData.Seed) ? shaderData.Seed : 0f;
            return new Vector4(seed, life.NormalizedAge, 0f, 0f);
        }

        protected override void SubmitBucket(RenderTargetHandle target, MaterialHandle material, MeshHandle instancedMesh, byte subLayer, sbyte sortOrder)
        {
            if (!RenderManager.Targets.IsAlive(target) || !_baseMaterial.IsValid)
                return;

            RenderManager.Commands.Submit(target, _baseMaterial, instancedMesh, subLayer, sortOrder);

            // 主通道绘制后复用同一份 InstancedMesh 零拷贝提交 BloomPass 至选择性 BloomMask
            if (!RenderManager.PostProcess.Bloom.IsEffective)
                return;

            RenderTargetHandle bloomTarget = RenderManager.PostProcess.BloomMask;
            if (bloomTarget.IsValid && target != bloomTarget && _bloomMaterial.IsValid)
                RenderManager.Commands.Submit(bloomTarget, _bloomMaterial, instancedMesh, subLayer, sortOrder);
        }

        protected override void OnDisposeResources()
        {
            if (!RenderManager.IsUnloading)
            {
                if (_baseMaterial.IsValid)
                    RenderManager.Materials.ReleaseProtected(_baseMaterial);
                if (_bloomMaterial.IsValid)
                    RenderManager.Materials.ReleaseProtected(_bloomMaterial);
            }

            _baseMaterial = MaterialHandle.Invalid;
            _bloomMaterial = MaterialHandle.Invalid;
        }

        private static void ApplyEndGlitchParams(MaterialHandle handle)
        {
            if (!RenderManager.Materials.TryGet(handle, out ManagedMaterial? mat))
                return;

            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uGridSize, 28f);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uChromaticOffsetPx, 2f);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uChromaticYScale, 0.22f);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uChromaticAlpha, 0.30f);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uChromaticRowThreshold, 0.70f);
            mat.SetVector2(Particles_EndGlitchParticleShader.Slot_uPixelGrid, new Vector2(34f, 23f));
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uShearStrength, 1.0f);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uOverloadRatio, 0.35f);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uDissolveStart, 0.30f);
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uVoidColor, new Vector3(0.015f, 0.002f, 0.004f));
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uDarkMaroonColor, new Vector3(0.35f, 0.008f, 0.018f));
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uCrimsonColor, new Vector3(0.96f, 0.02f, 0.05f));
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uOverloadColor, new Vector3(1.0f, 0.09f, 0.06f));
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uCrimsonBloomColor, new Vector3(2.35f, 0.03f, 0.06f));
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uOverloadBloomColor, new Vector3(2.75f, 0.10f, 0.07f));
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uPosColor, new Vector3(0.04f, 0.42f, 0.95f));
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uNegColor, new Vector3(0f, 0.78f, 0.15f));
        }
    }
}
