#nullable enable

using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Particles.Systems;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Shaders;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;

namespace Apotheosis.Materials
{
    /// <summary>粒子特种着色器材质预设与工厂。</summary>
    public static class ParticleMaterials
    {
        private static readonly object _lock = new();
        private static EpochCachedHandle<MaterialHandle> _fogAlpha;
        private static EpochCachedHandle<MaterialHandle> _endGlitch;

        /// <summary>默认世界像素对齐色阶雾粒子受保护单例材质（绑定 <c>Assets.Particles.Fog</c> 与 <c>FogParticle.fx / InstancedTech</c>）。</summary>
        public static MaterialHandle FogAlpha => _fogAlpha.GetOrCreate(_lock, static () => Main.dedServ || RenderManager.IsUnloading, static () => RenderManager.Materials.Epoch, CreateDefaultFogAlpha);

        /// <summary>默认终焉撕裂故障粒子受保护单例材质（绑定 <c>EndGlitchParticle.fx / InstancedTech</c> 并自动挂载 <c>BloomPass</c>）。</summary>
        public static MaterialHandle EndGlitch => _endGlitch.GetOrCreate(_lock, static () => Main.dedServ || RenderManager.IsUnloading, static () => RenderManager.Materials.Epoch, CreateDefaultEndGlitch);

        /// <summary>创建可自定义终焉撕裂几何、RGB 三原色差与 life 步进消融的持久化粒子材质（同步注册配套 <c>BloomPass</c>）。</summary>
        public static MaterialHandle CreateEndGlitchMaterial(float gridSize = 28f, float chromaticOffsetPx = 2f, float chromaticYScale = 0.22f,
            float chromaticAlpha = 0.30f, float chromaticRowThreshold = 0.70f, Vector2? pixelGrid = null,
            float shearStrength = 1.0f, float overloadRatio = 0.35f, float dissolveStart = 0.30f,
            Vector3? voidColor = null, Vector3? darkMaroonColor = null, Vector3? crimsonColor = null, Vector3? overloadColor = null,
            Vector3? crimsonBloomColor = null, Vector3? overloadBloomColor = null,
            Vector3? posColor = null, Vector3? negColor = null, BlendState? blendState = null)
        {
            if (Main.dedServ || RenderManager.IsUnloading)
                return MaterialHandle.Invalid;

            return CreateEndGlitchMaterialPair(isProtected: false, gridSize, chromaticOffsetPx, chromaticYScale, chromaticAlpha, chromaticRowThreshold,
                pixelGrid ?? new Vector2(34f, 23f), shearStrength, overloadRatio, dissolveStart,
                voidColor ?? new Vector3(0.015f, 0.002f, 0.004f), darkMaroonColor ?? new Vector3(0.35f, 0.008f, 0.018f),
                crimsonColor ?? new Vector3(0.96f, 0.02f, 0.05f), overloadColor ?? new Vector3(1.0f, 0.09f, 0.06f),
                crimsonBloomColor ?? new Vector3(2.35f, 0.03f, 0.06f), overloadBloomColor ?? new Vector3(2.75f, 0.10f, 0.07f),
                posColor ?? new Vector3(0.04f, 0.42f, 0.95f), negColor ?? new Vector3(0f, 0.78f, 0.15f), blendState);
        }

        /// <summary>创建可自定义世界像素大小、径向防硬边、FBM 扭曲、色阶数与消融边缘噪声的持久化雾粒子材质。</summary>
        public static MaterialHandle CreateFogMaterial(float worldPixelSize = 4f, float posterizeSteps = 5f, float alphaGain = 1.9f,
            float radialFadeStart = 0.60f, float velocityScale = 180f, float velocityDissolveStrength = 0.7f, float dissolveSoftness = 0.24f,
            float fadeInEnd = 0.15f, float edgeNoiseStrength = 0.38f, float edgeNoiseScale = 6f,
            float warpStrength = 0.14f, float warpNoiseScale = 3.5f,
            BlendState? blendState = null, SamplerState? samplerState = null, Texture2D? fogTexture = null)
        {
            if (Main.dedServ || RenderManager.IsUnloading)
                return MaterialHandle.Invalid;

            Texture2D? tex = fogTexture ?? LoadDefaultFogTexture();
            MaterialHandle handle = RenderManager.Materials.Create(Assets.Shaders.Particles.FogParticle,
                Particles_FogParticleShader.Technique_InstancedTech, Particles_FogParticleShader.Pass_InstancedTech_DefaultPass,
                blendState ?? BlendState.AlphaBlend, DepthStencilState.None, RasterizerState.CullNone, samplerState ?? SamplerState.LinearClamp, fallbackToMagicPixel: false);

            ApplyFogMaterialParams(handle, tex, worldPixelSize, posterizeSteps, alphaGain, radialFadeStart,
                velocityScale, velocityDissolveStrength, dissolveSoftness, fadeInEnd, edgeNoiseStrength, edgeNoiseScale, warpStrength, warpNoiseScale);
            return handle;
        }

