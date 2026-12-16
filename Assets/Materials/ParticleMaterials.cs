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
        private static EpochCachedHandle<MaterialHandle> _phaseWarp;
        private static EpochCachedHandle<MaterialHandle> _aRealmPearl;

        /// <summary>默认世界像素对齐色阶雾粒子受保护单例材质（绑定 <c>Assets.Particles.Fog</c> 与 <c>FogParticle.fx / InstancedTech</c>）。</summary>
        public static MaterialHandle FogAlpha => _fogAlpha.GetOrCreate(_lock, static () => Main.dedServ || RenderManager.IsUnloading, static () => RenderManager.Materials.Epoch, CreateDefaultFogAlpha);

        /// <summary>默认终焉撕裂故障粒子受保护单例材质（绑定 <c>EndGlitchParticle.fx / InstancedTech</c> 并自动挂载 <c>BloomPass</c>）。</summary>
        public static MaterialHandle EndGlitch => _endGlitch.GetOrCreate(_lock, static () => Main.dedServ || RenderManager.IsUnloading, static () => RenderManager.Materials.Epoch, CreateDefaultEndGlitch);

        /// <summary>默认 A 界相位折跃空间切口粒子受保护单例材质（绑定 <c>PhaseWarpParticle.fx</c> 与 <c>Projectile_974</c>，自动挂载双 Pass 零拷贝链路）。</summary>
        public static MaterialHandle PhaseWarp => _phaseWarp.GetOrCreate(_lock, static () => Main.dedServ || RenderManager.IsUnloading, static () => RenderManager.Materials.Epoch, CreateDefaultPhaseWarp);

        /// <summary>默认 A 界通用几何珠光微粒受保护单例材质（绑定 <c>ARealmPearlParticle.fx</c>、<c>ARealmGeomAtlas</c> 与共享珠光 LUT，自动挂载双 Pass）。</summary>
        public static MaterialHandle ARealmPearl => _aRealmPearl.GetOrCreate(_lock, static () => Main.dedServ || RenderManager.IsUnloading, static () => RenderManager.Materials.Epoch, CreateDefaultARealmPearl);

        /// <summary>创建可自定义空间切口缩放、半透明度、中心静止圆、外侧放射 FBM 流动、两侧消融与珠光虹彩参数的相位折跃粒子材质（同步注册双 Pass）。</summary>
        public static MaterialHandle CreatePhaseWarpMaterial(float worldPixelSize = 2f, float whiteCore = 0.28f, float iridWeight = 1.60f,
            float bloomIntensity = 1.35f, float opacity = 1.0f, float shortAxisShrinkPow = 1.35f, float staticRadius = 0.26f, float flowTransition = 0.14f,
            float radialWarpStrength = 0.18f, float flowSpeed = 1.80f, float noiseScale = 1.45f, float dissolveStart = 0.32f,
            float dissolveNoiseWeight = 0.68f, float totalAtlasFrames = 13f, float animFrameCount = 6f,
            Texture2D? slashTexture = null, Texture2D? noiseTexture = null, Texture2D? lutTexture = null, BlendState? mainBlendState = null)
        {
            if (Main.dedServ || RenderManager.IsUnloading)
                return MaterialHandle.Invalid;

            return CreatePhaseWarpMaterialPair(isProtected: false, worldPixelSize, whiteCore, iridWeight, bloomIntensity, opacity,
                shortAxisShrinkPow, staticRadius, flowTransition, radialWarpStrength, flowSpeed, noiseScale, dissolveStart,
                dissolveNoiseWeight, totalAtlasFrames, animFrameCount, slashTexture, noiseTexture, lutTexture, mainBlendState);
        }

        /// <summary>创建可自定义像素对齐、世界网格 3主1副 四角双色珠光与低白核 Bloom 参数的 A 界通用几何珠光微粒材质（同步注册双 Pass）。</summary>
        public static MaterialHandle CreateARealmPearlMaterial(float worldPixelSize = 2f, float colorGridSize = 48f, float tintRatio = 0.72f,
            float whiteCore = 0.68f, float bloomIntensity = 0.95f, Texture2D? geomAtlasTexture = null, Texture2D? lutTexture = null,
            BlendState? mainBlendState = null)
        {
            if (Main.dedServ || RenderManager.IsUnloading)
                return MaterialHandle.Invalid;

            return CreateARealmPearlMaterialPair(isProtected: false, worldPixelSize, colorGridSize, tintRatio, whiteCore, bloomIntensity,
                geomAtlasTexture, lutTexture, mainBlendState);
        }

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

        private static MaterialHandle CreateDefaultPhaseWarp()
            => CreatePhaseWarpMaterialPair(isProtected: true, worldPixelSize: 2f, whiteCore: 0.28f, iridWeight: 1.60f,
                bloomIntensity: 1.35f, opacity: 1.0f, shortAxisShrinkPow: 1.35f, staticRadius: 0.26f, flowTransition: 0.14f,
                radialWarpStrength: 0.18f, flowSpeed: 1.80f, noiseScale: 1.45f, dissolveStart: 0.32f,
                dissolveNoiseWeight: 0.68f, totalAtlasFrames: 13f, animFrameCount: 6f,
                slashTexture: null, noiseTexture: null, lutTexture: null, mainBlendState: null);

        private static MaterialHandle CreatePhaseWarpMaterialPair(bool isProtected, float worldPixelSize, float whiteCore, float iridWeight,
            float bloomIntensity, float opacity, float shortAxisShrinkPow, float staticRadius, float flowTransition, float radialWarpStrength,
            float flowSpeed, float noiseScale, float dissolveStart, float dissolveNoiseWeight, float totalAtlasFrames, float animFrameCount,
            Texture2D? slashTexture, Texture2D? noiseTexture, Texture2D? lutTexture, BlendState? mainBlendState)
        {
            // 同步加载原版光之驱逐弹幕序列帧（Projectile_974）、四方连续无缝 FBM 噪声图与 A 界共享珠光 LUT
            Texture2D? slashTex = slashTexture ?? LoadTextureSync(VanillaAssets.Vfx.LightsBaneSlash);
            Texture2D? noiseTex = noiseTexture ?? LoadTextureSync(Assets.Texture.Noise.SeamlessFbmNoise);
            Texture2D? lutTex = lutTexture ?? LoadTextureSync(Assets.Texture.Lut.ARealmPearlescentLut);

            // 成对创建 MainPass(Additive) 与 BloomPass(Additive)，由 PhaseWarpRenderSystem 零拷贝同步提交
            MaterialHandle mainHandle = CreateShaderMaterial(isProtected, Assets.Shaders.Particles.PhaseWarpParticle,
                Particles_PhaseWarpParticleShader.Technique_InstancedTech, Particles_PhaseWarpParticleShader.Pass_InstancedTech_MainPass,
                mainBlendState ?? BlendState.Additive);

            MaterialHandle bloomHandle = CreateShaderMaterial(isProtected, Assets.Shaders.Particles.PhaseWarpParticle,
                Particles_PhaseWarpParticleShader.Technique_InstancedTech, Particles_PhaseWarpParticleShader.Pass_InstancedTech_BloomPass,
                BlendState.Additive);

            ApplyPhaseWarpMaterialParams(mainHandle, slashTex, noiseTex, lutTex, worldPixelSize, whiteCore, iridWeight, bloomIntensity, opacity,
                shortAxisShrinkPow, staticRadius, flowTransition, radialWarpStrength, flowSpeed, noiseScale, dissolveStart,
                dissolveNoiseWeight, totalAtlasFrames, animFrameCount);
            ApplyPhaseWarpMaterialParams(bloomHandle, slashTex, noiseTex, lutTex, worldPixelSize, whiteCore, iridWeight, bloomIntensity, opacity,
                shortAxisShrinkPow, staticRadius, flowTransition, radialWarpStrength, flowSpeed, noiseScale, dissolveStart,
                dissolveNoiseWeight, totalAtlasFrames, animFrameCount);

            PhaseWarpRenderSystem.RegisterBloomMaterial(mainHandle, bloomHandle);
            return mainHandle;
        }

        private static MaterialHandle CreateDefaultARealmPearl()
            => CreateARealmPearlMaterialPair(isProtected: true, worldPixelSize: 2f, colorGridSize: 48f, tintRatio: 0.72f,
                whiteCore: 0.68f, bloomIntensity: 0.95f, geomAtlasTexture: null, lutTexture: null, mainBlendState: null);

        private static MaterialHandle CreateARealmPearlMaterialPair(bool isProtected, float worldPixelSize, float colorGridSize, float tintRatio,
            float whiteCore, float bloomIntensity, Texture2D? geomAtlasTexture, Texture2D? lutTexture, BlendState? mainBlendState)
        {
            Texture2D? atlasTex = geomAtlasTexture ?? LoadTextureSync(Assets.Texture.Particles.ARealmGeomAtlas);
            Texture2D? lutTex = lutTexture ?? LoadTextureSync(Assets.Texture.Lut.ARealmPearlescentLut);

            // 成对创建 MainPass(Additive) 与 BloomPass(Additive)，由 ARealmPearlRenderSystem 零拷贝同步提交
            MaterialHandle mainHandle = CreateShaderMaterial(isProtected, Assets.Shaders.Particles.ARealmPearlParticle,
                Particles_ARealmPearlParticleShader.Technique_InstancedTech, Particles_ARealmPearlParticleShader.Pass_InstancedTech_MainPass,
                mainBlendState ?? BlendState.Additive);

            MaterialHandle bloomHandle = CreateShaderMaterial(isProtected, Assets.Shaders.Particles.ARealmPearlParticle,
                Particles_ARealmPearlParticleShader.Technique_InstancedTech, Particles_ARealmPearlParticleShader.Pass_InstancedTech_BloomPass,
                BlendState.Additive);

            ApplyARealmPearlMaterialParams(mainHandle, atlasTex, lutTex, worldPixelSize, colorGridSize, tintRatio, whiteCore, bloomIntensity);
            ApplyARealmPearlMaterialParams(bloomHandle, atlasTex, lutTex, worldPixelSize, colorGridSize, tintRatio, whiteCore, bloomIntensity);

            ARealmPearlRenderSystem.RegisterBloomMaterial(mainHandle, bloomHandle);
            return mainHandle;
        }

        private static MaterialHandle CreateShaderMaterial(bool isProtected, Runtime.Rendering.Shaders.ShaderHandle shader, int techniqueIndex, int passIndex, BlendState blendState)
            => isProtected
                ? RenderManager.Materials.CreateProtected(shader, techniqueIndex, passIndex, blendState, DepthStencilState.None, RasterizerState.CullNone, SamplerState.LinearClamp, fallbackToMagicPixel: false)
                : RenderManager.Materials.Create(shader, techniqueIndex, passIndex, blendState, DepthStencilState.None, RasterizerState.CullNone, SamplerState.LinearClamp, fallbackToMagicPixel: false);

        private static void ApplyPhaseWarpMaterialParams(MaterialHandle handle, Texture2D? slashTex, Texture2D? noiseTex, Texture2D? lutTex,
            float worldPixelSize, float whiteCore, float iridWeight, float bloomIntensity, float opacity, float shortAxisShrinkPow, float staticRadius,
            float flowTransition, float radialWarpStrength, float flowSpeed, float noiseScale, float dissolveStart, float dissolveNoiseWeight,
            float totalAtlasFrames, float animFrameCount)
        {
            if (!RenderManager.Materials.TryGet(handle, out ManagedMaterial? mat))
                return;

            // 两 Pass 严格连续绑定 s0=Projectile_974 (LinearClamp), s1=SeamlessFbmNoise (LinearWrap), s2=ARealmPearlescentLut (LinearWrap)
            mat.PrimaryTextureSlot = Particles_PhaseWarpParticleShader.Slot_uImage0;
            mat.Sampler0 = SamplerState.LinearClamp;
            mat.Sampler1 = SamplerState.LinearWrap;
            mat.Sampler2 = SamplerState.LinearWrap;
            mat.SetTexture(Particles_PhaseWarpParticleShader.Slot_uImage0, slashTex);
            mat.SetTexture(Particles_PhaseWarpParticleShader.Slot_uImage1, noiseTex);
            mat.SetTexture(Particles_PhaseWarpParticleShader.Slot_uImage2, lutTex);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uWorldPixelSize, worldPixelSize);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uWhiteCore, whiteCore);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uIridWeight, iridWeight);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uBloomIntensity, bloomIntensity);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uOpacity, opacity);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uShortAxisShrinkPow, shortAxisShrinkPow);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uStaticRadius, staticRadius);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uFlowTransition, flowTransition);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uRadialWarpStrength, radialWarpStrength);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uFlowSpeed, flowSpeed);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uNoiseScale, noiseScale);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uDissolveStart, dissolveStart);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uDissolveNoiseWeight, dissolveNoiseWeight);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uTotalAtlasFrames, totalAtlasFrames);
            mat.SetFloat(Particles_PhaseWarpParticleShader.Slot_uAnimFrameCount, animFrameCount);
        }

        private static void ApplyARealmPearlMaterialParams(MaterialHandle handle, Texture2D? atlasTex, Texture2D? lutTex,
            float worldPixelSize, float colorGridSize, float tintRatio, float whiteCore, float bloomIntensity)
        {
            if (!RenderManager.Materials.TryGet(handle, out ManagedMaterial? mat))
                return;

            // 两 Pass 严格连续绑定 s0=ARealmGeomAtlas (LinearClamp), s1=ARealmPearlescentLut (LinearWrap)
            mat.PrimaryTextureSlot = Particles_ARealmPearlParticleShader.Slot_uImage0;
            mat.Sampler0 = SamplerState.LinearClamp;
            mat.Sampler1 = SamplerState.LinearWrap;
            mat.SetTexture(Particles_ARealmPearlParticleShader.Slot_uImage0, atlasTex);
            mat.SetTexture(Particles_ARealmPearlParticleShader.Slot_uImage1, lutTex);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uWorldPixelSize, worldPixelSize);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uColorGridSize, colorGridSize);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uTintRatio, tintRatio);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uWhiteCore, whiteCore);
            mat.SetFloat(Particles_ARealmPearlParticleShader.Slot_uBloomIntensity, bloomIntensity);
        }

        private static Texture2D? LoadTextureSync(Asset<Texture2D> asset)
        {
            asset.Wait();
            return asset.Value;
        }
    }
}
