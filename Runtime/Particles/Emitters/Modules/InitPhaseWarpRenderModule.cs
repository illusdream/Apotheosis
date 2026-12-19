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
    /// <summary>相位折跃空间切口粒子渲染初始化模块（提供并初始化 <see cref="ParticleRenderBase"/> 与 <see cref="PhaseWarpRenderData"/>）。</summary>
    [ProvidesComponents(typeof(ParticleRenderBase), typeof(PhaseWarpRenderData))]
    public sealed class InitPhaseWarpRenderModule : IParticleSpawnModule
    {
        private static readonly ComponentTypes Provided = ComponentTypes.Get<ParticleRenderBase, PhaseWarpRenderData>();

        /// <summary>目标渲染目标句柄。</summary>
        public RenderTargetHandle Target { get; }

        /// <summary>相位折跃主通道受管材质句柄。</summary>
        public MaterialHandle Material { get; }

        /// <summary>未缩放时的基准切口像素宽高（默认长轴 84 × 短轴 28，对齐 <c>Projectile_974</c> 水平切口长轴）。</summary>
        [DebugMin(0f)]
        public Vector2 BaseSize { get; }

        /// <summary>起始染色与透明度。</summary>
        [DebugField(IsHdrColor = true)]
        public Vector4 StartColor { get; }

        /// <summary>外侧放射线 FBM 流动与收缩模式方向（<c>+1</c> 为起点向内吸扯闭合，<c>-1</c> 为落点撑开后向外流动缝合）。</summary>
        public float FlowDir { get; }

        /// <summary>同目标内的子图层编号。</summary>
        public byte SubLayer { get; }

        /// <summary>同子图层内的有符号排序权重。</summary>
        public short SortOrder { get; }

        /// <summary>相对面片中心的归一化锚点偏移。</summary>
        public Vector2 Pivot { get; }

        public ParticleSpawnPhase Phase => ParticleSpawnPhase.Render;
        public ComponentTypes ProvidedComponents => Provided;

        public InitPhaseWarpRenderModule(RenderTargetHandle target, MaterialHandle material, Vector2? baseSize = null, float flowDir = -1f,
            Vector4? startColor = null, byte subLayer = 0, short sortOrder = 0, Vector2 pivot = default)
        {
            Target = target;
            Material = material;
            BaseSize = baseSize ?? new Vector2(84f, 28f);
            FlowDir = flowDir >= 0f ? 1f : -1f;
            StartColor = startColor ?? Vector4.One;
            SubLayer = subLayer;
            SortOrder = sortOrder;
            Pivot = pivot;
        }

        public InitPhaseWarpRenderModule(BuiltInRenderTarget target, MaterialHandle material, Vector2? baseSize = null, float flowDir = -1f,
            Vector4? startColor = null, byte subLayer = 0, short sortOrder = 0, Vector2 pivot = default)
            : this((RenderTargetHandle)target, material, baseSize, flowDir, startColor, subLayer, sortOrder, pivot)
        {
        }

        public void Initialize(in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng)
        {
            Span<PhaseWarpRenderData> warps = batch.GetSpan<PhaseWarpRenderData>();
            bool hasSpatial = batch.Has<ParticleSpatial>();
            Span<ParticleSpatial> spatials = hasSpatial ? batch.GetSpan<ParticleSpatial>() : Span<ParticleSpatial>.Empty;

            // 世界空间发射时继承原点旋转角，便于工作台 Gizmo 与游戏逻辑实时定向单道切口
            if (!ctx.IsLocalSpace && batch.Has<ParticlePose2D>())
            {
                float originRot = MathF.Atan2(ctx.Origin.WorldMatrix.M12, ctx.Origin.WorldMatrix.M11);
                if (originRot != 0f)
                {
                    Span<ParticlePose2D> poses = batch.GetSpan<ParticlePose2D>();
                    for (int i = 0; i < poses.Length; i++)
                        poses[i].Rotation += originRot;
                }
            }

            for (int i = 0; i < warps.Length; i++)
            {
                uint randBits = rng.NextUInt32();
                float seed;
                if (hasSpatial)
                {
                    ref readonly ParticleSpatial sp = ref spatials[i];
                    uint px = unchecked((uint)(int)MathF.Floor(sp.Position.X));
                    uint py = unchecked((uint)(int)MathF.Floor(sp.Position.Y));
                    uint h = (px * 73856093u) ^ (py * 19349663u) ^ randBits ^ unchecked((uint)i * 2654435761u);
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

                warps[i] = new PhaseWarpRenderData(seed, FlowDir);
            }

            batch.Fill(new ParticleRenderBase(Target, Material, BaseSize, StartColor, SubLayer, SortOrder, Pivot));
        }
    }
}
