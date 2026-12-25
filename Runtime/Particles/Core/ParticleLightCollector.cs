#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Utils;
using Friflo.Engine.ECS;
using Microsoft.Xna.Framework;
using Terraria;

namespace Apotheosis.Runtime.Particles.Core
{
    /// <summary>主线程采集并钳位至世界边界的有效打光物块矩形。</summary>
    internal readonly struct LightTileBounds
    {
        public readonly int MinX, MinY, Width, Height;
        public bool IsValid => Width > 0 && Height > 0;

        public LightTileBounds(int minX, int minY, int width, int height)
        {
            MinX = minX;
            MinY = minY;
            Width = width;
            Height = height;
        }
    }

    internal struct TileLightEntry
    {
        public int TileX, TileY;
        public float R, G, B;
    }

    internal sealed class LightFrameSlot
    {
        public ValueBuffer<TileLightEntry> Entries = new(256, 256);
        public void Clear() => Entries.Clear(clearReferences: false);
    }

    /// <summary>粒子世界光源后台聚合与主线程三缓冲交付器（O(1) 视口裁剪 + 同格逐通道最大值合并）。</summary>
    internal sealed class ParticleLightCollector
    {
        private const float InvTileSize = 1f / 16f;
        private const float MinLightChannelThreshold = 0.001f;

        private static readonly ParticleQuerySlot QueryWithRenderSlot = ParticleQuerySlot.Allocate();
        private static readonly ParticleQuerySlot QueryWithoutRenderSlot = ParticleQuerySlot.Allocate();
        private static readonly ComponentTypes RenderBaseTypes = ComponentTypes.Get<ParticleRenderBase>();

        private readonly ParticleTripleBuffer<LightFrameSlot> _tripleBuffer = new(static () => new LightFrameSlot());

        // 仅工作线程独占的 O(1) 清格标记数组（每帧递增令牌免全表 Clear），非跨线程同步
        private ushort[] _gridCellMarks = Array.Empty<ushort>();
        private int[] _gridCellEntryIndices = Array.Empty<int>();
        private ushort _gridMarkToken;

        /// <summary>工作线程遍历全部世界域存储，按视口裁剪与同格最大值合并并发布最新光源快照。</summary>
        public void PackSnapshot(ParticleStoreSlot globalSlot, ReadOnlySpan<ParticleInstance> activeInstances, in LightTileBounds bounds)
        {
            LightFrameSlot writeSlot = _tripleBuffer.WriteSlot;
            writeSlot.Clear();

            if (PrepareGrid(in bounds, out ushort markToken))
            {
                if (globalSlot.EntityCount > 0)
                {
                    Matrix identity = Matrix.Identity;
                    CollectStore(globalSlot, writeSlot, isLocalSpace: false, in identity, in bounds, markToken);
                }

                for (int i = 0; i < activeInstances.Length; i++)
                {
                    ParticleInstance inst = activeInstances[i];
                    ParticleStoreSlot? slot = inst.StoreSlot;
                    if (slot is null || slot.EntityCount == 0 || inst.UpdateDomain != ParticleUpdateDomain.World)
                        continue;

                    ParticleOriginSnapshot origin = inst.OriginSnapshot;
                    CollectStore(slot, writeSlot, inst.IsLocalSpace, in origin.WorldMatrix, in bounds, markToken);
                }
            }

            _tripleBuffer.PublishWrite();
        }

        /// <summary>世界卸载时清空独占可写槽并立即发布空快照，严禁触碰主线程正在消费的读槽。</summary>
        public void PublishClearedSnapshot() => _tripleBuffer.PublishClearedWrite(static slot => slot.Clear());

        /// <summary>主线程无等待接管最新光源快照并批量提交至原版 <see cref="Lighting.AddLight(int, int, float, float, float)"/>。</summary>
        public void SubmitOnMainThread()
        {
            LightFrameSlot readSlot = _tripleBuffer.AcquireRead(out _);
            ReadOnlySpan<TileLightEntry> entries = readSlot.Entries.AsReadOnlySpan();
            for (int i = 0; i < entries.Length; i++)
            {
                ref readonly TileLightEntry entry = ref entries[i];
                Lighting.AddLight(entry.TileX, entry.TileY, entry.R, entry.G, entry.B);
            }
        }

