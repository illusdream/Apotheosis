#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Rendering.States;
using Apotheosis.Runtime.Rendering.Targets;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace Apotheosis.Runtime.Rendering.Atlas
{
    /// <summary>与业务解耦的单页运行时动态纹理图集，采用 Shelf（Best-Height-Fit）装箱并在帧前离屏安全阶段增量刷入持久 RT。</summary>
    public sealed class DynamicTextureAtlas : IDisposable
    {
        private struct Shelf
        {
            public int Y;
            public int Height;
            public int CursorX;
        }

        private readonly struct Entry
        {
            public readonly Texture2D Source;
            public readonly Rectangle SourceRect;
            public readonly Rectangle DestRect;

            public Entry(Texture2D source, Rectangle sourceRect, Rectangle destRect)
            {
                Source = source;
                SourceRect = sourceRect;
                DestRect = destRect;
            }
        }

        private readonly object _flushLock = new();
        private readonly string _persistentKey;
        private readonly List<Shelf> _shelves = new();
        // 单列表兼作 CPU 全量重绘登记表（设备丢失重建时从 0 重绘）与增量写入队列（从 _pendingStartIndex 起）
        private readonly List<Entry> _entries = new();

        private volatile PersistentRenderTarget? _persistentTarget;
        private int _pendingStartIndex;
        private int _nextShelfY;
        private bool _needsClear;
        private int _lastRtVersion = -1;
        private volatile bool _disposed;

        /// <summary>创建指定固定像素尺寸的单页动态纹理图集。</summary>
        public DynamicTextureAtlas(string persistentKey, int width, int height, int padding = 1, SurfaceFormat format = SurfaceFormat.Color)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(persistentKey);
            if (width <= 0)
                throw new ArgumentOutOfRangeException(nameof(width), "图集宽度必须大于 0。");
            if (height <= 0)
                throw new ArgumentOutOfRangeException(nameof(height), "图集高度必须大于 0。");
            if (padding < 0)
                throw new ArgumentOutOfRangeException(nameof(padding), "图集边距不能为负数。");
            if ((long)width <= (long)padding * 2)
                throw new ArgumentOutOfRangeException(nameof(width), "图集宽度必须大于 2 倍边距。");
            if ((long)height <= (long)padding * 2)
                throw new ArgumentOutOfRangeException(nameof(height), "图集高度必须大于 2 倍边距。");

            _persistentKey = persistentKey;
            Width = width;
            Height = height;
            Padding = padding;
            _nextShelfY = padding;

            if (!Main.dedServ)
            {
                RenderTargetDescriptor descriptor = RenderTargetDescriptor.Fixed(width, height, format, DepthFormat.None, 0, false, RenderTargetUsage.PreserveContents);
                _persistentTarget = RenderManager.Targets.AcquirePersistent(persistentKey, in descriptor, RenderTiming.PreDrawOffscreen);
                RenderManager.OnPreDrawOffscreen += Flush;
            }
        }

        /// <summary>图集宽度（像素）。</summary>
        public int Width { get; }

        /// <summary>图集高度（像素）。</summary>
        public int Height { get; }

        /// <summary>子图四边外围隔离边距（像素）。</summary>
        public int Padding { get; }

        /// <summary>已登记入图集的子区域数量。</summary>
        public int EntryCount => _entries.Count;

        /// <summary>图集是否已释放。</summary>
        public bool IsDisposed => _disposed;

        /// <summary>底层持久渲染目标（服务端或已释放时为 <c>null</c>），可直接绑定到材质并自动跟随设备/分辨率重建。</summary>
        public PersistentRenderTarget? Target => _persistentTarget;

        /// <summary>底层持久化图集纹理（首次有条目入库并完成 <see cref="Flush"/> 后非空）。</summary>
        public RenderTarget2D? Texture { get; private set; }

        /// <summary>底层纹理版本号（仅在底层 <see cref="RenderTarget2D"/> 首次创建或设备丢失重建时递增）。</summary>
        public int Version { get; private set; }

        /// <summary>将整张源纹理装入图集并立即返回归一化 <see cref="AtlasRegion"/>。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryAdd(Texture2D source, out AtlasRegion region)
        {
            if (source is null || source.IsDisposed)
            {
                region = default;
                return false;
            }

            return TryAdd(source, source.Bounds, out region);
        }

        /// <summary>将源纹理的指定子矩形装入图集并立即返回归一化 <see cref="AtlasRegion"/>。</summary>
        public bool TryAdd(Texture2D source, Rectangle sourceRect, out AtlasRegion region)
        {
            if (_disposed || source is null || source.IsDisposed || sourceRect.Width <= 0 || sourceRect.Height <= 0 ||
                sourceRect.X < 0 || sourceRect.Y < 0 || sourceRect.Right > source.Width || sourceRect.Bottom > source.Height)
            {
                region = default;
                return false;
            }

            // 每张小图起止均预留 Padding，确保上下左右四边外围至少有 Padding 像素纯透明隔离带
            if ((long)sourceRect.Width + Padding * 2L > Width || (long)sourceRect.Height + Padding * 2L > Height)
            {
                region = default;
                return false;
            }

            int allocW = sourceRect.Width + Padding;
            int allocH = sourceRect.Height + Padding;

            int bestIndex = -1;
            int bestWaste = int.MaxValue;
            for (int i = 0; i < _shelves.Count; i++)
            {
                Shelf shelf = _shelves[i];
                if (shelf.CursorX + allocW <= Width && allocH <= shelf.Height)
                {
                    int waste = shelf.Height - allocH;
                    if (waste < bestWaste)
                    {
                        bestWaste = waste;
                        bestIndex = i;
                        if (waste == 0)
                            break;
                    }
                }
            }

            int destX;
            int destY;
            if (bestIndex >= 0 && _shelves[bestIndex].Height <= (long)allocH * 2)
            {
                Shelf shelf = _shelves[bestIndex];
                destX = shelf.CursorX;
                destY = shelf.Y;
                shelf.CursorX += allocW;
                _shelves[bestIndex] = shelf;
            }
            else if (_nextShelfY + allocH <= Height)
            {
                destX = Padding;
                destY = _nextShelfY;
                _shelves.Add(new Shelf { Y = destY, Height = allocH, CursorX = Padding + allocW });
                _nextShelfY += allocH;
            }
            else if (bestIndex >= 0)
            {
                Shelf shelf = _shelves[bestIndex];
                destX = shelf.CursorX;
                destY = shelf.Y;
                shelf.CursorX += allocW;
                _shelves[bestIndex] = shelf;
            }
            else
            {
                region = default;
                return false;
            }

            var destRect = new Rectangle(destX, destY, sourceRect.Width, sourceRect.Height);
            _entries.Add(new Entry(source, sourceRect, destRect));
            region = AtlasRegion.FromPixels(Width, Height, destRect);
            return true;
        }

        /// <summary>清空已登记的图集布局并在下次 <see cref="Flush"/> 时清屏重置。</summary>
        public void Clear()
        {
            if (_disposed)
                return;

            _shelves.Clear();
            _entries.Clear();
            _nextShelfY = Padding;
            _pendingStartIndex = 0;
            _needsClear = true;
        }

        /// <summary>将待写入条目增量刷入底层持久 <see cref="RenderTarget2D"/>，或在 RT 重建/失效时全量重绘。</summary>
        public void Flush(GraphicsDevice gd)
        {
            if (_disposed || gd is null || gd.IsDisposed)
                return;

            // 与后台 ModSystem.Unload 触发的 Dispose 串行化，避免主线程离屏绘制中途状态被清空
            lock (_flushLock)
            {
                PersistentRenderTarget? persistent = _persistentTarget;
                if (_disposed || persistent is null)
                    return;

                RenderTarget2D? current = persistent.CurrentTexture;
                // 懒分配：尚未创建底层 RT 且无待写入条目时不占用 GPU 显存
                if (_entries.Count == 0 && Texture is null && current is null)
                {
                    _needsClear = false;
                    return;
                }

                // 零开销快路径：RT 完好、无需全量重绘且无新增条目时跳过全部 GPU 状态切换与绘制
                if (current is not null && !current.IsDisposed && !current.IsContentLost && ReferenceEquals(current.GraphicsDevice, gd) &&
                    ReferenceEquals(Texture, current) && persistent.Version == _lastRtVersion && !persistent.NeedsRedraw && !_needsClear && _pendingStartIndex >= _entries.Count)
                    return;

                RenderTarget2D? rt = persistent.Resolve(gd);
                if (rt is null)
                    return;

                bool textureChanged = !ReferenceEquals(Texture, rt) || persistent.Version != _lastRtVersion;
                // 无条件消费重绘标记，避免 textureChanged 短路后残留 _needsRedraw 导致次帧多做一次全量重绘
                bool consumedRedraw = persistent.ConsumeNeedsRedraw();
                bool needsFullRedraw = textureChanged || consumedRedraw || _needsClear;
                if (!needsFullRedraw && _pendingStartIndex >= _entries.Count)
                    return;

                UnbindTextureSlots(gd, rt);

                using (RenderStateScope.Capture(gd))
                using (RenderManager.Targets.Push(gd, rt))
                {
                    // RenderTargetModule.Push 仅切绑 RT 未显式重置 Viewport，此处明确设满确保 1:1 像素对齐
                    gd.Viewport = new Viewport(0, 0, rt.Width, rt.Height);

                    int startIdx;
                    if (needsFullRedraw)
                    {
                        gd.Clear(Color.Transparent);
                        startIdx = 0;
                    }
                    else
                    {
                        startIdx = _pendingStartIndex;
                    }

                    if (startIdx < _entries.Count)
                    {
                        Main.spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone, null, Matrix.Identity);
                        for (int i = startIdx; i < _entries.Count; i++)
                        {
                            Entry entry = _entries[i];
                            if (!entry.Source.IsDisposed)
                                Main.spriteBatch.Draw(entry.Source, entry.DestRect, entry.SourceRect, Color.White);
                        }
                        Main.spriteBatch.End();
                    }
                }

                _pendingStartIndex = _entries.Count;
                _needsClear = false;

                if (textureChanged)
                {
                    Texture = rt;
                    _lastRtVersion = persistent.Version;
                    Version++;
                }
            }
        }

        /// <summary>退订离屏刷新事件并释放底层持久化 <see cref="RenderTarget2D"/>。</summary>
        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            if (!Main.dedServ)
                RenderManager.OnPreDrawOffscreen -= Flush;

            PersistentRenderTarget? persistent;
            lock (_flushLock)
            {
                persistent = _persistentTarget;
                _persistentTarget = null;
                Texture = null;
                _shelves.Clear();
                _entries.Clear();
                _pendingStartIndex = 0;
                _nextShelfY = Padding;
                _needsClear = false;
            }

            if (persistent is not null && !RenderManager.Targets.ReleasePersistent(_persistentKey))
                persistent.Dispose();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void UnbindTextureSlots(GraphicsDevice gd, RenderTarget2D target)
        {
            // 绑定为 RTV 前解绑可能残留的前 4 个 SRV 采样槽，避免 FNA/D3D11 读写冲突
            TextureCollection textures = gd.Textures;
            for (int i = 0; i < 4; i++)
            {
                if (ReferenceEquals(textures[i], target))
                    textures[i] = null;
            }
        }
    }
}
