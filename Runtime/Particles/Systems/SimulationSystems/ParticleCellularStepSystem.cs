#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Core;
using Friflo.Engine.ECS;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Particles.Systems
{
    /// <summary>通用 ECS 细胞步进运动模拟系统（挂在标准运动积分之后，无锁确定性位哈希驱动 8 向游走与 90° 折线跳步）。</summary>
    public sealed class ParticleCellularStepSystem : IParticleSimSystem
    {
        private const float FrameSeconds = 1f / 60f;
        private const int MaxStepsPerTick = 2;

        // 康威八邻域单位偏移表
        private static readonly sbyte[] Walk8Dx = { -1, 0, 1, -1, 1, -1, 0, 1 };
        private static readonly sbyte[] Walk8Dy = { -1, -1, -1, 0, 0, 1, 1, 1 };

        // 4 向正交单位偏移表（0=+X, 1=+Y, 2=-X, 3=-Y，顺时针序）
        private static readonly sbyte[] Ortho4Dx = { 1, 0, -1, 0 };
        private static readonly sbyte[] Ortho4Dy = { 0, 1, 0, -1 };

        private static readonly ParticleQuerySlot StepSlot = ParticleQuerySlot.Allocate();
        private static readonly ParticleQuerySlot DiscreteScaleSlot = ParticleQuerySlot.Allocate();
        private static readonly ParticleQuerySlot PearlFlickerSlot = ParticleQuerySlot.Allocate();

        public void Execute(ParticleStoreSlot slot, in ParticleSimContext ctx)
        {
            float dt = ctx.DeltaTime;
            if (!(dt > 0f) || slot.EntityCount == 0)
                return;

            // 1. 细胞离散跳步与晶格对齐
            var stepQuery = slot.GetOrCreateQuery(StepSlot, static s => s.Query<ParticleSpatial, ParticleCellularStep>());
            foreach (var (spatialChunk, stepChunk, _) in stepQuery.Chunks)
            {
                Span<ParticleSpatial> spatials = spatialChunk.Span;
                Span<ParticleCellularStep> steps = stepChunk.Span;

                for (int i = 0; i < steps.Length; i++)
                {
                    ref ParticleCellularStep st = ref steps[i];
                    float period = Math.Max((int)st.StepInterval, 1) * FrameSeconds;
                    st.StepAccumulator += dt;
                    if (st.StepAccumulator < period)
                        continue;

                    ref ParticleSpatial sp = ref spatials[i];
                    float cell = st.CellSize > 0.25f ? st.CellSize : 2f;
                    int executed = 0;

                    while (st.StepAccumulator >= period && executed < MaxStepsPerTick)
                    {
                        st.StepAccumulator -= period;
                        executed++;

                        uint h = NextDeterministicHash(ref st.RngState);
                        float stayRoll = (h & 0xFFFFu) * (1f / 65536f);
                        if (stayRoll >= st.StayChance)
                        {
                            if (st.Rule == CellularStepRule.RandomWalk8)
                            {
                                int dir8 = (int)((h >> 16) & 7u);
                                sp.Position.X += Walk8Dx[dir8] * cell;
                                sp.Position.Y += Walk8Dy[dir8] * cell;
                            }
                            else
                            {
                                // 4 向正交 90° 折线：0/1 直行 (50%)、2 左转 90° (25%)、3 右转 90° (25%)，永不 180° 回头
                                uint turnRoll = (h >> 16) & 3u;
                                byte dir4 = (byte)(st.LastDir & 3);
                                if (turnRoll == 2u)
                                    dir4 = (byte)((dir4 + 3) & 3);
                                else if (turnRoll == 3u)
                                    dir4 = (byte)((dir4 + 1) & 3);

                                st.LastDir = dir4;
                                sp.Position.X += Ortho4Dx[dir4] * cell;
                                sp.Position.Y += Ortho4Dy[dir4] * cell;
                            }
                        }

                        // 跳步后立即对齐晶格，保持像素细胞颗粒感
                        sp.Position.X = MathF.Round(sp.Position.X / cell) * cell;
                        sp.Position.Y = MathF.Round(sp.Position.Y / cell) * cell;

                        if (st.EnableDiscreteStepFade)
                        {
                            float flickRoll = ((h >> 20) & 0xFFu) * (1f / 255f);
                            st.CurrentFlicker = 0.80f + flickRoll * 0.34f;
                        }
                        else
                        {
                            st.CurrentFlicker = 1f;
                        }
                    }

                    // 极端卡顿时丢弃多余积压，避免单帧瞬间瞬移过远
                    if (st.StepAccumulator >= period)
                        st.StepAccumulator %= period;
                }
            }

            // 2. 可选离散 3 档缩阶（仅对未挂载 ParticleScaleOverLife 的粒子生效，零破坏 ScaleOverLife 兼容性）
            var scaleQuery = slot.GetOrCreateQuery(DiscreteScaleSlot, static s =>
                s.Query<ParticleLife, ParticleCellularStep, ParticlePose2D>().WithoutAnyComponents(ComponentTypes.Get<ParticleScaleOverLife>()));
            foreach (var (lifeChunk, stepChunk, poseChunk, _) in scaleQuery.Chunks)
            {
                ReadOnlySpan<ParticleLife> lives = lifeChunk.Span;
                Span<ParticleCellularStep> steps = stepChunk.Span;
                Span<ParticlePose2D> poses = poseChunk.Span;

                for (int i = 0; i < steps.Length; i++)
                {
                    ref ParticleCellularStep st = ref steps[i];
                    if (!st.EnableDiscreteStepFade)
                        continue;

                    ref ParticlePose2D pose = ref poses[i];
                    if (st.BaseScale.X <= 0f && st.BaseScale.Y <= 0f)
                        st.BaseScale = pose.Scale;

                    float age = lives[i].NormalizedAge;
                    float tier;
                    if (age < 0.45f)
                        tier = 1f;
                    else if (age < 0.78f)
                        tier = 0.68f;
                    else
                        tier = 0.38f;
                    pose.Scale = st.BaseScale * tier;
                }
            }

            // 3. 将轻度细胞闪烁同步至 ARealmPearlRenderData.Brightness
            var flickerQuery = slot.GetOrCreateQuery(PearlFlickerSlot, static s => s.Query<ParticleCellularStep, ARealmPearlRenderData>());
            foreach (var (stepChunk, pearlChunk, _) in flickerQuery.Chunks)
            {
                ReadOnlySpan<ParticleCellularStep> steps = stepChunk.Span;
                Span<ARealmPearlRenderData> pearls = pearlChunk.Span;

                for (int i = 0; i < steps.Length; i++)
                {
                    if (steps[i].EnableDiscreteStepFade)
                        pearls[i].Brightness = steps[i].CurrentFlicker;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint NextDeterministicHash(ref uint state)
        {
            // SplitMix32 无锁确定性整数位混合哈希
            uint z = state += 0x9E3779B9u;
            z = (z ^ (z >> 16)) * 0x85EBCA6Bu;
            z = (z ^ (z >> 13)) * 0xC2B2AE35u;
            return z ^ (z >> 16);
        }
    }
}
