#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Utils;
using Friflo.Engine.ECS;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Particles.Components
{
    /// <summary>粒子打光颜色与 <see cref="ParticleRenderBase.Color"/> 的联动模式。</summary>
    public enum ParticleLightColorMode : byte
    {
        /// <summary>仅使用独立光源颜色乘以强度倍率。</summary>
        Fixed = 0,

        /// <summary>在独立光源色基础上额外乘以粒子渲染色的 RGB 通道（适配预乘彩色粒子）。</summary>
        MultiplyRgb = 1,

        /// <summary>在独立光源色基础上额外乘以粒子渲染色的 Alpha 通道（适配独立光源色但仅靠 Alpha 淡出的粒子）。</summary>
        MultiplyAlpha = 2,

        /// <summary>在独立光源色基础上额外乘以粒子渲染色的 RGB 与 Alpha 通道（适配非预乘彩色淡出粒子）。</summary>
        MultiplyRgba = 3,
    }

    /// <summary>粒子向原版世界光照引擎注入点光的 ECS 组件。</summary>
    public struct ParticleLight : IComponent
    {
        /// <summary>允许的最大寿命衰减起点进度，避免分母退化为零。</summary>
        public const float MaxFadeStartProgress = 0.9999f;

        /// <summary>独立光源线性 RGB 颜色（允许分量大于 <c>1.0</c> 以扩大原版光照传播半径）。</summary>
        [DebugField(IsHdrColor = true), DebugMin(0f)]
        public Vector3 Color;

        /// <summary>整体光照强度倍率（默认 <c>1.0</c>）。</summary>
        [DebugMin(0f)]
        public float Intensity;

        /// <summary>开始随寿命调制亮度的归一化年龄进度（<c>0..0.9999</c>）。</summary>
        [DebugRange(0f, MaxFadeStartProgress)]
        public float FadeStartProgress;

        /// <summary>
        /// 寿命亮度曲线（仅 <see cref="FadeOverLife"/> 为真时生效：<see cref="EaseType.Bell"/> 在 <c>[FadeStartProgress..1]</c> 区间按 <c>0→1→0</c> 脉冲；
        /// 其余单调缓动在 <c>NormalizedAge &lt;= FadeStartProgress</c> 时恒 <c>1</c>，之后按 <c>1 - EvaluateEase(FadeEase, t)</c> 从 <c>1→0</c> 淡出）。
        /// </summary>
        public EaseType FadeEase;

        /// <summary>与粒子渲染基础颜色的乘法联动模式。</summary>
        public ParticleLightColorMode ColorMode;

        /// <summary>是否启用按 <see cref="ParticleLife.NormalizedAge"/> 调制光照强度（<c>false</c> 时寿命系数恒为 <c>1.0</c>）。</summary>
        public bool FadeOverLife;

        public ParticleLight()
        {
            Color = Vector3.One;
            Intensity = 1f;
            FadeStartProgress = 0f;
            FadeEase = EaseType.Linear;
            ColorMode = ParticleLightColorMode.Fixed;
            FadeOverLife = false;
        }

        public ParticleLight(Vector3 color, float intensity = 1f, ParticleLightColorMode colorMode = ParticleLightColorMode.Fixed,
            bool fadeOverLife = false, EaseType fadeEase = EaseType.Linear, float fadeStartProgress = 0f)
        {
            Color = new Vector3(SanitizeNonNegative(color.X), SanitizeNonNegative(color.Y), SanitizeNonNegative(color.Z));
            Intensity = SanitizeNonNegative(intensity);
            FadeStartProgress = float.IsFinite(fadeStartProgress) ? Math.Clamp(fadeStartProgress, 0f, MaxFadeStartProgress) : 0f;
            FadeEase = fadeEase;
            ColorMode = colorMode;
            FadeOverLife = fadeOverLife;
        }

        public ParticleLight(Color color, float intensity = 1f, ParticleLightColorMode colorMode = ParticleLightColorMode.Fixed,
            bool fadeOverLife = false, EaseType fadeEase = EaseType.Linear, float fadeStartProgress = 0f)
            : this(color.ToVector3(), intensity, colorMode, fadeOverLife, fadeEase, fadeStartProgress)
        {
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SanitizeNonNegative(float value) => float.IsFinite(value) && value > 0f ? value : 0f;
    }
}
