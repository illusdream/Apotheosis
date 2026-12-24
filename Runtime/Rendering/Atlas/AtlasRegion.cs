#nullable enable

using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Rendering.Atlas
{
    /// <summary>动态纹理图集中单个子区域的归一化 UV 与有效像素尺寸。</summary>
    public readonly struct AtlasRegion
    {
        /// <summary>归一化 UV 矩形 <c>(uOffset, vOffset, uScale, vScale)</c>，与 <c>QuadAtlasRenderData.UvRect</c> 同构。</summary>
        public readonly Vector4 UvRect;

        /// <summary>原始有效内容像素宽高（不含 Padding），可直接用于精灵或粒子 <c>BaseSize</c>。</summary>
        public readonly Vector2 Size;

        /// <summary>区域是否包含有效的正像素尺寸。</summary>
        public bool IsValid => Size.X > 0f && Size.Y > 0f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public AtlasRegion(Vector4 uvRect, Vector2 size)
        {
            UvRect = uvRect;
            Size = size;
        }

        /// <summary>由图集宽高与内部有效像素矩形计算归一化 <see cref="AtlasRegion"/>。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static AtlasRegion FromPixels(int atlasWidth, int atlasHeight, Rectangle pixelRect)
        {
            if (atlasWidth <= 0 || atlasHeight <= 0 || pixelRect.Width <= 0 || pixelRect.Height <= 0)
                return default;

            float invW = 1f / atlasWidth;
            float invH = 1f / atlasHeight;
            var uvRect = new Vector4(pixelRect.X * invW, pixelRect.Y * invH, pixelRect.Width * invW, pixelRect.Height * invH);
            return new AtlasRegion(uvRect, new Vector2(pixelRect.Width, pixelRect.Height));
        }
    }
}
