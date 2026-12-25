#nullable enable

using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Rendering.Targets;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Content.Particles
{
    /// <summary>终焉撕裂故障粒子调试发射器模板（可被 DebugTool 粒子面板扫描）。</summary>
    public static class EndGlitchEmitter
    {
        /// <summary>默认终焉撕裂故障调试预设（面板名：<c>EndGlitch_Default</c>）。</summary>
        public static readonly ParticleEmitter Default = Create(name: "EndGlitch_Default");

        /// <summary>按可调参数构建一个已烘焙的终焉撕裂故障粒子发射器蓝图。</summary>
        public static ParticleEmitter Create(string name = "EndGlitch_Default", float rateOverTime = 14f,
            float minLife = 0.36f, float maxLife = 0.78f, Vector2? baseSize = null, float startAlpha = 0.78f, float endAlpha = 0.25f,
            float emitRadius = 64f, float minSpeed = 62f, float maxSpeed = 165f, BuiltInRenderTarget target = BuiltInRenderTarget.AfterDust)
        {
            Vector2 size = baseSize ?? new Vector2(70f, 46f);

            return ParticleEmitter.Create(name)
                .WithDuration(1f, loop: true)
                .WithRate(rateOverTime)
                .AddModule(new InitLifeModule(minLife, maxLife))
                .AddModule(new SpawnShapeModule(EmitterShape.Circle(emitRadius), speed: new FloatRange(minSpeed, maxSpeed)))
                .AddModule(new InitPose2DModule(scale: new FloatRange(0.78f, 1.28f), randomRotation: false))
                .AddModule(new InitEndGlitchRenderModule(target, size, startColor: new Vector4(1f, 1f, 1f, startAlpha)))
                .AddModule(new InitColorOverLifeModule(endColor: new Vector4(1f, 1f, 1f, endAlpha), ease: EaseType.InCubic))
                .AddModule(new InitLightModule(color: new Vector3(0.96f, 0.06f, 0.10f), intensity: 0.65f, fadeOverLife: true, fadeEase: EaseType.InCubic))
                .Bake();
        }
    }
}
