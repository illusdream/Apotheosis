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
    /// <summary>A 界通用几何珠光微粒硬件实例化双 Pass 渲染系统（全 A 界同材质自动合批，零拷贝同步提交至主画面与 <c>PostProcess.BloomMask</c>）。</summary>
    public sealed class ARealmPearlRenderSystem : InstancedShaderRenderSystemBase<ARealmPearlRenderData>
    {
        private MeshHandle _cachedUnitQuad;
        private MaterialHandle _baseMaterial;
        private MaterialHandle _bloomMaterial;

        public override void InitializeOnMainThread()
        {
            if (Main.dedServ || RenderManager.IsUnloading || _baseMaterial.IsValid)
                return;

            Texture2D? atlasTex = LoadTextureSync(Assets.Texture.Particles.ARealmGeomAtlas);
            Texture2D? lutTex = LoadTextureSync(Assets.Texture.Lut.ARealmPearlescentLut);

            // 成对创建 MainPass(Additive) 与 BloomPass(Additive)，由本系统零拷贝同步提交
            MaterialHandle baseHandle = RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.ARealmPearlParticle,
                Particles_ARealmPearlParticleShader.Technique_InstancedTech, Particles_ARealmPearlParticleShader.Pass_InstancedTech_MainPass,
                BlendState.Additive, DepthStencilState.None, RasterizerState.CullNone, SamplerState.LinearClamp, fallbackToMagicPixel: false);
            if (!baseHandle.IsValid)
                return;

            MaterialHandle bloomHandle = RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.ARealmPearlParticle,
                Particles_ARealmPearlParticleShader.Technique_InstancedTech, Particles_ARealmPearlParticleShader.Pass_InstancedTech_BloomPass,
                BlendState.Additive, DepthStencilState.None, RasterizerState.CullNone, SamplerState.LinearClamp, fallbackToMagicPixel: false);

            ApplyARealmPearlParams(baseHandle, atlasTex, lutTex);
            ApplyARealmPearlParams(bloomHandle, atlasTex, lutTex);

            _baseMaterial = baseHandle;
            _bloomMaterial = bloomHandle;
        }

        protected override void OnBeginPack() => _cachedUnitQuad = RenderManager.Meshes.UnitQuad2D;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override MeshHandle ResolveBaseMesh(in ParticleRenderBase render, in ARealmPearlRenderData shaderData) => _cachedUnitQuad;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override Vector4 PackCustomData(in ParticleSpatial spatial, in ParticleLife life, in ParticleRenderBase render, in ARealmPearlRenderData shaderData, in ParticleRenderContext ctx)
        {
            // InstCustom 布局：[x=随机种子(0..1), y=2x2图集形态索引(0..3), z=Life归一化进度, w=亮度/闪烁倍率]
            float seed = float.IsFinite(shaderData.Seed) ? shaderData.Seed : 0f;
            float brightness = float.IsFinite(shaderData.Brightness) && shaderData.Brightness >= 0f ? shaderData.Brightness : 1f;
            return new Vector4(seed, shaderData.ShapeIndex & 3, life.NormalizedAge, brightness);
        }

        protected override void SubmitBucket(RenderTargetHandle target, MaterialHandle material, MeshHandle instancedMesh, byte subLayer, short sortOrder)
        {
            if (!_baseMaterial.IsValid)
                return;

            RenderManager.Commands.Submit(target, _baseMaterial, instancedMesh, subLayer, sortOrder);

            if (!RenderManager.PostProcess.Bloom.IsEffective)
                return;

            RenderTargetHandle bloomTarget = RenderManager.PostProcess.BloomMask;
            if (bloomTarget.Id != 0 && target != bloomTarget && _bloomMaterial.IsValid)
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

        private static void ApplyARealmPearlParams(MaterialHandle handle, Texture2D? atlasTex, Texture2D? lutTex)
        {
            if (!RenderManager.Materials.TryGet(handle, out ManagedMaterial? mat))
                return;

            // 两 Pass 严格连续绑定 s0=ARealmGeomAtlas (LinearClamp), s1=ARealmPearlescentLut (LinearWrap)
            mat.PrimaryTextureSlot = Particles_ARealmPearlParticleShader.Slot_uImage0;
            mat.Sampler0 = SamplerState.LinearClamp;
            mat.Sampler1 = SamplerState.LinearWrap;
            mat.SetTexture(Particles_ARealmPearlParticleShader.Slot_uImage0, atlasTex);
            mat.SetTexture(Particles_ARealmPearlParticleShader.Slot_uImage1, lutTex);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uWorldPixelSize, 2f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uColorGridSize, 48f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uTintRatio, 0.72f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uWhiteCore, 0.68f);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uBloomIntensity, 0.95f);
        }

        private static Texture2D? LoadTextureSync(Asset<Texture2D> asset)
        {
            asset.Wait();
            return asset.Value;
        }
    }
}
