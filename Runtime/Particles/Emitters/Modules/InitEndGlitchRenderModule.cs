#nullable enable

using System;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Fragments;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Friflo.Engine.ECS;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Particles.Emitters.Modules
{
    /// <summary>终焉撕裂故障粒子渲染初始化模块（提供并初始化 <see cref="ParticleRenderBase"/> 与 <see cref="EndGlitchRenderData"/>）。</summary>
    [ProvidesComponents(typeof(ParticleRenderBase), typeof(EndGlitchRenderData))]
    public sealed class InitEndGlitchRenderModule : IParticleSpawnModule
    {
        private static readonly ComponentTypes Provided = ComponentTypes.Get<ParticleRenderBase, EndGlitchRenderData>();

        /// <summary>目标渲染目标句柄。</summary>
        public RenderTargetHandle Target { get; }

        /// <summary>终焉撕裂粒子使用的受管硬件实例化材质句柄。</summary>
        public MaterialHandle Material { get; }

        /// <summary>未缩放时的基准像素宽高。</summary>
        [DebugMin(0f)]
        public Vector2 BaseSize { get; }

        /// <summary>起始颜色（主要使用 <c>W</c> 通道作为基础透明度，可直接配合 <see cref="InitColorOverLifeModule"/>）。</summary>
        [DebugField(IsHdrColor = true)]
        public Vector4 StartColor { get; }

        /// <summary>可选起始颜色上界（非空时每个粒子在两色间随机插值）。</summary>
        [DebugField(IsHdrColor = true)]
        public Vector4? StartColorMax { get; }

        /// <summary>同目标内的子图层编号。</summary>
        public byte SubLayer { get; }

        /// <summary>同子图层内的有符号排序权重。</summary>
        public short SortOrder { get; }

        /// <summary>相对面片中心的归一化锚点偏移。</summary>
        public Vector2 Pivot { get; }

        public ParticleSpawnPhase Phase => ParticleSpawnPhase.Render;
        public ComponentTypes ProvidedComponents => Provided;

        public InitEndGlitchRenderModule(RenderTargetHandle target, MaterialHandle material, Vector2 baseSize,
            Vector4? startColor = null, Vector4? startColorMax = null, byte subLayer = 0, short sortOrder = 0, Vector2 pivot = default)
        {
            Target = target;
            Material = material;
            BaseSize = baseSize;
            StartColor = startColor ?? new Vector4(1f, 1f, 1f, 0.78f);
            StartColorMax = startColorMax;
            SubLayer = subLayer;
            SortOrder = sortOrder;
            Pivot = pivot;
        }

        public InitEndGlitchRenderModule(BuiltInRenderTarget target, MaterialHandle material, Vector2 baseSize,
            Vector4? startColor = null, Vector4? startColorMax = null, byte subLayer = 0, short sortOrder = 0, Vector2 pivot = default)
            : this((RenderTargetHandle)target, material, baseSize, startColor, startColorMax, subLayer, sortOrder, pivot)
        {
        }

        public void Initialize(in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng)
        {
            Span<EndGlitchRenderData> glitches = batch.GetSpan<EndGlitchRenderData>();
            bool hasSpatial = batch.Has<ParticleSpatial>();
            ReadOnlySpan<ParticleSpatial> spatials = hasSpatial ? batch.GetSpan<ParticleSpatial>() : ReadOnlySpan<ParticleSpatial>.Empty;

            for (int i = 0; i < glitches.Length; i++)
            {
                uint randBits = rng.NextUInt32();
                float seed;
                if (hasSpatial)
                {
                    // 混合初始坐标与随机位，保证同帧同网格爆发的多个粒子拥有独立且分布均匀的种子
                    ref readonly ParticleSpatial sp = ref spatials[i];
                    uint px = unchecked((uint)(int)MathF.Floor(sp.Position.X));
                    uint py = unchecked((uint)(int)MathF.Floor(sp.Position.Y));
                    uint h = (px * 73856093u) ^ (py * 19349663u) ^ randBits;
                    h ^= h >> 16;
                    h *= 0x7feb352du;
                    h ^= h >> 15;
                    h *= 0x846ca68bu;
                    h ^= h >> 16;
                    seed = (h & 0x00FFFFFFu) * (1f / 16777216f);
                }
                else
                {
                    seed = (randBits & 0x00FFFFFFu) * (1f / 16777216f);
                }

                glitches[i] = new EndGlitchRenderData(seed);
            }

            if (StartColorMax is null)
            {
                batch.Fill(new ParticleRenderBase(Target, Material, BaseSize, StartColor, SubLayer, SortOrder, Pivot));
                return;
            }

            Vector4 cMin = StartColor;
            Vector4 cMax = StartColorMax.Value;
            Span<ParticleRenderBase> renders = batch.GetSpan<ParticleRenderBase>();
            for (int i = 0; i < renders.Length; i++)
                renders[i] = new ParticleRenderBase(Target, Material, BaseSize, rng.NextColorLerp(cMin, cMax), SubLayer, SortOrder, Pivot);
        }
    }
}
