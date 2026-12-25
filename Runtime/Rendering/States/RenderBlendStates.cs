#nullable enable

using Microsoft.Xna.Framework.Graphics;

namespace Apotheosis.Runtime.Rendering.States
{
    /// <summary>渲染管线公共只读混合状态预设（静态不可变，禁止外部修改或释放）。</summary>
    public static class RenderBlendStates
    {
        /// <summary>预乘擦除遮罩混合状态，同步按 <c>1 - Src.a</c> 衰减目标 RGB 与 Alpha。</summary>
        // Final.rgba = Dst.rgba * (1 - Src.a)，同步缩放 RGB 与 Alpha 保持预乘不变式；调用方 PS 须保证 Src.a 落在 [0, 1]
        public static readonly BlendState EraseMaskBlend = new()
        {
            Name = "Apotheosis.EraseMaskBlend",
            ColorBlendFunction = BlendFunction.Add,
            ColorSourceBlend = Blend.Zero,
            ColorDestinationBlend = Blend.InverseSourceAlpha,
            AlphaBlendFunction = BlendFunction.Add,
            AlphaSourceBlend = Blend.Zero,
            AlphaDestinationBlend = Blend.InverseSourceAlpha,
        };

        /// <summary>离屏复合加法混合状态，RGB 按 <c>Src.a</c> 累加且保持目标 Alpha 不变。</summary>
        // Final.rgb = Dst.rgb + Src.rgb * Src.a，Final.a = Dst.a；PS 输出直通 RGB 与权重 Alpha，
        // 发光区保持 RT.a == 0，以预乘 AlphaBlend 回填主屏时呈无黑底纯加法叠加
        public static readonly BlendState CompositeAdditive = new()
        {
            Name = "Apotheosis.CompositeAdditive",
            ColorBlendFunction = BlendFunction.Add,
            ColorSourceBlend = Blend.SourceAlpha,
            ColorDestinationBlend = Blend.One,
            AlphaBlendFunction = BlendFunction.Add,
            AlphaSourceBlend = Blend.Zero,
            AlphaDestinationBlend = Blend.One,
        };
    }
}
