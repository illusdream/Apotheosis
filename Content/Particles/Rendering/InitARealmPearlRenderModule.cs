#nullable enable

using System;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Particles.Fragments;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Friflo.Engine.ECS;
using Microsoft.Xna.Framework;

namespace Apotheosis.Content.Particles
{
    /// <summary>A 界通用菱形珠光微粒渲染初始化模块（提供并初始化 <see cref="ParticleRenderBase"/> 与 <see cref="ARealmPearlRenderData"/>）。</summary>
    [ProvidesComponents(typeof(ParticleRenderBase), typeof(ARealmPearlRenderData))]
    public sealed class InitARealmPearlRenderModule : IParticleSpawnModule
    {
        private static readonly ComponentTypes Provided = ComponentTypes.Get<ParticleRenderBase, ARealmPearlRenderData>();

        /// <summary>目标渲染目标句柄。</summary>
        public RenderTargetHandle Target { get; }

        /// <summary>未缩放时的基准像素宽高（默认 <c>10×10</c>）。</summary>
        [DebugMin(0f)]
        public Vector2 BaseSize { get; }

        /// <summary>起始染色与透明度。</summary>
        [DebugField(IsHdrColor = true)]
        public Vector4 StartColor { get; }

        /// <summary>同目标内的子图层编号。</summary>
        public byte SubLayer { get; }

        /// <summary>同子图层内的有符号排序权重。</summary>
        public sbyte SortOrder { get; }

        /// <summary>相对面片中心的归一化锚点偏移。</summary>
        public Vector2 Pivot { get; }

        public ParticleSpawnPhase Phase => ParticleSpawnPhase.Render;
        public ComponentTypes ProvidedComponents => Provided;

        public InitARealmPearlRenderModule(RenderTargetHandle target, Vector2? baseSize = null, Vector4? startColor = null,
            byte subLayer = 0, sbyte sortOrder = 0, Vector2 pivot = default)
        {
            Target = target;
            BaseSize = baseSize ?? new Vector2(10f, 10f);
            StartColor = startColor ?? Vector4.One;
            SubLayer = subLayer;
            SortOrder = sortOrder;
            Pivot = pivot;
        }

        public InitARealmPearlRenderModule(BuiltInRenderTarget target, Vector2? baseSize = null, Vector4? startColor = null,
            byte subLayer = 0, sbyte sortOrder = 0, Vector2 pivot = default)
            : this(BuiltInRenderTargets.Get(target), baseSize, startColor, subLayer, sortOrder, pivot)
        {
        }

        public void Initialize(in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng)
        {
            Span<ARealmPearlRenderData> pearls = batch.GetSpan<ARealmPearlRenderData>();
            for (int i = 0; i < pearls.Length; i++)
                pearls[i] = new ARealmPearlRenderData(rng.NextFloat(), brightness: 1f);

            batch.Fill(new ParticleRenderBase(Target, MaterialHandle.Invalid, BaseSize, StartColor, SubLayer, SortOrder, Pivot));
        }
    }
}
