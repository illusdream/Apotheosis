#nullable enable

using System;
using Apotheosis.Materials;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;
using Terraria;

namespace Apotheosis.Content.Particles
{
    /// <summary>终焉撕裂故障粒子调试发射器模板（自动随材质代际重建并被 DebugTool 粒子面板扫描）。</summary>
    public static class EndGlitchEmitter
    {
        private static readonly object _lock = new();
        private static ParticleEmitter? _defaultEmitter;
        private static int _cachedEpoch = -1;

        /// <summary>默认终焉撕裂故障调试预设（面板名：<c>EndGlitch_Default</c>）。</summary>
        public static ParticleEmitter Default
        {
            get
            {
                if (Main.dedServ || RenderManager.IsUnloading)
                    throw new InvalidOperationException("当前环境不可用，无法获取 EndGlitchEmitter 模板。");

                int epoch = RenderManager.Materials.Epoch;
                lock (_lock)
                {
                    if (_defaultEmitter is not null && _cachedEpoch == epoch)
                        return _defaultEmitter;

                    _defaultEmitter = Create(name: "EndGlitch_Default");
                    _cachedEpoch = epoch;
                    return _defaultEmitter;
                }
            }
        }

        /// <summary>按可调参数构建一个已烘焙的终焉撕裂故障粒子发射器蓝图。</summary>
        public static ParticleEmitter Create(string name = "EndGlitch_Default", MaterialHandle? materialOverride = null, float rateOverTime = 14f,
            float minLife = 0.36f, float maxLife = 0.78f, Vector2? baseSize = null, float startAlpha = 0.78f, float endAlpha = 0.25f,
            float emitRadius = 64f, float minSpeed = 62f, float maxSpeed = 165f, BuiltInRenderTarget target = BuiltInRenderTarget.AfterDust)
        {
            MaterialHandle material = materialOverride ?? ParticleMaterials.EndGlitch;
            Vector2 size = baseSize ?? new Vector2(70f, 46f);

            return ParticleEmitter.Create(name)
                .WithDuration(1f, loop: true)
                .WithRate(rateOverTime)
                .AddModule(new InitLifeModule(minLife, maxLife))
                .AddModule(new SpawnShapeModule(EmitterShape.Circle(emitRadius), speed: new FloatRange(minSpeed, maxSpeed)))
                .AddModule(new InitPose2DModule(scale: new FloatRange(0.78f, 1.28f), randomRotation: false))
                .AddModule(new InitEndGlitchRenderModule(target, material, size, startColor: new Vector4(1f, 1f, 1f, startAlpha)))
                .AddModule(new InitColorOverLifeModule(endColor: new Vector4(1f, 1f, 1f, endAlpha), ease: EaseType.InCubic))
                .Bake();
        }
    }
}
