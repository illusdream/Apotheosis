#nullable enable

using System;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace Apotheosis.Runtime.Rendering.Lighting
{
    /// <summary>世界光照纹理采集与管理模块（1 纹素对应 1 物块，配合 GPU 线性采样实现平滑受光）。</summary>
    public sealed class WorldLightMapModule
    {
        /// <summary>视口四周额外采集的物块外扩边距。</summary>
        public const int PaddingTiles = 2;

        private static readonly Color[] WhitePixelData = [Color.White];

        private Texture2D? _lightTexture;
        private Texture2D? _whiteFallback;
        private Color[] _cpuBuffer = Array.Empty<Color>();
        private Vector4 _worldBounds;
        private volatile bool _hasCapturedLightMap;
        private int _revision;

        /// <summary>当前可用的世界光照纹理（未采集时回退至 1×1 纯白纹理，服务端或未初始化时可能为 <c>null</c>）。</summary>
        public Texture2D? Texture
        {
            get
            {
                if (Main.dedServ)
                    return null;

                if (_hasCapturedLightMap)
                {
                    Texture2D? lightTex = _lightTexture;
                    if (lightTex is { IsDisposed: false })
                        return lightTex;
                }

                Texture2D? fallback = _whiteFallback;
                return fallback is { IsDisposed: false } ? fallback : null;
            }
        }

        /// <summary>世界光照纹理覆盖范围：<c>(minWorldX, minWorldY, 1 / spanWorldX, 1 / spanWorldY)</c>。</summary>
        public Vector4 WorldBounds => _worldBounds;

        /// <summary>光照图修订号（每次成功采集或状态复位递增）。</summary>
        public int Revision => Volatile.Read(ref _revision);

        /// <summary>当前是否已完成有效世界光照采集。</summary>
        public bool HasCapturedLightMap => _hasCapturedLightMap;

        /// <summary>获取实时光照纹理，或在尚未采集时惰性创建并返回 1×1 纯白回退纹理。</summary>
        public Texture2D? GetTextureOrFallback(GraphicsDevice? gd)
        {
            if (Main.dedServ)
                return null;

            if (_hasCapturedLightMap)
            {
                Texture2D? lightTex = _lightTexture;
                if (lightTex is { IsDisposed: false } && (gd is null || ReferenceEquals(lightTex.GraphicsDevice, gd)))
                    return lightTex;
            }

            return EnsureWhiteFallback(gd);
        }

        /// <summary>按当前相机可见世界范围采集物块光照并上传至动态纹理。</summary>
        public void CaptureFromCurrentCamera(GraphicsDevice gd)
        {
            if (Main.dedServ || Main.gameMenu || gd is null || gd.IsDisposed)
                return;

            Vector2 viewPos = Main.Camera.ScaledPosition;
            Vector2 viewSize = Main.Camera.ScaledSize;
            int maxTilesX = Main.maxTilesX;
            int maxTilesY = Main.maxTilesY;
            if (viewSize.X <= 0f || viewSize.Y <= 0f || maxTilesX <= 0 || maxTilesY <= 0)
                return;

            // 按当前视口尺寸固定纹理宽高，避免相机平移时因向下/向上取整边界抖动而频繁重建纹理
            int desiredW = Math.Clamp((int)MathF.Ceiling(viewSize.X / 16f) + 1 + PaddingTiles * 2, 1, maxTilesX);
            int desiredH = Math.Clamp((int)MathF.Ceiling(viewSize.Y / 16f) + 1 + PaddingTiles * 2, 1, maxTilesY);
            int minTileX = Math.Clamp((int)MathF.Floor(viewPos.X / 16f) - PaddingTiles, 0, maxTilesX - desiredW);
            int minTileY = Math.Clamp((int)MathF.Floor(viewPos.Y / 16f) - PaddingTiles, 0, maxTilesY - desiredH);

            Texture2D? tex = _lightTexture;
            if (tex is null || tex.IsDisposed || !ReferenceEquals(tex.GraphicsDevice, gd) || tex.Width != desiredW || tex.Height != desiredH)
            {
                UnbindTextureSlots(gd, tex);
                _lightTexture = null;
                GpuResourceHelper.DisposeSafe(tex);
                tex = new Texture2D(gd, desiredW, desiredH, false, SurfaceFormat.Color);
                _lightTexture = tex;
            }

            int pixelCount = desiredW * desiredH;
            Color[] buffer = _cpuBuffer;
            if (buffer.Length < pixelCount)
            {
                buffer = new Color[pixelCount];
                _cpuBuffer = buffer;
            }

            for (int y = 0; y < desiredH; y++)
            {
                int tileY = minTileY + y;
                int rowOffset = y * desiredW;
                for (int x = 0; x < desiredW; x++)
                    buffer[rowOffset + x] = Terraria.Lighting.GetColor(minTileX + x, tileY);
            }

            UnbindTextureSlots(gd, tex);
            tex.SetData(buffer, 0, pixelCount);

            _worldBounds = new Vector4(minTileX * 16f, minTileY * 16f, 1f / (desiredW * 16f), 1f / (desiredH * 16f));
            _hasCapturedLightMap = true;
            Interlocked.Increment(ref _revision);
        }

        /// <summary>在世界卸载时复位光照状态并切回纯白回退纹理（不释放 GPU 资源）。</summary>
        public void ResetWorldState()
        {
            // OnWorldUnload 在后台线程执行，严禁在此释放 GPU 纹理
            _hasCapturedLightMap = false;
            _worldBounds = Vector4.Zero;
            Interlocked.Increment(ref _revision);
        }

        /// <summary>在模组卸载时派发主线程安全释放 GPU 纹理并清空缓冲。</summary>
        internal void Unload()
        {
            _hasCapturedLightMap = false;
            _worldBounds = Vector4.Zero;
            Interlocked.Increment(ref _revision);

            Texture2D? lightTex = Interlocked.Exchange(ref _lightTexture, null);
            Texture2D? fallback = Interlocked.Exchange(ref _whiteFallback, null);
            _cpuBuffer = Array.Empty<Color>();

            GpuResourceHelper.DisposeOnMainThread(lightTex);
            GpuResourceHelper.DisposeOnMainThread(fallback);
        }

        private Texture2D? EnsureWhiteFallback(GraphicsDevice? gd)
        {
            Texture2D? fallback = _whiteFallback;
            if (fallback is { IsDisposed: false } && (gd is null || ReferenceEquals(fallback.GraphicsDevice, gd)))
                return fallback;

            if (gd is null || gd.IsDisposed)
                return null;

            if (fallback is not null)
            {
                _whiteFallback = null;
                GpuResourceHelper.DisposeSafe(fallback);
            }

            var created = new Texture2D(gd, 1, 1, false, SurfaceFormat.Color);
            created.SetData(WhitePixelData);
            _whiteFallback = created;
            return created;
        }

        private static void UnbindTextureSlots(GraphicsDevice gd, Texture2D? target)
        {
            if (target is null)
                return;

            TextureCollection textures = gd.Textures;
            for (int i = 0; i < 4; i++)
            {
                if (ReferenceEquals(textures[i], target))
                    textures[i] = null;
            }
        }
    }
}
