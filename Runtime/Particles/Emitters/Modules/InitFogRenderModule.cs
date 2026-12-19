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
    /// <summary>雾粒子渲染初始化模块（提供并初始化 <see cref="ParticleRenderBase"/> 与 <see cref="FogRenderData"/>）。</summary>
    [ProvidesComponents(typeof(ParticleRenderBase), typeof(FogRenderData))]
    public sealed class InitFogRenderModule : IParticleSpawnModule
    {
        private static readonly ComponentTypes Provided = ComponentTypes.Get<ParticleRenderBase, FogRenderData>();

        /// <summary>目标渲染目标句柄。</summary>
        public RenderTargetHandle Target { get; }

        /// <summary>雾粒子使用的受管硬件实例化材质句柄。</summary>
        public MaterialHandle Material { get; }

        /// <summary>未缩放时的基准像素宽高。</summary>
        [DebugMin(0f)]
        public Vector2 BaseSize { get; }

        /// <summary>起始 HDR 颜色（固定色或随机下界）。</summary>
        [DebugField(IsHdrColor = true)]
        public Vector4 StartColor { get; }

        /// <summary>可选起始 HDR 颜色上界（非空时每个粒子在两色间随机插值）。</summary>
        [DebugField(IsHdrColor = true)]
        public Vector4? StartColorMax { get; }

        /// <summary>雾形态帧索引（<c>0..3</c> 为固定形态；<c>&lt; 0</c> 时按粒子随机抽取 4 种形态之一）。</summary>
        public int VariantIndex { get; }

        /// <summary>同目标内的子图层编号。</summary>
        public byte SubLayer { get; }

        /// <summary>同子图层内的有符号排序权重。</summary>
        public short SortOrder { get; }

        /// <summary>相对面片中心的归一化锚点偏移。</summary>
        public Vector2 Pivot { get; }

        public ParticleSpawnPhase Phase => ParticleSpawnPhase.Render;
        public ComponentTypes ProvidedComponents => Provided;

        public InitFogRenderModule(RenderTargetHandle target, MaterialHandle material, Vector2 baseSize,
            Vector4? startColor = null, Vector4? startColorMax = null, int variantIndex = -1,
            byte subLayer = 0, short sortOrder = 0, Vector2 pivot = default)
        {
            Target = target;
            Material = material;
            BaseSize = baseSize;
            StartColor = startColor ?? Vector4.One;
            StartColorMax = startColorMax;
            VariantIndex = variantIndex;
            SubLayer = subLayer;
            SortOrder = sortOrder;
            Pivot = pivot;
        }

        public InitFogRenderModule(BuiltInRenderTarget target, MaterialHandle material, Vector2 baseSize,
            Vector4? startColor = null, Vector4? startColorMax = null, int variantIndex = -1,
            byte subLayer = 0, short sortOrder = 0, Vector2 pivot = default)
            : this((RenderTargetHandle)target, material, baseSize, startColor, startColorMax, variantIndex, subLayer, sortOrder, pivot)
        {
        }

        public void Initialize(in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng)
        {
            Span<FogRenderData> fogs = batch.GetSpan<FogRenderData>();
            bool hasSpatial = batch.Has<ParticleSpatial>();
            ReadOnlySpan<ParticleSpatial> spatials = hasSpatial ? batch.GetSpan<ParticleSpatial>() : ReadOnlySpan<ParticleSpatial>.Empty;

            for (int i = 0; i < fogs.Length; i++)
            {
                byte variant = VariantIndex >= 0 ? (byte)(VariantIndex & 3) : (byte)rng.NextInt(0, 4);
                uint randBits = rng.NextUInt32();
                float seed;
                if (hasSpatial)
                {
                    // 用初始坐标与速度做整数异或混种（结合粒子随机位），生成每粒子稳定且互异的消散边缘噪声种子，避免逐帧实时异或引发 60Hz 雪花闪烁
                    ref readonly ParticleSpatial sp = ref spatials[i];
                    uint px = unchecked((uint)(int)MathF.Floor(sp.Position.X));
                    uint py = unchecked((uint)(int)MathF.Floor(sp.Position.Y));
                    uint vx = unchecked((uint)(int)MathF.Round(sp.Velocity.X * 16f));
                    uint vy = unchecked((uint)(int)MathF.Round(sp.Velocity.Y * 16f));
                    uint h = (px * 73856093u) ^ (py * 19349663u) ^ (vx * 83492791u) ^ (vy * 2971215073u) ^ randBits;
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

                fogs[i] = new FogRenderData(variant, seed);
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
