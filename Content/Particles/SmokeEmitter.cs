#nullable enable

using System;
using Apotheosis.Materials;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Core;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Particles.Fields;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;
using Terraria;

namespace Apotheosis.Content.Particles
{
    /// <summary>受风向消融与像素化色阶量化驱动的烟雾粒子发射器调试模板。</summary>
    public static class SmokeEmitter
    {
        private static readonly object _lock = new();
        private static ParticleEmitter? _defaultEmitter;
        private static int _cachedEpoch = -1;

        /// <summary>默认烟雾调试发射器模板（自动随材质代际重建，可被 DebugTool 粒子面板扫描调用）。</summary>
        public static ParticleEmitter Default
        {
            get
            {
                if (Main.dedServ || RenderManager.IsUnloading)
                    throw new InvalidOperationException("当前环境不可用，无法获取 SmokeEmitter 模板。");

                int epoch = RenderManager.Materials.Epoch;
                lock (_lock)
                {
                    if (_defaultEmitter is not null && _cachedEpoch == epoch)
                        return _defaultEmitter;

                    _defaultEmitter = Create(name: "SmokeFog_Default");
                    _cachedEpoch = epoch;
                    return _defaultEmitter;
                }
            }
        }

        /// <summary>配套调试用定向风场预设（可在 DebugTool 粒子面板直接添加以测试迎风消融效果）。</summary>
        public static readonly ForceFieldData DebugWindField = ForceFieldData.Directional2D(
            direction: Vector2.UnitX,
            strength: 180f,
            mask: ParticleFieldMask.Wind,
            radius: 320f,
            falloff: ForceFieldFalloff.Linear);

        /// <summary>按可调参数构建一个已烘焙的烟雾粒子发射器蓝图。</summary>
        public static ParticleEmitter Create(string name = "SmokeFog", MaterialHandle? materialOverride = null, float rateOverTime = 60f,
            float minLife = 1.8f, float maxLife = 3.2f, Vector2? baseSize = null, Vector4? startColor = null, Vector4? startColorMax = null,
            float windForceScale = 1.06f, float linearDrag = 2.2f, float gravityY = -95f, int variantIndex = -1,
            BuiltInRenderTarget target = BuiltInRenderTarget.AfterDust)
        {
            MaterialHandle material = materialOverride ?? ParticleMaterials.FogAlpha;
            Vector2 size = baseSize ?? new Vector2(96f, 96f);
            // 预乘 Alpha 柔和灰雾色区间
            Vector4 colorMin = startColor ?? new Vector4(0.62f, 0.66f, 0.72f, 0.85f);
            Vector4 colorMax = startColorMax ?? new Vector4(0.82f, 0.86f, 0.90f, 0.95f);
            
            return ParticleEmitter.Create(name)
                .WithDuration(1f, loop: true)
                .WithRate(rateOverTime)
                .AddModule(new InitLifeModule(minLife, maxLife))
                .AddModule(new SpawnShapeModule(EmitterShape.Circle(36f), speed: new FloatRange(32f, 140f), constantVelocityOffset: new Vector3(0f, -18f, 0f)))
                .AddModule(new InitPose2DModule(scale: new FloatRange(0.05f, 0.11f), randomRotation: true, angularVelocity: new FloatRange(-0.8f, 0.8f)))
                .AddModule(new InitFogRenderModule(target, material, size, startColor: colorMin, startColorMax: colorMax, variantIndex: variantIndex))
                .AddModule(new InitGravityModule(new Vector2(0f, gravityY)))
                .AddModule(new InitDragModule(linearDrag, angularDrag: 0.25f))
                .AddModule(new InitScaleOverLifeModule(endUniform: 1.21f, ease: EaseType.Bell))
                .AddModule(new InitFieldReceiverModule(ParticleFieldMask.Wind | ParticleFieldMask.Turbulence | ParticleFieldMask.Vortex | ParticleFieldMask.Shockwave, windForceScale))
                .AddModule(new InitTileCollisionModule(ParticleTileCollisionMode.Bounce, restitution: 0f, friction: 0.18f, radius: 8.8f, maxBounces: 0))
                .Bake();
        }
    }
}
