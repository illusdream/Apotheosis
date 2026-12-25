#nullable enable

using System;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Fragments;
using Apotheosis.Runtime.Particles.Params;
using Apotheosis.Runtime.Utils;
using Friflo.Engine.ECS;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Particles.Emitters.Modules
{
    /// <summary>粒子原版世界打光初始化模块（提供并初始化 <see cref="ParticleLight"/>，不强依赖渲染组件以支持纯光源粒子）。</summary>
    [ProvidesComponents(typeof(ParticleLight))]
    public sealed class InitLightModule : IParticleSpawnModule
    {
        private static readonly ComponentTypes Provided = ComponentTypes.Get<ParticleLight>();

        /// <summary>独立光源 RGB 颜色（允许分量大于 <c>1.0</c> 扩大传播半径）。</summary>
        [DebugField(IsHdrColor = true), DebugMin(0f)]
        public ParamValue<Vector3> Color { get; }

        /// <summary>整体光照强度倍率。</summary>
        [DebugMin(0f)]
        public ParamValue<float> Intensity { get; }

        /// <summary>与粒子渲染基础颜色的联动模式。</summary>
        public ParticleLightColorMode ColorMode { get; }

        /// <summary>是否启用随生命周期调制光照强度。</summary>
        public bool FadeOverLife { get; }

        /// <summary>寿命亮度曲线（仅 <see cref="FadeOverLife"/> 为真时生效）。</summary>
        public EaseType FadeEase { get; }

        /// <summary>开始随寿命调制亮度的归一化年龄进度（<c>0..0.9999</c>）。</summary>
        [DebugRange(0f, ParticleLight.MaxFadeStartProgress)]
        public float FadeStartProgress { get; }

        public ParticleSpawnPhase Phase => ParticleSpawnPhase.Behavior;
        public ComponentTypes ProvidedComponents => Provided;
        public ComponentTypes RequiredComponents => default;

        public InitLightModule(ParamValue<Vector3> color, ParamValue<float>? intensity = null, ParticleLightColorMode colorMode = ParticleLightColorMode.Fixed,
            bool fadeOverLife = false, EaseType fadeEase = EaseType.Linear, float fadeStartProgress = 0f)
        {
            Color = color;
            Intensity = intensity ?? 1f;
            ColorMode = colorMode;
            FadeOverLife = fadeOverLife;
            FadeEase = fadeEase;
            FadeStartProgress = float.IsFinite(fadeStartProgress) ? Math.Clamp(fadeStartProgress, 0f, ParticleLight.MaxFadeStartProgress) : 0f;
        }

        public InitLightModule(Color color, ParamValue<float>? intensity = null, ParticleLightColorMode colorMode = ParticleLightColorMode.Fixed,
            bool fadeOverLife = false, EaseType fadeEase = EaseType.Linear, float fadeStartProgress = 0f)
            : this(color.ToVector3(), intensity, colorMode, fadeOverLife, fadeEase, fadeStartProgress)
        {
        }

        public void Initialize(in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng)
        {
            Vector3 color = Color.Resolve(in ctx.Params);
            float intensity = Intensity.Resolve(in ctx.Params);
            batch.Fill(new ParticleLight(color, intensity, ColorMode, FadeOverLife, FadeEase, FadeStartProgress));
        }
    }
}
