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
using ReLogic.Content;
using Terraria;

namespace Apotheosis.Runtime.Particles.Systems
{
    /// <summary>相位折跃空间切口粒子硬件实例化双 Pass 渲染系统（同网格零拷贝同步提交至主画面与 <c>PostProcess.BloomMask</c>）。</summary>
    public sealed class PhaseWarpRenderSystem : InstancedShaderRenderSystemBase<PhaseWarpRenderData>
    {
        private MeshHandle _cachedUnitQuad;
        private MaterialHandle _baseMaterial;
        private MaterialHandle _bloomMaterial;

        public override void InitializeOnMainThread()
        {
            if (Main.dedServ || RenderManager.IsUnloading || _baseMaterial.IsValid)
                return;

            // 同步加载原版光之驱逐弹幕序列帧（Projectile_974）、四方连续无缝 FBM 噪声图、A 界共享珠光 LUT 与 4x4 双向斜排半调阈值图
            Texture2D? slashTex = LoadTextureSync(VanillaAssets.Vfx.LightsBaneSlash);
            Texture2D? noiseTex = LoadTextureSync(Assets.Texture.Noise.SeamlessFbmNoise);
            Texture2D? lutTex = LoadTextureSync(Assets.Texture.Lut.ARealmPearlescentLut);
            Texture2D? halftoneTex = LoadTextureSync(Assets.Texture.Halftone.Halftone_BiDirDiagBayer_4x4);

            // 成对创建 MainPass(Additive) 与 BloomPass(Additive)，由本系统零拷贝同步提交
            MaterialHandle baseHandle = RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.PhaseWarpParticle,
                Particles_PhaseWarpParticleShader.Technique_InstancedTech, Particles_PhaseWarpParticleShader.Pass_InstancedTech_MainPass,
                BlendState.Additive, DepthStencilState.None, RasterizerState.CullNone, SamplerState.LinearClamp, fallbackToMagicPixel: false);
            if (!baseHandle.IsValid)
                return;

            MaterialHandle bloomHandle = RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.PhaseWarpParticle,
                Particles_PhaseWarpParticleShader.Technique_InstancedTech, Particles_PhaseWarpParticleShader.Pass_InstancedTech_BloomPass,
                BlendState.Additive, DepthStencilState.None, RasterizerState.CullNone, SamplerState.LinearClamp, fallbackToMagicPixel: false);

            ApplyPhaseWarpParams(baseHandle, slashTex, noiseTex, lutTex, halftoneTex);
            ApplyPhaseWarpParams(bloomHandle, slashTex, noiseTex, lutTex, halftoneTex);

            _baseMaterial = baseHandle;
            _bloomMaterial = bloomHandle;
        }

        protected override void OnBeginPack() => _cachedUnitQuad = RenderManager.Meshes.UnitQuad2D;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override MeshHandle ResolveBaseMesh(in ParticleRenderBase render, in PhaseWarpRenderData shaderData) => _cachedUnitQuad;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override Vector4 PackCustomData(in ParticleSpatial spatial, in ParticleLife life, in ParticleRenderBase render, in PhaseWarpRenderData shaderData, in ParticleRenderContext ctx)
        {
            // InstCustom 布局：[x=随机种子(0..1), y=Life归一化进度, z=flowDir(+1起点向内/-1落点向外), w=保留]
            float seed = float.IsFinite(shaderData.Seed) ? shaderData.Seed : 0f;
            float flowDir = shaderData.FlowDir >= 0f ? 1f : -1f;
            return new Vector4(seed, life.NormalizedAge, flowDir, 0f);
        }

        protected override void SubmitBucket(RenderTargetHandle target, MaterialHandle material, MeshHandle instancedMesh, byte subLayer, sbyte sortOrder)
        {
            if (!RenderManager.Targets.IsAlive(target) || !_baseMaterial.IsValid)
                return;

            RenderManager.Commands.Submit(target, _baseMaterial, instancedMesh, subLayer, sortOrder);

            // 主通道绘制后复用同一份 InstancedMesh 零拷贝附加提交 BloomPass 至选择性 BloomMask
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

        private static void ApplyPhaseWarpParams(MaterialHandle handle, Texture2D? slashTex, Texture2D? noiseTex, Texture2D? lutTex, Texture2D? halftoneTex)
        {
            if (!RenderManager.Materials.TryGet(handle, out ManagedMaterial? mat))
                return;

            // 严格连续绑定 s0=Projectile_974 (LinearClamp), s1=SeamlessFbmNoise (LinearWrap), s2=ARealmPearlescentLut (LinearWrap), s3=Halftone_BiDirDiagBayer_4x4 (PointWrap)
            mat.PrimaryTextureSlot = Particles_PhaseWarpParticleShader.Slot_uImage0;
            mat.Sampler0 = SamplerState.LinearClamp;
            mat.Sampler1 = SamplerState.LinearWrap;
            mat.Sampler2 = SamplerState.LinearWrap;
            mat.Sampler3 = SamplerState.PointWrap;
            mat.SetTexture(Particles_PhaseWarpParticleShader.Slot_uImage0, slashTex);
            mat.SetTexture(Particles_PhaseWarpParticleShader.Slot_uImage1, noiseTex);
            mat.SetTexture(Particles_PhaseWarpParticleShader.Slot_uImage2, lutTex);
            mat.SetTexture(Particles_PhaseWarpParticleShader.Slot_uImage3, halftoneTex);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uWorldPixelSize, 1f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uWhiteCore, 0.28f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uIridWeight, 1.60f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uBloomIntensity, 1.35f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uOpacity, 1.0f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uShortAxisShrinkPow, 1.35f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uStaticRadius, 0.26f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uFlowTransition, 0.14f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uRadialWarpStrength, 0.18f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uFlowSpeed, 1.80f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uNoiseScale, 1.45f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uDissolveStart, 0.32f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uDissolveNoiseWeight, 0.68f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uTotalAtlasFrames, 13f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uAnimFrameCount, 6f);
            // BiDirDiagBayer 4x4 公共半调参数（[0, 0.50]^2 保主体 100% 实心，外缘软调制 Floor=0.45）
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uHalftoneInvSize, 0.25f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uHalftoneLumaWeight, 0.70f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uHalftoneAlphaWeight, 0.30f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uHalftoneRangeMin, 0.0f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uHalftoneRangeMax, 0.50f);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uHalftoneFloor, 0.45f);
        }

        private static Texture2D? LoadTextureSync(Asset<Texture2D> asset)
        {
            asset.Wait();
            return asset.Value;
        }
    }
}
