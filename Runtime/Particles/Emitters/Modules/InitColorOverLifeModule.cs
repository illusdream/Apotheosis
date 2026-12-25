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
    /// <summary>生命周期颜色渐变初始化模块（提供 <see cref="ParticleColorOverLife"/>，默认自动继承每个粒子已写入的 <see cref="ParticleRenderBase.Color"/> 作为起始色）。</summary>
    [ProvidesComponents(typeof(ParticleColorOverLife))]
    [RequiresComponents(typeof(ParticleRenderBase))]
    public sealed class InitColorOverLifeModule : IParticleSpawnModule
    {
        private static readonly ComponentTypes Provided = ComponentTypes.Get<ParticleColorOverLife>();
        private static readonly ComponentTypes Required = ComponentTypes.Get<ParticleRenderBase>();

        /// <summary>可选固定起始色覆盖（为 <c>null</c> 时自动继承每个粒子当前的 <see cref="ParticleRenderBase.Color"/>）。</summary>
        [DebugField(IsHdrColor = true)]
        public ParamValue<Vector4>? StartColorOverride { get; }

        /// <summary>生命末期 HDR 目标颜色。</summary>
        [DebugField(IsHdrColor = true)]
        public ParamValue<Vector4> EndColor { get; }

        /// <summary>颜色插值缓动曲线。</summary>
        public EaseType Ease { get; }

        /// <summary>归一化寿命渐变起始进度（<c>0..1</c>，在此之前保持起始色，之后按缓动曲线过渡到终点色）。</summary>
        [DebugRange(0f, 1f)]
        public float StartProgress { get; }

        public ParticleSpawnPhase Phase => ParticleSpawnPhase.Behavior;
        public ComponentTypes ProvidedComponents => Provided;
        public ComponentTypes RequiredComponents => Required;

        public InitColorOverLifeModule(ParamValue<Vector4> endColor, EaseType ease = EaseType.Linear, ParamValue<Vector4>? startColorOverride = null, float startProgress = 0f)
        {
            EndColor = endColor;
            Ease = ease;
            StartColorOverride = startColorOverride;
            StartProgress = float.IsFinite(startProgress) ? Math.Clamp(startProgress, 0f, 1f) : 0f;
        }

        public InitColorOverLifeModule(Color endColor, EaseType ease = EaseType.Linear, Color? startColorOverride = null, float startProgress = 0f)
            : this(endColor.ToVector4(), ease, startColorOverride.HasValue ? new ParamValue<Vector4>(startColorOverride.Value.ToVector4()) : null, startProgress)
        {
        }

        public void Initialize(in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng)
        {
            Vector4 endCol = EndColor.Resolve(in ctx.Params);
            EaseType ease = Ease;
            float startProgress = StartProgress;

            if (StartColorOverride.HasValue)
            {
                Vector4 fixedStart = StartColorOverride.Value.Resolve(in ctx.Params);
                batch.Fill(new ParticleColorOverLife(fixedStart, endCol, ease, startProgress));
                // 同步回写基础颜色，保证在游戏暂停或 TimeScale == 0 爆发时首帧视觉与渐变起点一致
                if (batch.Has<ParticleRenderBase>())
                {
                    Span<ParticleRenderBase> renders = batch.GetSpan<ParticleRenderBase>();
                    for (int i = 0; i < renders.Length; i++)
                        renders[i].Color = fixedStart;
                }

                return;
            }

            Span<ParticleColorOverLife> curves = batch.GetSpan<ParticleColorOverLife>();
            if (batch.Has<ParticleRenderBase>())
            {
                ReadOnlySpan<ParticleRenderBase> renders = batch.GetSpan<ParticleRenderBase>();
                for (int i = 0; i < curves.Length; i++)
                    curves[i] = new ParticleColorOverLife(renders[i].Color, endCol, ease, startProgress);
            }
            else
            {
                batch.Fill(new ParticleColorOverLife(Vector4.One, endCol, ease, startProgress));
            }
        }
    }
}
