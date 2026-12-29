#nullable enable

using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Core;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Rendering.Targets;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Content.Particles
{
    /// <summary>受风向消融与像素化色阶量化驱动的烟雾粒子发射器调试模板。</summary>
    public static class SmokeEmitter
    {
        /// <summary>默认烟雾调试发射器模板（可被 DebugTool 粒子面板扫描调用）。</summary>
        public static readonly ParticleEmitter Default = ParticleEmitter.Create("SmokeFog_Default")
            .WithDuration(1f, loop: true)
            .WithRate(60f)
            .AddModule(new InitLifeModule(1.8f, 3.2f))
            .AddModule(new SpawnShapeModule(EmitterShape.Circle(36f), speed: new FloatRange(32f, 140f), constantVelocityOffset: new Vector3(0f, -18f, 0f)))
            .AddModule(new InitPose2DModule(scale: new FloatRange(0.05f, 0.11f), randomRotation: true, angularVelocity: new FloatRange(-0.8f, 0.8f)))
            .AddModule(new InitFogRenderModule(BuiltInRenderTarget.AfterDust, new Vector2(96f, 96f),
                startColor: new Vector4(0.62f, 0.66f, 0.72f, 0.85f), startColorMax: new Vector4(0.82f, 0.86f, 0.90f, 0.95f), variantIndex: -1))
            .AddModule(new InitGravityModule(new Vector2(0f, -95f)))
            .AddModule(new InitDragModule(2.2f, angularDrag: 0.25f))
            .AddModule(new InitScaleOverLifeModule(endUniform: 1.21f, ease: EaseType.Bell))
            .AddModule(new InitFieldReceiverModule(ParticleFieldMask.Wind | ParticleFieldMask.Turbulence | ParticleFieldMask.Vortex | ParticleFieldMask.Shockwave, 1.06f))
            .AddModule(new InitTileCollisionModule(ParticleTileCollisionMode.Bounce, restitution: 0f, friction: 0.18f, radius: 8.8f, maxBounces: 0))
            .Bake();
    }
}