        /// <summary>在工作线程退出且主线程停止消费后清空全部槽位与辅助网格数组。</summary>
        public void Dispose()
        {
            _gridCellMarks = Array.Empty<ushort>();
            _gridCellEntryIndices = Array.Empty<int>();
            _gridMarkToken = 0;
            _tripleBuffer.ForEachSlot(static slot => slot.Clear());
        }

        private bool PrepareGrid(in LightTileBounds bounds, out ushort markToken)
        {
            markToken = 0;
            if (!bounds.IsValid)
                return false;

            long cellCountLong = (long)bounds.Width * bounds.Height;
            if (cellCountLong <= 0 || cellCountLong > Array.MaxLength)
                return false;

            int cellCount = (int)cellCountLong;
            if (_gridCellMarks.Length < cellCount)
            {
                // 只增不缩：视口首次分配或变大时整体重建干净数组，重置令牌避免旧尺寸残留错位
                _gridCellMarks = new ushort[cellCount];
                _gridCellEntryIndices = new int[cellCount];
                _gridMarkToken = 0;
            }

            ushort nextToken = unchecked((ushort)(_gridMarkToken + 1));
            if (nextToken == 0)
            {
                Array.Clear(_gridCellMarks);
                nextToken = 1;
            }

            _gridMarkToken = nextToken;
            markToken = nextToken;
            return true;
        }

