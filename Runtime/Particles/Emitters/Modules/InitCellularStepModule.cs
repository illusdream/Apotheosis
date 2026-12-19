#nullable enable

using System;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Fragments;
using Friflo.Engine.ECS;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Particles.Emitters.Modules
{
    /// <summary>通用细胞步进运动初始化模块（提供并初始化 <see cref="ParticleCellularStep"/>，出生自动错峰相位避免全屏齐步走）。</summary>
    [ProvidesComponents(typeof(ParticleCellularStep))]
    public sealed class InitCellularStepModule : IParticleSpawnModule
    {
        private static readonly ComponentTypes Provided = ComponentTypes.Get<ParticleCellularStep>();

        /// <summary>细胞步进规则（8 向随机游走或 4 向正交 90° 折线）。</summary>
        public CellularStepRule Rule { get; }

        /// <summary>单步晶格边长（像素，默认 <c>2.0</c>）。</summary>
        [DebugMin(0.5f)]
        public float CellSize { get; }

        /// <summary>步进帧间隔（以 60Hz 计，默认 <c>2</c> 帧）。</summary>
        [DebugMin(1)]
        public byte StepInterval { get; }

        /// <summary>每次步进保持原地不动的概率（<c>0..1</c>，默认 <c>0.20</c>）。</summary>
        [DebugRange(0f, 1f)]
        public float StayChance { get; }

        /// <summary>是否启用离散 3 档缩阶与轻度细胞闪烁。</summary>
        public bool EnableDiscreteStepFade { get; }

        public ParticleSpawnPhase Phase => ParticleSpawnPhase.Behavior;
        public ComponentTypes ProvidedComponents => Provided;

        public InitCellularStepModule(CellularStepRule rule = CellularStepRule.RandomWalk8, float cellSize = 2f, byte stepInterval = 2,
            float stayChance = 0.20f, bool enableDiscreteStepFade = true)
        {
            Rule = rule;
            CellSize = cellSize > 0.25f ? cellSize : 2f;
            StepInterval = stepInterval > 0 ? stepInterval : (byte)1;
            StayChance = Math.Clamp(stayChance, 0f, 1f);
            EnableDiscreteStepFade = enableDiscreteStepFade;
        }

        public void Initialize(in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng)
        {
            Span<ParticleCellularStep> steps = batch.GetSpan<ParticleCellularStep>();
            bool hasSpatial = batch.Has<ParticleSpatial>();
            Span<ParticleSpatial> spatials = hasSpatial ? batch.GetSpan<ParticleSpatial>() : Span<ParticleSpatial>.Empty;
            float period = StepInterval * (1f / 60f);

            for (int i = 0; i < steps.Length; i++)
            {
                uint seed = rng.NextUInt32();
                if (seed == 0u)
                    seed = unchecked((uint)(i + 1) * 0x9E3779B9u);

                // 若粒子具备初速度则沿主轴初始化 4 向正交方向，否则按确定性随机位选方向
                byte initDir = (byte)(seed & 3u);
                if (hasSpatial)
                {
                    Vector3 vel = spatials[i].Velocity;
                    if (vel.X * vel.X + vel.Y * vel.Y > 1e-4f)
                    {
                        if (MathF.Abs(vel.X) >= MathF.Abs(vel.Y))
                            initDir = vel.X >= 0f ? (byte)0 : (byte)2;
                        else
                            initDir = vel.Y >= 0f ? (byte)1 : (byte)3;
                    }
                }

                // 出生错峰相位（[0, period)），杜绝大批量细胞粒子同帧齐步走
                float phaseOffset = rng.NextFloat() * period;
                steps[i] = new ParticleCellularStep(Rule, CellSize, StepInterval, StayChance, EnableDiscreteStepFade, initDir, seed, phaseOffset);
            }
        }
    }
}
