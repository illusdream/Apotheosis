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
    /// <summary>A 界通用菱形珠光微粒硬件实例化双 Pass 渲染系统（全 A 界同材质自动合批，零拷贝同步提交至主画面与 <c>PostProcess.BloomMask</c>）。</summary>
    public sealed class ARealmPearlRenderSystem : InstancedShaderRenderSystemBase<ARealmPearlRenderData>
    {
        private MeshHandle _cachedUnitQuad;
        private MaterialHandle _baseMaterial;
        private MaterialHandle _bloomMaterial;

        public override void InitializeOnMainThread()
        {
            if (Main.dedServ || RenderManager.IsUnloading || _baseMaterial.IsValid)
                return;

            Texture2D? lutTex = LoadTextureSync(Assets.Texture.Lut.ARealmPearlescentLut);
            Texture2D? halftoneTex = LoadTextureSync(Assets.Texture.Halftone.Halftone_BiDirDiagBayer_4x4);

            // 成对创建 MainPass(Additive) 与 BloomPass(Additive)，由本系统零拷贝同步提交
            MaterialHandle baseHandle = RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.ARealmPearlParticle,
                Particles_ARealmPearlParticleShader.Technique_InstancedTech, Particles_ARealmPearlParticleShader.Pass_InstancedTech_MainPass,
                BlendState.Additive, DepthStencilState.None, RasterizerState.CullNone, SamplerState.LinearWrap, fallbackToMagicPixel: false);
            if (!baseHandle.IsValid)
                return;

            MaterialHandle bloomHandle = RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.ARealmPearlParticle,
                Particles_ARealmPearlParticleShader.Technique_InstancedTech, Particles_ARealmPearlParticleShader.Pass_InstancedTech_BloomPass,
                BlendState.Additive, DepthStencilState.None, RasterizerState.CullNone, SamplerState.LinearWrap, fallbackToMagicPixel: false);

            ApplyARealmPearlParams(baseHandle, lutTex, halftoneTex);
            ApplyARealmPearlParams(bloomHandle, lutTex, halftoneTex);

            _baseMaterial = baseHandle;
            _bloomMaterial = bloomHandle;
        }

        protected override void OnBeginPack() => _cachedUnitQuad = RenderManager.Meshes.UnitQuad2D;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override MeshHandle ResolveBaseMesh(in ParticleRenderBase render, in ARealmPearlRenderData shaderData) => _cachedUnitQuad;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override Vector4 PackCustomData(in ParticleSpatial spatial, in ParticleLife life, in ParticleRenderBase render, in ARealmPearlRenderData shaderData, in ParticleRenderContext ctx)
        {
            // InstCustom 布局：[x=随机种子(0..1), y=保留(0), z=Life归一化进度, w=亮度/闪烁倍率]
            float seed = float.IsFinite(shaderData.Seed) ? shaderData.Seed : 0f;
            float brightness = float.IsFinite(shaderData.Brightness) && shaderData.Brightness >= 0f ? shaderData.Brightness : 1f;
            return new Vector4(seed, 0f, life.NormalizedAge, brightness);
        }

        protected override void SubmitBucket(RenderTargetHandle target, MaterialHandle material, MeshHandle instancedMesh, byte subLayer, sbyte sortOrder)
        {
            if (!RenderManager.Targets.IsAlive(target) || !_baseMaterial.IsValid)
                return;

            RenderManager.Commands.Submit(target, _baseMaterial, instancedMesh, subLayer, sortOrder);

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

        private static void ApplyARealmPearlParams(MaterialHandle handle, Texture2D? lutTex, Texture2D? halftoneTex)
        {
            if (!RenderManager.Materials.TryGet(handle, out ManagedMaterial? mat))
                return;

            // MainPass 严格连续绑定 s0=ARealmPearlescentLut (LinearWrap), s1=Halftone_BiDirDiagBayer_4x4 (PointWrap)；BloomPass 连续使用 s0
            mat.PrimaryTextureSlot = Particles_ARealmPearlParticleShader.Slot_uImage0;
            mat.Sampler0 = SamplerState.LinearWrap;
            mat.Sampler1 = SamplerState.PointWrap;
            mat.SetTexture(Particles_ARealmPearlParticleShader.Slot_uImage0, lutTex);
            mat.SetTexture(Particles_ARealmPearlParticleShader.Slot_uImage1, halftoneTex);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uWorldPixelSize, 1f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uColorGridSize, 48f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uTintRatio, 0.72f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uWhiteCore, 0.68f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uBloomIntensity, 1f);
            // BiDirDiagBayer 4x4 粒子局部等比整数像素半调参数（[0, 0.50]^2 保高能主体实心，后半段寿命整颗半调瓦解）
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uHalftoneInvSize, 0.25f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uHalftoneLumaWeight, 0.70f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uHalftoneAlphaWeight, 0.30f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uHalftoneRangeMin, 0.0f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uHalftoneRangeMax, 0.50f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uHalftoneFloor, 0.45f);
        }

        private static Texture2D? LoadTextureSync(Asset<Texture2D> asset)
        {
            asset.Wait();
            return asset.Value;
        }
    }
}