        private static MaterialHandle CreateDefaultFogAlpha()
        {
            Texture2D? tex = LoadDefaultFogTexture();
            MaterialHandle handle = RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.FogParticle,
                Particles_FogParticleShader.Technique_InstancedTech, Particles_FogParticleShader.Pass_InstancedTech_DefaultPass,
                BlendState.AlphaBlend, DepthStencilState.None, RasterizerState.CullNone, SamplerState.LinearClamp, fallbackToMagicPixel: false);

            // 世界像素粒度 4px 放大像素块观感；LinearClamp 采样源贴图可在旋转时抑制像素闪烁且保持横平竖直硬边缘
            ApplyFogMaterialParams(handle, tex, worldPixelSize: 4f, posterizeSteps: 5f, alphaGain: 1.9f, radialFadeStart: 0.60f,
                velocityScale: 180f, velocityDissolveStrength: 0.7f, dissolveSoftness: 0.24f, fadeInEnd: 0.15f,
                edgeNoiseStrength: 0.38f, edgeNoiseScale: 6f, warpStrength: 0.14f, warpNoiseScale: 3.5f);
            return handle;
        }

        private static void ApplyFogMaterialParams(MaterialHandle handle, Texture2D? texture, float worldPixelSize, float posterizeSteps, float alphaGain,
            float radialFadeStart, float velocityScale, float velocityDissolveStrength, float dissolveSoftness, float fadeInEnd,
            float edgeNoiseStrength, float edgeNoiseScale, float warpStrength, float warpNoiseScale)
        {
            if (!RenderManager.Materials.TryGet(handle, out ManagedMaterial? mat))
                return;

            mat.PrimaryTextureSlot = Particles_FogParticleShader.Slot_uImage0;
            mat.SetTexture(Particles_FogParticleShader.Slot_uImage0, texture);
            mat.SetFloat(Particles_FogParticleShader.Slot_uWorldPixelSize, worldPixelSize);
            mat.SetFloat(Particles_FogParticleShader.Slot_uPosterizeSteps, posterizeSteps);
            mat.SetFloat(Particles_FogParticleShader.Slot_uAlphaGain, alphaGain);
            mat.SetFloat(Particles_FogParticleShader.Slot_uRadialFadeStart, radialFadeStart);
            mat.SetFloat(Particles_FogParticleShader.Slot_uVelocityScale, velocityScale);
            mat.SetFloat(Particles_FogParticleShader.Slot_uVelocityDissolveStrength, velocityDissolveStrength);
            mat.SetFloat(Particles_FogParticleShader.Slot_uDissolveSoftness, dissolveSoftness);
            mat.SetFloat(Particles_FogParticleShader.Slot_uFadeInEnd, fadeInEnd);
            mat.SetFloat(Particles_FogParticleShader.Slot_uEdgeNoiseStrength, edgeNoiseStrength);
            mat.SetFloat(Particles_FogParticleShader.Slot_uEdgeNoiseScale, edgeNoiseScale);
            mat.SetFloat(Particles_FogParticleShader.Slot_uWarpStrength, warpStrength);
            mat.SetFloat(Particles_FogParticleShader.Slot_uWarpNoiseScale, warpNoiseScale);
        }

        private static Texture2D? LoadDefaultFogTexture()
        {
            Asset<Texture2D> asset = Assets.Particles.Fog;
            asset.Wait();
            return asset.Value;
        }

        private static MaterialHandle CreateDefaultEndGlitch()
            => CreateEndGlitchMaterialPair(isProtected: true, gridSize: 28f, chromaticOffsetPx: 2f, chromaticYScale: 0.22f,
                chromaticAlpha: 0.30f, chromaticRowThreshold: 0.70f, pixelGrid: new Vector2(34f, 23f),
                shearStrength: 1.0f, overloadRatio: 0.35f, dissolveStart: 0.30f,
                voidColor: new Vector3(0.015f, 0.002f, 0.004f), darkMaroonColor: new Vector3(0.35f, 0.008f, 0.018f),
                crimsonColor: new Vector3(0.96f, 0.02f, 0.05f), overloadColor: new Vector3(1.0f, 0.09f, 0.06f),
                crimsonBloomColor: new Vector3(2.35f, 0.03f, 0.06f), overloadBloomColor: new Vector3(2.75f, 0.10f, 0.07f),
                posColor: new Vector3(0.04f, 0.42f, 0.95f), negColor: new Vector3(0f, 0.78f, 0.15f), blendState: null);