        private void CollectStore(ParticleStoreSlot slot, LightFrameSlot writeSlot, bool isLocalSpace, in Matrix originWorld, in LightTileBounds bounds, ushort markToken)
        {
            var queryWithRender = slot.GetOrCreateQuery(QueryWithRenderSlot, static s => s.Query<ParticleSpatial, ParticleLife, ParticleLight, ParticleRenderBase>());
            foreach (var (spatialChunk, lifeChunk, lightChunk, renderChunk, _) in queryWithRender.Chunks)
            {
                ReadOnlySpan<ParticleSpatial> spatials = spatialChunk.Span;
                ReadOnlySpan<ParticleLife> lives = lifeChunk.Span;
                ReadOnlySpan<ParticleLight> lights = lightChunk.Span;
                ReadOnlySpan<ParticleRenderBase> renders = renderChunk.Span;
                for (int i = 0; i < spatials.Length; i++)
                {
                    if (TryComputeLightRgb(in lights[i], lives[i].NormalizedAge, renders[i].Color, hasRender: true, out float r, out float g, out float b))
                        AccumulateLight(writeSlot, spatials[i].Position, isLocalSpace, in originWorld, in bounds, markToken, r, g, b);
                }
            }

            var queryWithoutRender = slot.GetOrCreateQuery(QueryWithoutRenderSlot, static s => s.Query<ParticleSpatial, ParticleLife, ParticleLight>().WithoutAllComponents(RenderBaseTypes));
            foreach (var (spatialChunk, lifeChunk, lightChunk, _) in queryWithoutRender.Chunks)
            {
                ReadOnlySpan<ParticleSpatial> spatials = spatialChunk.Span;
                ReadOnlySpan<ParticleLife> lives = lifeChunk.Span;
                ReadOnlySpan<ParticleLight> lights = lightChunk.Span;
                for (int i = 0; i < spatials.Length; i++)
                {
                    // 无 ParticleRenderBase 的纯光源粒子仅执行 Fixed 模式；依赖渲染色的模式安全跳过，避免静默偏离配置语义
                    if (lights[i].ColorMode != ParticleLightColorMode.Fixed)
                        continue;

                    if (TryComputeLightRgb(in lights[i], lives[i].NormalizedAge, default, hasRender: false, out float r, out float g, out float b))
                        AccumulateLight(writeSlot, spatials[i].Position, isLocalSpace, in originWorld, in bounds, markToken, r, g, b);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float EvaluateFadeFactor(in ParticleLight light, float normalizedAge)
        {
            if (!light.FadeOverLife)
                return 1f;

            float start = light.FadeStartProgress;
            if (light.FadeEase == EaseType.Bell)
            {
                if (start <= 0f)
                    return MathUtils.EvaluateEase(EaseType.Bell, normalizedAge);
                if (normalizedAge <= start)
                    return 0f;
                return MathUtils.EvaluateEase(EaseType.Bell, (normalizedAge - start) / (1f - start));
            }

            if (normalizedAge <= start)
                return 1f;

            float t = start > 0f ? (normalizedAge - start) / (1f - start) : normalizedAge;
            return 1f - MathUtils.EvaluateEase(light.FadeEase, t);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool TryComputeLightRgb(in ParticleLight light, float normalizedAge, Vector4 renderColor, bool hasRender, out float r, out float g, out float b)
        {
            float scale = light.Intensity * EvaluateFadeFactor(in light, normalizedAge);
            if (!float.IsFinite(scale) || !(scale > 0f))
            {
                r = g = b = 0f;
                return false;
            }

            float rawR = light.Color.X * scale;
            float rawG = light.Color.Y * scale;
            float rawB = light.Color.Z * scale;

            if (hasRender && light.ColorMode != ParticleLightColorMode.Fixed)
            {
                if (light.ColorMode is ParticleLightColorMode.MultiplyAlpha or ParticleLightColorMode.MultiplyRgba)
                {
                    if (!float.IsFinite(renderColor.W) || !(renderColor.W > 0f))
                    {
                        r = g = b = 0f;
                        return false;
                    }

                    rawR *= renderColor.W;
                    rawG *= renderColor.W;
                    rawB *= renderColor.W;
                }

                if (light.ColorMode is ParticleLightColorMode.MultiplyRgb or ParticleLightColorMode.MultiplyRgba)
                {
                    rawR *= renderColor.X;
                    rawG *= renderColor.Y;
                    rawB *= renderColor.Z;
                }
            }

            if (!float.IsFinite(rawR) || !float.IsFinite(rawG) || !float.IsFinite(rawB))
            {
                r = g = b = 0f;
                return false;
            }

            r = rawR > 0f ? rawR : 0f;
            g = rawG > 0f ? rawG : 0f;
            b = rawB > 0f ? rawB : 0f;
            return r > MinLightChannelThreshold || g > MinLightChannelThreshold || b > MinLightChannelThreshold;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AccumulateLight(LightFrameSlot writeSlot, Vector3 position, bool isLocalSpace, in Matrix originWorld, in LightTileBounds bounds, ushort markToken, float r, float g, float b)
        {
            Vector3 worldPos = isLocalSpace ? Vector3.Transform(position, originWorld) : position;
            if (!float.IsFinite(worldPos.X) || !float.IsFinite(worldPos.Y))
                return;

            int tx = (int)MathF.Floor(worldPos.X * InvTileSize);
            int ty = (int)MathF.Floor(worldPos.Y * InvTileSize);
            int localX = tx - bounds.MinX;
            int localY = ty - bounds.MinY;
            if ((uint)localX >= (uint)bounds.Width || (uint)localY >= (uint)bounds.Height)
                return;

            int cellIndex = localY * bounds.Width + localX;
            if (_gridCellMarks[cellIndex] == markToken)
            {
                // 与原版 LightingEngine / LegacyLighting 逐通道取最大值语义完全一致
                ref TileLightEntry existing = ref writeSlot.Entries[_gridCellEntryIndices[cellIndex]];
                existing.R = MathF.Max(existing.R, r);
                existing.G = MathF.Max(existing.G, g);
                existing.B = MathF.Max(existing.B, b);
                return;
            }

            _gridCellMarks[cellIndex] = markToken;
            _gridCellEntryIndices[cellIndex] = writeSlot.Entries.Add(new TileLightEntry { TileX = tx, TileY = ty, R = r, G = g, B = b });
        }
    }
}
