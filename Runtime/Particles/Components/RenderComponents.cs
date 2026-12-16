#nullable enable

using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Friflo.Engine.ECS;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Particles.Components
{
    /// <summary>所有可渲染粒子共用的基础渲染数据组件（渲染路由与通用基础视觉数值）。</summary>
    public struct ParticleRenderBase : IComponent
    {
        /// <summary>提交的目标渲染目标句柄（决定所属 <c>RenderTiming</c> 或离屏通道如 <c>BloomMask</c>）。</summary>
        public RenderTargetHandle Target;

        /// <summary>同一渲染目标内的子图层编号（升序绘制）。</summary>
        public byte SubLayer;

        /// <summary>同一子图层内的排序权重（有符号升序绘制）。</summary>
        public short SortOrder;

        /// <summary>粒子使用的受管材质句柄。</summary>
        public MaterialHandle Material;

        /// <summary>HDR 乘法染色（各通道可大于 <c>1.0</c> 直接驱动选择性 Bloom）。</summary>
        public Vector4 Color;

        /// <summary>粒子未缩放时的基准像素宽高。</summary>
        public Vector2 BaseSize;

        /// <summary>相对面片中心的归一化锚点偏移（默认 <c>(0, 0)</c> 表示中心对齐）。</summary>
        public Vector2 Pivot;

        public ParticleRenderBase(RenderTargetHandle target, MaterialHandle material, Vector2 baseSize, Vector4? color = null, byte subLayer = 0, short sortOrder = 0, Vector2 pivot = default)
        {
            Target = target;
            SubLayer = subLayer;
            SortOrder = sortOrder;
            Material = material;
            Color = color ?? Vector4.One;
            BaseSize = baseSize;
            Pivot = pivot;
        }

        public ParticleRenderBase(BuiltInRenderTarget target, MaterialHandle material, Vector2 baseSize, Color color, byte subLayer = 0, short sortOrder = 0, Vector2 pivot = default)
            : this((RenderTargetHandle)target, material, baseSize, color.ToVector4(), subLayer, sortOrder, pivot)
        {
        }
    }

    /// <summary>基础图集 2D 面片 Shader（<c>DefaultBatch.fx / InstancedTech</c>）专属渲染组件。</summary>
    public struct QuadAtlasRenderData : IComponent
    {
        /// <summary>归一化图集 UV 矩形 <c>(uOffset, vOffset, uScale, vScale)</c>，直接映射至 <see cref="InstanceData.Custom"/>。</summary>
        public Vector4 UvRect;

        public QuadAtlasRenderData() => UvRect = InstanceData.FullUvRect;

        public QuadAtlasRenderData(Vector4 uvRect) => UvRect = uvRect;

        /// <summary>按图集总像素尺寸与子矩形构建归一化 UV 矩形。</summary>
        public static QuadAtlasRenderData FromPixels(int atlasWidth, int atlasHeight, Rectangle sourceRect)
        {
            if (atlasWidth <= 0 || atlasHeight <= 0)
                return new QuadAtlasRenderData(InstanceData.FullUvRect);

            float invW = 1f / atlasWidth;
            float invH = 1f / atlasHeight;
            return new QuadAtlasRenderData(new Vector4(sourceRect.X * invW, sourceRect.Y * invH, sourceRect.Width * invW, sourceRect.Height * invH));
        }

        /// <summary>按行列网格与帧索引计算对应单元格的归一化 UV 矩形。</summary>
        public static QuadAtlasRenderData FromGridCell(int columns, int rows, int frameIndex)
        {
            if (columns <= 0 || rows <= 0)
                return new QuadAtlasRenderData(InstanceData.FullUvRect);

            long total = (long)columns * rows;
            long idx = ((frameIndex % total) + total) % total;
            int col = (int)(idx % columns);
            int row = (int)(idx / columns);
            float cellW = 1f / columns;
            float cellH = 1f / rows;
            return new QuadAtlasRenderData(new Vector4(col * cellW, row * cellH, cellW, cellH));
        }
    }

    /// <summary>像素化色阶雾粒子 Shader（<c>FogParticle.fx / InstancedTech</c>）专属渲染组件。</summary>
    public struct FogRenderData : IComponent
    {
        /// <summary>雾形态变体帧索引（<c>0..3</c>，对应 1×4 竖排图集中的单帧）。</summary>
        public byte VariantIndex;

        /// <summary>每粒子固定噪声种子（<c>[0, 1)</c>，由出生坐标与速度异或派生，供 Shader 消散边缘噪声使用）。</summary>
        public float NoiseSeed;

        public FogRenderData(byte variantIndex, float noiseSeed = 0f)
        {
            VariantIndex = (byte)(variantIndex & 3);
            NoiseSeed = noiseSeed;
        }
    }

    /// <summary>终焉撕裂故障粒子 Shader（<c>EndGlitchParticle.fx / InstancedTech</c>）专属渲染组件。</summary>
    public struct EndGlitchRenderData : IComponent
    {
        /// <summary>粒子生成时注入的固定随机种子（<c>[0, 1)</c>，映射至 <c>InstCustom.x</c>）。</summary>
        public float Seed;

        public EndGlitchRenderData(float seed) => Seed = seed;
    }

    /// <summary>相位折跃空间切口粒子 Shader（<c>PhaseWarpParticle.fx / InstancedTech</c>）专属渲染组件。</summary>
    public struct PhaseWarpRenderData : IComponent
    {
        /// <summary>每粒子固定随机种子（<c>[0, 1)</c>，映射至 <c>InstCustom.x</c>）。</summary>
        public float Seed;

        /// <summary>外侧放射线 FBM 流动与收缩模式方向（<c>+1</c> 为起点向内吸扯闭合，<c>-1</c> 为落点撑开后向外流动缝合，映射至 <c>InstCustom.z</c>）。</summary>
        public float FlowDir;

        public PhaseWarpRenderData(float seed, float flowDir)
        {
            Seed = seed;
            FlowDir = flowDir >= 0f ? 1f : -1f;
        }
    }

    /// <summary>A 界通用几何珠光微粒形态位掩码（对应 <c>ARealmGeomAtlas.png</c> 的 2×2 图集格位）。</summary>
    [System.Flags]
    public enum ARealmGeomShapeMask : byte
    {
        /// <summary>左上格 <c>(0,0)</c>：软边圆。</summary>
        Circle = 1 << 0,

        /// <summary>右上格 <c>(1,0)</c>：圆角正方（旋转 45° 即兼作菱形）。</summary>
        Square = 1 << 1,

        /// <summary>左下格 <c>(0,1)</c>：居中等边三角形。</summary>
        Triangle = 1 << 2,

        /// <summary>右下格 <c>(1,1)</c>：内凹四角星芒。</summary>
        Star4 = 1 << 3,

        /// <summary>折跃默认混合形态（圆 + 方/菱形 + 三角）。</summary>
        DefaultWarpMix = Circle | Square | Triangle,

        /// <summary>全部 4 种几何形态。</summary>
        All = Circle | Square | Triangle | Star4,
    }

    /// <summary>A 界通用几何珠光微粒 Shader（<c>ARealmPearlParticle.fx / InstancedTech</c>）专属渲染组件。</summary>
    public struct ARealmPearlRenderData : IComponent
    {
        /// <summary>每粒子固定随机种子（<c>[0, 1)</c>，映射至 <c>InstCustom.x</c>）。</summary>
        public float Seed;

        /// <summary>2×2 几何图集索引（<c>0</c>=圆、<c>1</c>=方、<c>2</c>=三角、<c>3</c>=四角星，映射至 <c>InstCustom.y</c>）。</summary>
        public byte ShapeIndex;

        /// <summary>亮度/细胞闪烁倍率（默认 <c>1.0</c>，映射至 <c>InstCustom.w</c>）。</summary>
        public float Brightness;

        public ARealmPearlRenderData(float seed, byte shapeIndex, float brightness = 1f)
        {
            Seed = seed;
            ShapeIndex = (byte)(shapeIndex & 3);
            Brightness = brightness >= 0f ? brightness : 1f;
        }
    }
}