        private static MaterialHandle CreateEndGlitchMaterialPair(bool isProtected, float gridSize, float chromaticOffsetPx, float chromaticYScale,
            float chromaticAlpha, float chromaticRowThreshold, Vector2 pixelGrid, float shearStrength, float overloadRatio,
            float dissolveStart, Vector3 voidColor, Vector3 darkMaroonColor, Vector3 crimsonColor, Vector3 overloadColor,
            Vector3 crimsonBloomColor, Vector3 overloadBloomColor, Vector3 posColor, Vector3 negColor, BlendState? blendState)
        {
            // 成对创建 MainPass(AlphaBlend) 与 BloomPass(Additive)，由 EndGlitchRenderSystem 零拷贝同步提交至 PostProcess.BloomMask
            MaterialHandle mainHandle = isProtected
                ? RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.EndGlitchParticle,
                    Particles_EndGlitchParticleShader.Technique_InstancedTech, Particles_EndGlitchParticleShader.Pass_InstancedTech_MainPass,
                    blendState ?? BlendState.AlphaBlend, DepthStencilState.None, RasterizerState.CullNone, SamplerState.PointClamp, fallbackToMagicPixel: false)
                : RenderManager.Materials.Create(Assets.Shaders.Particles.EndGlitchParticle,
                    Particles_EndGlitchParticleShader.Technique_InstancedTech, Particles_EndGlitchParticleShader.Pass_InstancedTech_MainPass,
                    blendState ?? BlendState.AlphaBlend, DepthStencilState.None, RasterizerState.CullNone, SamplerState.PointClamp, fallbackToMagicPixel: false);

            MaterialHandle bloomHandle = isProtected
                ? RenderManager.Materials.CreateProtected(Assets.Shaders.Particles.EndGlitchParticle,
                    Particles_EndGlitchParticleShader.Technique_InstancedTech, Particles_EndGlitchParticleShader.Pass_InstancedTech_BloomPass,
                    BlendState.Additive, DepthStencilState.None, RasterizerState.CullNone, SamplerState.PointClamp, fallbackToMagicPixel: false)
                : RenderManager.Materials.Create(Assets.Shaders.Particles.EndGlitchParticle,
                    Particles_EndGlitchParticleShader.Technique_InstancedTech, Particles_EndGlitchParticleShader.Pass_InstancedTech_BloomPass,
                    BlendState.Additive, DepthStencilState.None, RasterizerState.CullNone, SamplerState.PointClamp, fallbackToMagicPixel: false);

            ApplyEndGlitchMaterialParams(mainHandle, gridSize, chromaticOffsetPx, chromaticYScale, chromaticAlpha, chromaticRowThreshold,
                pixelGrid, shearStrength, overloadRatio, dissolveStart, voidColor, darkMaroonColor, crimsonColor, overloadColor,
                crimsonBloomColor, overloadBloomColor, posColor, negColor);
            ApplyEndGlitchMaterialParams(bloomHandle, gridSize, chromaticOffsetPx, chromaticYScale, chromaticAlpha, chromaticRowThreshold,
                pixelGrid, shearStrength, overloadRatio, dissolveStart, voidColor, darkMaroonColor, crimsonColor, overloadColor,
                crimsonBloomColor, overloadBloomColor, posColor, negColor);

            EndGlitchRenderSystem.RegisterBloomMaterial(mainHandle, bloomHandle);
            return mainHandle;
        }

        private static void ApplyEndGlitchMaterialParams(MaterialHandle handle, float gridSize, float chromaticOffsetPx, float chromaticYScale,
            float chromaticAlpha, float chromaticRowThreshold, Vector2 pixelGrid, float shearStrength, float overloadRatio,
            float dissolveStart, Vector3 voidColor, Vector3 darkMaroonColor, Vector3 crimsonColor, Vector3 overloadColor,
            Vector3 crimsonBloomColor, Vector3 overloadBloomColor, Vector3 posColor, Vector3 negColor)
        {
            if (!RenderManager.Materials.TryGet(handle, out ManagedMaterial? mat))
                return;

            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uGridSize, gridSize);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uChromaticOffsetPx, chromaticOffsetPx);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uChromaticYScale, chromaticYScale);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uChromaticAlpha, chromaticAlpha);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uChromaticRowThreshold, chromaticRowThreshold);
            mat.SetVector2(Particles_EndGlitchParticleShader.Slot_uPixelGrid, pixelGrid);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uShearStrength, shearStrength);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uOverloadRatio, overloadRatio);
            mat.SetFloat(Particles_EndGlitchParticleShader.Slot_uDissolveStart, dissolveStart);
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uVoidColor, voidColor);
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uDarkMaroonColor, darkMaroonColor);
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uCrimsonColor, crimsonColor);
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uOverloadColor, overloadColor);
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uCrimsonBloomColor, crimsonBloomColor);
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uOverloadBloomColor, overloadBloomColor);
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uPosColor, posColor);
            mat.SetVector3(Particles_EndGlitchParticleShader.Slot_uNegColor, negColor);
        }
    }
}
