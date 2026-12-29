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
        public static readonly ParticleEmitter Default = ParticleEmitter.Create("EndGlitch_Default")
            .WithDuration(1f, loop: true)
            .WithRate(14f)
            .AddModule(new InitLifeModule(0.36f, 0.78f))
            .AddModule(new SpawnShapeModule(EmitterShape.Circle(64f), speed: new FloatRange(62f, 165f)))
            .AddModule(new InitPose2DModule(scale: new FloatRange(0.78f, 1.28f), randomRotation: false))
            .AddModule(new InitEndGlitchRenderModule(BuiltInRenderTarget.AfterDust, new Vector2(70f, 46f), startColor: new Vector4(1f, 1f, 1f, 0.78f)))
            .AddModule(new InitColorOverLifeModule(endColor: new Vector4(1f, 1f, 1f, 0.25f), ease: EaseType.InCubic))
            .AddModule(new InitLightModule(color: new Vector3(0.96f, 0.06f, 0.10f), intensity: 0.65f, fadeOverLife: true, fadeEase: EaseType.InCubic))
            .Bake();
    }
}
