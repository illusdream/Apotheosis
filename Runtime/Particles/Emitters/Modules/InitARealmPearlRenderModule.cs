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
    /// <summary>A 界通用几何珠光微粒渲染初始化模块（提供并初始化 <see cref="ParticleRenderBase"/> 与 <see cref="ARealmPearlRenderData"/>）。</summary>
    [ProvidesComponents(typeof(ParticleRenderBase), typeof(ARealmPearlRenderData))]
    public sealed class InitARealmPearlRenderModule : IParticleSpawnModule
    {
        private static readonly ComponentTypes Provided = ComponentTypes.Get<ParticleRenderBase, ARealmPearlRenderData>();

        private readonly byte[] _allowedShapes;

        /// <summary>目标渲染目标句柄。</summary>
        public RenderTargetHandle Target { get; }

        /// <summary>A 界几何珠光微粒主通道受管材质句柄。</summary>
        public MaterialHandle Material { get; }

        /// <summary>未缩放时的基准像素宽高（默认 <c>10×10</c>）。</summary>
        [DebugMin(0f)]
        public Vector2 BaseSize { get; }

        /// <summary>允许随机抽取的 2×2 图集形态位掩码。</summary>
        public ARealmGeomShapeMask ShapeMask { get; }

        /// <summary>抽到方形时旋转 45° 充当菱形的概率（<c>0..1</c>，默认 <c>0.50</c>）。</summary>
        [DebugRange(0f, 1f)]
        public float SquareDiamondChance { get; }

        /// <summary>起始染色与透明度。</summary>
        [DebugField(IsHdrColor = true)]
        public Vector4 StartColor { get; }

        /// <summary>同目标内的子图层编号。</summary>
        public byte SubLayer { get; }

        /// <summary>同子图层内的有符号排序权重。</summary>
        public short SortOrder { get; }

        /// <summary>相对面片中心的归一化锚点偏移。</summary>
        public Vector2 Pivot { get; }

        public ParticleSpawnPhase Phase => ParticleSpawnPhase.Render;
        public ComponentTypes ProvidedComponents => Provided;

        public InitARealmPearlRenderModule(RenderTargetHandle target, MaterialHandle material, Vector2? baseSize = null,
            ARealmGeomShapeMask shapeMask = ARealmGeomShapeMask.DefaultWarpMix, float squareDiamondChance = 0.50f,
            Vector4? startColor = null, byte subLayer = 0, short sortOrder = 0, Vector2 pivot = default)
        {
            Target = target;
            Material = material;
            BaseSize = baseSize ?? new Vector2(10f, 10f);
            ShapeMask = shapeMask == 0 ? ARealmGeomShapeMask.Circle : shapeMask;
            SquareDiamondChance = Math.Clamp(squareDiamondChance, 0f, 1f);
            StartColor = startColor ?? Vector4.One;
            SubLayer = subLayer;
            SortOrder = sortOrder;
            Pivot = pivot;
            _allowedShapes = BuildAllowedShapeArray(ShapeMask);
        }

        public InitARealmPearlRenderModule(BuiltInRenderTarget target, MaterialHandle material, Vector2? baseSize = null,
            ARealmGeomShapeMask shapeMask = ARealmGeomShapeMask.DefaultWarpMix, float squareDiamondChance = 0.50f,
            Vector4? startColor = null, byte subLayer = 0, short sortOrder = 0, Vector2 pivot = default)
            : this((RenderTargetHandle)target, material, baseSize, shapeMask, squareDiamondChance, startColor, subLayer, sortOrder, pivot)
        {
        }

        public void Initialize(in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng)
        {
            Span<ARealmPearlRenderData> pearls = batch.GetSpan<ARealmPearlRenderData>();
            bool hasPose2D = batch.Has<ParticlePose2D>();
            Span<ParticlePose2D> poses = hasPose2D ? batch.GetSpan<ParticlePose2D>() : Span<ParticlePose2D>.Empty;
            byte[] shapes = _allowedShapes;
            int shapeCount = shapes.Length;

            for (int i = 0; i < pearls.Length; i++)
            {
                float seed = rng.NextFloat();
                byte shape = shapeCount == 1 ? shapes[0] : shapes[rng.NextInt(0, shapeCount)];

                // 正方形态按概率旋转 45° 兼作菱形，避免 2x2 图集冗余存储
                if (hasPose2D && shape == 1 && SquareDiamondChance > 0f && rng.NextFloat() < SquareDiamondChance)
                    poses[i].Rotation += MathHelper.PiOver4;

                pearls[i] = new ARealmPearlRenderData(seed, shape, brightness: 1f);
            }

            batch.Fill(new ParticleRenderBase(Target, Material, BaseSize, StartColor, SubLayer, SortOrder, Pivot));
        }

        internal static byte[] BuildAllowedShapeArray(ARealmGeomShapeMask mask)
        {
            int count = 0;
            for (int bit = 0; bit < 4; bit++)
            {
                if (((byte)mask & (1 << bit)) != 0)
                    count++;
            }

            if (count == 0)
                return new byte[] { 0 };

            var result = new byte[count];
            int w = 0;
            for (int bit = 0; bit < 4; bit++)
            {
                if (((byte)mask & (1 << bit)) != 0)
                    result[w++] = (byte)bit;
            }
            return result;
        }
    }
}
