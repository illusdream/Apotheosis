#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.States;
using Apotheosis.Runtime.Rendering.Targets;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace Apotheosis.Runtime.Rendering.Commands
{
    /// <summary>渲染命令提交与合批调度模块。</summary>
    public sealed class RenderCommandModule
    {
        private const int InitialCommandCapacity = 256;
        private const int InitialBatchCapacity = 64;
        private const int InitialVertexCapacity = 1024;
        private const int InitialIndexCapacity = 4096;
        private const int InitialInstanceCapacity = 256;
        private const int MaxIdleSpriteSlots = 512;

        private sealed class CommandBucket
        {
            public readonly object Lock = new();
            public ValueBuffer<RenderCommand> Commands = new(InitialCommandCapacity, InitialCommandCapacity);
        }

        private struct SpriteBucketSlot
        {
            public ulong BucketKey;
            public MeshHandle MeshHandle;
            public DynamicMesh Mesh;
        }

        private sealed class SpriteTimingBucket
        {
            public readonly Dictionary<ulong, int> ActiveMap = new();
            public readonly List<SpriteBucketSlot> ActiveSlots = new();
        }

        private readonly CommandBucket[] _buckets;

        // 按 TargetId 索引的无锁 O(1) 手动待刷计数（每条 Manual 命令或新建精灵槽 +1，Flush/FlushTarget/EndFrame 锁内按提取条数扣减，Unload 清零）
        private readonly int[] _manualPendingCount = new int[256];

        // 按 RenderTiming 独立分桶的 2D 精灵复用池：Flush 时原子摘取当前批，彻底消除工作线程读写竞态与同帧漏绘
        private readonly object _spriteLock = new();
        private readonly SpriteTimingBucket[] _spriteBuckets;
        private readonly BoundedObjectPool<SpriteBucketSlot> _idleSpriteSlots = new(32, MaxIdleSpriteSlots);
        private readonly List<SpriteBucketSlot> _flushingSpriteSlots = new();

        // 按 Type 键名的合批器注册表与扁平只读快照（热路径遍历 0 GC）
        private readonly object _batcherLock = new();
        private readonly Dictionary<Type, IRenderBatcher> _batchersByType = new();
        private IRenderBatcher[] _batcherSnapshot = Array.Empty<IRenderBatcher>();

        // 主线程 Flush 专用 CPU 聚拢缓冲（按峰值常驻复用，稳态 0 GC）
        private ValueBuffer<RenderCommand> _sortScratch = new(InitialCommandCapacity, InitialCommandCapacity);
        private ValueBuffer<DrawBatch> _batches = new(InitialBatchCapacity, InitialBatchCapacity);
        private ValueBuffer<UnifiedVertex> _uploadVerts = new(InitialVertexCapacity, InitialVertexCapacity);
        private ValueBuffer<int> _uploadIndices = new(InitialIndexCapacity, InitialIndexCapacity);
        private ValueBuffer<InstanceData> _uploadInstances = new(InitialInstanceCapacity, InitialInstanceCapacity);

        // 主线程共享 GPU 动态缓冲
        private readonly DynamicGpuVertexBuffer<UnifiedVertex> _gpuVertexBuffer = new(UnifiedVertex.Declaration, InitialVertexCapacity);
        private readonly DynamicGpuIndexBuffer<int> _gpuIndexBuffer = new(IndexElementSize.ThirtyTwoBits, InitialIndexCapacity);
        private readonly DynamicGpuVertexBuffer<InstanceData> _gpuInstanceBuffer = new(InstanceData.Declaration, InitialInstanceCapacity);
        private readonly VertexBufferBinding[] _instancedBindings = new VertexBufferBinding[2];

        // 双缓冲统计：_currentStats 记录本帧累计，EndFrame 时翻转到 _lastFrameStats 供 ImGui 稳定显示
        private readonly RenderTimingStats[] _currentStats = new RenderTimingStats[RenderTimingConstants.Count];
        private readonly RenderTimingStats[] _lastFrameStats = new RenderTimingStats[RenderTimingConstants.Count];

        public RenderCommandModule()
        {
            _buckets = new CommandBucket[RenderTimingConstants.Count];
            _spriteBuckets = new SpriteTimingBucket[RenderTimingConstants.Count];
            for (int i = 0; i < RenderTimingConstants.Count; i++)
            {
                _buckets[i] = new CommandBucket();
                _spriteBuckets[i] = new SpriteTimingBucket();
            }
        }

        /// <summary>获取上一完整帧指定 <see cref="RenderTiming"/> 的渲染统计快照。</summary>
        public RenderTimingStats GetLastFrameStats(RenderTiming timing) => _lastFrameStats[(int)timing];

        /// <summary>查询指定手动目标在当前帧是否仍有待刷出的命令或精灵批次。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasPendingManualCommands(RenderTargetHandle target)
        {
            if (Volatile.Read(ref _manualPendingCount[target.Id]) > 0)
                return true;

            // 主线程未见待刷计数时按需补交 Manual 批处理器，防止 OnPreDraw 之后写入的批次被漏检
            if (Main.dedServ || RenderManager.IsUnloading || !RenderManager.Shaders.IsOnMainThread)
                return false;

            SubmitBatchers(RenderTiming.Manual);
            return Volatile.Read(ref _manualPendingCount[target.Id]) > 0;
        }

        /// <summary>获取上一完整帧所有阶段汇总后的总计统计。</summary>
        public RenderTimingStats GetLastFrameTotalStats()
        {
            int cmd = 0, dc = 0, merged = 0, verts = 0, prims = 0, inst = 0;
            for (int i = 0; i < _lastFrameStats.Length; i++)
            {
                ref readonly RenderTimingStats s = ref _lastFrameStats[i];
                cmd += s.CommandsSubmitted;
                dc += s.DrawCallsIssued;
                merged += s.BatchesMerged;
                verts += s.DynamicVertices;
                prims += s.PrimitivesDrawn;
                inst += s.InstancesDrawn;
            }

            return new RenderTimingStats(cmd, dc, merged, verts, prims, inst);
        }

        /// <summary>按类型注册或覆盖渲染合批器。</summary>
        public void RegisterBatcher<T>(T batcher) where T : class, IRenderBatcher
        {
            ArgumentNullException.ThrowIfNull(batcher);
            lock (_batcherLock)
            {
                _batchersByType[typeof(T)] = batcher;
                Volatile.Write(ref _batcherSnapshot, BuildBatcherSnapshotLocked());
            }
        }

        /// <summary>按类型注销已注册的渲染合批器。</summary>
        public bool UnregisterBatcher<T>() where T : class, IRenderBatcher
        {
            lock (_batcherLock)
            {
                if (!_batchersByType.Remove(typeof(T)))
                    return false;

                Volatile.Write(ref _batcherSnapshot, BuildBatcherSnapshotLocked());
                return true;
            }
        }

        /// <summary>按类型尝试获取已注册的渲染合批器。</summary>
        public bool TryGetBatcher<T>([NotNullWhen(true)] out T? batcher) where T : class, IRenderBatcher
        {
            lock (_batcherLock)
            {
                if (_batchersByType.TryGetValue(typeof(T), out IRenderBatcher? raw) && raw is T typed)
                {
                    batcher = typed;
                    return true;
                }
            }

            batcher = null;
            return false;
        }

        internal void SubmitBatchers(RenderTiming timing)
        {
            IRenderBatcher[] batchers = Volatile.Read(ref _batcherSnapshot);
            for (int i = 0; i < batchers.Length; i++)
                batchers[i].Submit(timing, this);
        }

        /// <summary>提交一条渲染命令。</summary>
        public void Submit(RenderTargetHandle target, MaterialHandle material, MeshHandle mesh, byte subLayer = 0, short sortOrder = 0)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !material.IsValid || !mesh.IsValid)
                return;

            if (!RenderManager.Targets.TryGetTiming(target, out RenderTiming timing))
                return;

            RenderCommand cmd = RenderCommand.Pack(target, subLayer, sortOrder, material, mesh);
            EnqueueCommand(timing, cmd);
        }

        /// <summary>向内置渲染目标提交一条渲染命令。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Submit(BuiltInRenderTarget target, MaterialHandle material, MeshHandle mesh, byte subLayer = 0, short sortOrder = 0)
        {
            Submit(new RenderTargetHandle((byte)target), material, mesh, subLayer, sortOrder);
        }

        /// <summary>提交一个 2D 精灵四边形（自动按贴图与状态复用材质并合批）。</summary>
        public void DrawSprite(RenderTargetHandle target, Texture2D texture, Vector2 worldPosition, Color color,
            Rectangle? sourceRect = null, float rotation = 0f, Vector2 origin = default, Vector2? scale = null,
            BlendState? blendState = null, SamplerState? samplerState = null,
            byte subLayer = 0, short sortOrder = 0, Vector4 custom = default, float depthZ = 0f)
        {
            if (Main.dedServ || RenderManager.IsUnloading || texture is null || texture.IsDisposed)
                return;

            MaterialHandle material = RenderManager.Materials.GetOrCreateSpriteMaterial(texture, blendState, samplerState);
            DrawSpriteWithMaterial(target, material, texture, worldPosition, color, sourceRect, rotation, origin, scale, subLayer, sortOrder, custom, depthZ);
        }

        /// <summary>使用指定材质提交一个 2D 精灵四边形。</summary>
        public void DrawSpriteWithMaterial(RenderTargetHandle target, MaterialHandle material, Texture2D? referenceTextureForSize,
            Vector2 worldPosition, Color color, Rectangle? sourceRect = null, float rotation = 0f, Vector2 origin = default,
            Vector2? scale = null, byte subLayer = 0, short sortOrder = 0, Vector4 custom = default, float depthZ = 0f)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !material.IsValid)
                return;

            if (!RenderManager.Targets.TryGetTiming(target, out RenderTiming timing))
                return;

            Vector2 sc = scale ?? Vector2.One;
            float baseW;
            float baseH;
            Vector4 uvRect;

            if (sourceRect.HasValue)
            {
                Rectangle r = sourceRect.Value;
                baseW = r.Width;
                baseH = r.Height;
                if (referenceTextureForSize is not null && referenceTextureForSize.Width > 0 && referenceTextureForSize.Height > 0)
                {
                    float invW = 1f / referenceTextureForSize.Width;
                    float invH = 1f / referenceTextureForSize.Height;
                    uvRect = new Vector4(r.X * invW, r.Y * invH, r.Width * invW, r.Height * invH);
                }
                else
                {
                    uvRect = InstanceData.FullUvRect;
                }
            }
            else if (referenceTextureForSize is not null)
            {
                baseW = referenceTextureForSize.Width;
                baseH = referenceTextureForSize.Height;
                uvRect = InstanceData.FullUvRect;
            }
            else
            {
                baseW = 1f;
                baseH = 1f;
                uvRect = InstanceData.FullUvRect;
            }

            Vector2 size = new(baseW * sc.X, baseH * sc.Y);
            Vector2 scaledOrigin = new(origin.X * sc.X, origin.Y * sc.Y);
            ulong bucketKey = RenderCommand.PackSpriteBucketKey(target, subLayer, sortOrder, material);

            lock (_spriteLock)
            {
                if (RenderManager.IsUnloading)
                    return;

                SpriteTimingBucket timingBucket = _spriteBuckets[(int)timing];
                if (!timingBucket.ActiveMap.TryGetValue(bucketKey, out int listIndex))
                {
                    SpriteBucketSlot slot = AcquireIdleSpriteSlotLocked(bucketKey);
                    listIndex = timingBucket.ActiveSlots.Count;
                    timingBucket.ActiveSlots.Add(slot);
                    timingBucket.ActiveMap[bucketKey] = listIndex;
                    if (timing == RenderTiming.Manual)
                        Interlocked.Increment(ref _manualPendingCount[target.Id]);
                }

                timingBucket.ActiveSlots[listIndex].Mesh.AddSpriteQuad(
                    worldPosition,
                    size,
                    color,
                    rotation,
                    scaledOrigin,
                    uvRect,
                    custom,
                    depthZ);
            }
        }

        /// <summary>翻转帧统计并清理未消费命令桶与残留精灵槽。</summary>
        internal void EndFrame()
        {
            for (int i = 0; i < _currentStats.Length; i++)
            {
                _lastFrameStats[i] = _currentStats[i];
                _currentStats[i] = default;
            }

            for (int i = 0; i < _buckets.Length; i++)
            {
                CommandBucket bucket = _buckets[i];
                bool isManual = i == (int)RenderTiming.Manual;
                lock (bucket.Lock)
                {
                    if (isManual && bucket.Commands.Count > 0)
                    {
                        ReadOnlySpan<RenderCommand> cmds = bucket.Commands.AsReadOnlySpan();
                        for (int j = 0; j < cmds.Length; j++)
                            Interlocked.Decrement(ref _manualPendingCount[cmds[j].Target.Id]);
                    }

                    bucket.Commands.Clear(clearReferences: false);
                }
            }

            lock (_spriteLock)
            {
                for (int i = 0; i < _spriteBuckets.Length; i++)
                {
                    SpriteTimingBucket sb = _spriteBuckets[i];
                    if (sb.ActiveSlots.Count == 0)
                        continue;

                    bool isManual = i == (int)RenderTiming.Manual;
                    for (int j = 0; j < sb.ActiveSlots.Count; j++)
                    {
                        SpriteBucketSlot slot = sb.ActiveSlots[j];
                        if (isManual)
                            Interlocked.Decrement(ref _manualPendingCount[new RenderCommand(slot.BucketKey).Target.Id]);

                        slot.Mesh.Clear();
                        slot.BucketKey = 0;
                        if (!_idleSpriteSlots.Return(in slot))
                            RenderManager.Meshes.UnregisterProtected(slot.MeshHandle);
                    }

                    sb.ActiveSlots.Clear();
                    sb.ActiveMap.Clear();
                }
            }

            ClearBatchers();
        }

        /// <summary>在主线程执行指定时机的命令排序、合批上传与绘制。</summary>
        internal void Flush(RenderTiming timing)
        {
            if (Main.dedServ || RenderManager.IsUnloading)
                return;

            RenderManager.Shaders.AssertMainThread("RenderCommandModule.Flush");
            SubmitBatchers(timing);

            bool isManual = timing == RenderTiming.Manual;

            // 1. 原子摘取普通命令桶
            CommandBucket bucket = _buckets[(int)timing];
            _sortScratch.Clear(clearReferences: false);
            lock (bucket.Lock)
            {
                if (bucket.Commands.Count > 0)
                {
                    ReadOnlySpan<RenderCommand> cmds = bucket.Commands.AsReadOnlySpan();
                    if (isManual)
                    {
                        for (int i = 0; i < cmds.Length; i++)
                            Interlocked.Decrement(ref _manualPendingCount[cmds[i].Target.Id]);
                    }

                    _sortScratch.AddRange(cmds);
                    bucket.Commands.Clear(clearReferences: false);
                }
            }

            // 2. 原子摘取本 timing 的 2D 精灵复用槽（后续工作线程写新槽位与本 Flush 彻底隔离，零竞态）
            _flushingSpriteSlots.Clear();
            lock (_spriteLock)
            {
                SpriteTimingBucket sb = _spriteBuckets[(int)timing];
                if (sb.ActiveSlots.Count > 0)
                {
                    if (isManual)
                    {
                        for (int i = 0; i < sb.ActiveSlots.Count; i++)
                            Interlocked.Decrement(ref _manualPendingCount[new RenderCommand(sb.ActiveSlots[i].BucketKey).Target.Id]);
                    }

                    _flushingSpriteSlots.AddRange(sb.ActiveSlots);
                    sb.ActiveSlots.Clear();
                    sb.ActiveMap.Clear();
                }
            }

            if (_sortScratch.Count == 0 && _flushingSpriteSlots.Count == 0)
                return;

            ExecuteExtracted(timing);
        }

        /// <summary>在主线程按目标粒度刷出 <see cref="RenderTiming.Manual"/> 桶中指定目标的待渲染命令与精灵批次。</summary>
        internal void FlushTarget(RenderTargetHandle target)
        {
            if (Main.dedServ || RenderManager.IsUnloading
                || !RenderManager.Targets.TryGetTiming(target, out RenderTiming timing)
                || timing != RenderTiming.Manual)
                return;

            RenderManager.Shaders.AssertMainThread("RenderCommandModule.FlushTarget");
            SubmitBatchers(RenderTiming.Manual);

            if (Volatile.Read(ref _manualPendingCount[target.Id]) <= 0)
                return;

            // 1. 从 Manual 命令桶按目标原地压缩提取（0 GC，保留其余目标的待刷命令）
            _sortScratch.Clear(clearReferences: false);
            int extractedCmds = 0;
            CommandBucket bucket = _buckets[(int)RenderTiming.Manual];
            lock (bucket.Lock)
            {
                Span<RenderCommand> cmds = bucket.Commands.AsSpan();
                int keep = 0;
                for (int i = 0; i < cmds.Length; i++)
                {
                    RenderCommand cmd = cmds[i];
                    if (cmd.Target == target)
                    {
                        _sortScratch.Add(in cmd);
                        extractedCmds++;
                    }
                    else
                    {
                        if (keep != i)
                            cmds[keep] = cmd;
                        keep++;
                    }
                }

                if (extractedCmds > 0)
                    bucket.Commands.SetCount(keep, clearReferences: false);
            }

            // 2. 从 Manual 精灵桶按目标 swap-remove 提取，并同步维护 ActiveMap 下标（0 GC）
            _flushingSpriteSlots.Clear();
            int extractedSpriteSlots = 0;
            lock (_spriteLock)
            {
                SpriteTimingBucket sb = _spriteBuckets[(int)RenderTiming.Manual];
                List<SpriteBucketSlot> slots = sb.ActiveSlots;
                int i = 0;
                while (i < slots.Count)
                {
                    SpriteBucketSlot slot = slots[i];
                    if (new RenderCommand(slot.BucketKey).Target == target)
                    {
                        _flushingSpriteSlots.Add(slot);
                        sb.ActiveMap.Remove(slot.BucketKey);

                        int lastIndex = slots.Count - 1;
                        if (i != lastIndex)
                        {
                            SpriteBucketSlot moved = slots[lastIndex];
                            slots[i] = moved;
                            sb.ActiveMap[moved.BucketKey] = i;
                        }

                        slots.RemoveAt(lastIndex);
                        extractedSpriteSlots++;
                    }
                    else
                    {
                        i++;
                    }
                }
            }

            int totalExtracted = extractedCmds + extractedSpriteSlots;
            if (totalExtracted > 0)
                Interlocked.Add(ref _manualPendingCount[target.Id], -totalExtracted);

            if (totalExtracted == 0)
                return;

            ExecuteExtracted(RenderTiming.Manual);
        }

        private void ExecuteExtracted(RenderTiming timing)
        {
            try
            {
                int spriteSlotCount = _flushingSpriteSlots.Count;
                if (spriteSlotCount > 0)
                {
                    Span<RenderCommand> dst = _sortScratch.AllocateSpan(spriteSlotCount);
                    for (int i = 0; i < spriteSlotCount; i++)
                    {
                        SpriteBucketSlot slot = _flushingSpriteSlots[i];
                        dst[i] = new RenderCommand(slot.BucketKey | slot.MeshHandle.Id);
                    }
                }

                int count = _sortScratch.Count;
                if (count == 0)
                    return;

                GraphicsDevice? gd = Main.graphics?.GraphicsDevice;
                if (gd is null || gd.IsDisposed)
                    return;

                // Pass 1: 原地排序 8B RenderCommand（纯 ulong[]，L2 Cache 友好）
                if (count > 1)
                    Array.Sort(_sortScratch.RawArray, 0, count);

                // Pass 2: CPU 聚拢与合批
                _batches.Clear(clearReferences: true);
                _uploadVerts.Clear(clearReferences: false);
                _uploadIndices.Clear(clearReferences: false);
                _uploadInstances.Clear(clearReferences: false);
                int mergedCount = 0;

                GatherAndBatchCommands(gd, count, ref mergedCount);

                if (_batches.Count == 0)
                    return;

                // Pass 3: 单次上传动态 GPU Buffer + 保护原版管线状态顺序执行全部 DrawBatch
                UploadDynamicBuffers(gd);

                int drawCalls = 0;
                int primitivesDrawn = 0;
                int instancesDrawn = 0;

                using (RenderStateScope.Capture(gd))
                {
                    ExecuteBatches(gd, ref drawCalls, ref primitivesDrawn, ref instancesDrawn);
                }

                // 累加统计（支持 RenderTiming.Manual 单帧多次 FlushTarget 汇总）
                ref RenderTimingStats cur = ref _currentStats[(int)timing];
                cur = new RenderTimingStats(
                    cur.CommandsSubmitted + count,
                    cur.DrawCallsIssued + drawCalls,
                    cur.BatchesMerged + mergedCount,
                    cur.DynamicVertices + _uploadVerts.Count,
                    cur.PrimitivesDrawn + primitivesDrawn,
                    cur.InstancesDrawn + instancesDrawn);
            }
            finally
            {
                // 无论成功或提前返回，均将摘取的 2D 精灵槽清空并归还空闲池（0 GC）
                if (_flushingSpriteSlots.Count > 0)
                {
                    lock (_spriteLock)
                    {
                        for (int i = 0; i < _flushingSpriteSlots.Count; i++)
                        {
                            SpriteBucketSlot slot = _flushingSpriteSlots[i];
                            slot.Mesh.Clear();
                            slot.BucketKey = 0;
                            if (!RenderManager.IsUnloading && !_idleSpriteSlots.Return(in slot))
                                RenderManager.Meshes.UnregisterProtected(slot.MeshHandle);
                        }
                    }

                    _flushingSpriteSlots.Clear();
                }

                _sortScratch.Clear(clearReferences: false);
            }
        }

        internal void Unload()
        {
            for (int i = 0; i < _buckets.Length; i++)
            {
                CommandBucket bucket = _buckets[i];
                lock (bucket.Lock)
                {
                    bucket.Commands.Clear(clearReferences: false);
                }
            }

            lock (_spriteLock)
            {
                for (int i = 0; i < _spriteBuckets.Length; i++)
                {
                    _spriteBuckets[i].ActiveSlots.Clear();
                    _spriteBuckets[i].ActiveMap.Clear();
                }

                _idleSpriteSlots.Clear();
                _flushingSpriteSlots.Clear();
            }

            ClearBatchers();
            lock (_batcherLock)
            {
                _batchersByType.Clear();
                Volatile.Write(ref _batcherSnapshot, Array.Empty<IRenderBatcher>());
            }

            _sortScratch.Clear(clearReferences: false);
            _batches.Clear(clearReferences: true);
            _uploadVerts.Clear(clearReferences: false);
            _uploadIndices.Clear(clearReferences: false);
            _uploadInstances.Clear(clearReferences: false);
            Array.Clear(_manualPendingCount, 0, _manualPendingCount.Length);
            Array.Clear(_currentStats, 0, _currentStats.Length);
            Array.Clear(_lastFrameStats, 0, _lastFrameStats.Length);

            _gpuVertexBuffer.DisposeOnMainThread();
            _gpuIndexBuffer.DisposeOnMainThread();
            _gpuInstanceBuffer.DisposeOnMainThread();
        }

        // ==================== Pass 2: Gather & Batch ====================

        private void GatherAndBatchCommands(GraphicsDevice gd, int commandCount, ref int mergedCount)
        {
            MeshModule meshes = RenderManager.Meshes;
            MaterialModule materials = RenderManager.Materials;

            for (int i = 0; i < commandCount; i++)
            {
                RenderCommand cmd = _sortScratch[i];
                if (!meshes.TryGet(cmd.Mesh, out IMesh? mesh))
                    continue;

                if (!materials.TryGet(cmd.Material, out _))
                    continue;

                mesh.PrepareForDraw();
                if (mesh.IsEmpty)
                    continue;

                // 分支 A：硬件实例化网格（单组或多组 LOD/魔法阵元件）
                if (mesh is IInstancedMesh instanced)
                {
                    int groupCount = instanced.GroupCount;
                    for (int g = 0; g < groupCount; g++)
                    {
                        MeshHandle baseHandle = instanced.GetGroupBaseMesh(g);
                        ReadOnlySpan<InstanceData> instSpan = instanced.GetGroupInstances(g);
                        if (instSpan.IsEmpty || !baseHandle.IsValid)
                            continue;

                        if (!meshes.TryGet(baseHandle, out IMesh? baseObj) || baseObj is not StaticMesh baseStatic)
                            continue;

                        int basePrimCount = CalculatePrimitiveCount(baseStatic.PrimitiveType, baseStatic.IndexCount);
                        if (basePrimCount <= 0 || !baseStatic.EnsureGpuReady(gd))
                            continue;

                        int instOffset = _uploadInstances.AddRange(instSpan);

                        if (_batches.Count > 0)
                        {
                            ref DrawBatch prev = ref _batches[_batches.Count - 1];
                            if (prev.Kind == DrawBatchKind.Instanced
                                && prev.BatchKey == cmd.BatchKey
                                && prev.BaseMeshHandle == baseHandle
                                && prev.InstanceOffset + prev.InstanceCount == instOffset)
                            {
                                prev.InstanceCount += instSpan.Length;
                                mergedCount++;
                                continue;
                            }
                        }

                        ref DrawBatch batch = ref _batches.AddRef();
                        batch.Kind = DrawBatchKind.Instanced;
                        batch.Target = cmd.Target;
                        batch.Material = cmd.Material;
                        batch.PrimitiveType = baseStatic.PrimitiveType;
                        batch.BatchKey = cmd.BatchKey;
                        batch.StaticMesh = baseStatic;
                        batch.BaseMeshHandle = baseHandle;
                        batch.PrimitiveCount = basePrimCount;
                        batch.InstanceOffset = instOffset;
                        batch.InstanceCount = instSpan.Length;
                        batch.HasWorldMatrix = false;
                    }

                    continue;
                }

                // 分支 B：常驻静态 GPU 网格（零每帧拷贝）
                if (mesh.IsStatic && mesh is IStaticGpuMesh staticMesh)
                {
                    int primCount = CalculatePrimitiveCount(staticMesh.PrimitiveType, staticMesh.IndexCount);
                    if (primCount <= 0 || !staticMesh.EnsureGpuReady(gd))
                        continue;

                    ref DrawBatch batch = ref _batches.AddRef();
                    batch.Kind = DrawBatchKind.StaticIndexed;
                    batch.Target = cmd.Target;
                    batch.Material = cmd.Material;
                    batch.PrimitiveType = staticMesh.PrimitiveType;
                    batch.BatchKey = cmd.BatchKey;
                    batch.StaticMesh = staticMesh;
                    batch.BaseMeshHandle = cmd.Mesh;
                    batch.PrimitiveCount = primCount;
                    batch.HasWorldMatrix = staticMesh.TryGetWorldMatrix(out batch.WorldMatrix);
                    continue;
                }

                // 分支 C：动态网格（Trail / DynamicMesh / 2D 精灵批 / 自定义 IMesh）
                ReadOnlySpan<UnifiedVertex> verts = mesh.GetVertices();
                ReadOnlySpan<int> indices = mesh.GetIndices();
                if (verts.IsEmpty || indices.IsEmpty)
                    continue;

                PrimitiveType primType = mesh.PrimitiveType;
                int dynPrimCount = CalculatePrimitiveCount(primType, indices.Length);
                if (dynPrimCount <= 0)
                    continue;

                // 严格按有效图元截断尾索引（防止非 3/2 倍数索引污染后续合并批次）
                int usedIndexCount = primType switch
                {
                    PrimitiveType.TriangleList => dynPrimCount * 3,
                    PrimitiveType.LineList => dynPrimCount * 2,
                    _ => indices.Length,
                };

                int baseVertex = AppendDynamicVertices(verts, mesh);
                int startIndex = AppendRebasedIndices(indices.Slice(0, usedIndexCount), baseVertex);

                int indicesPerPrim = primType switch
                {
                    PrimitiveType.TriangleList => 3,
                    PrimitiveType.LineList => 2,
                    _ => 0,
                };

                // TriangleList 与 LineList 且索引严格连续时跨 Mesh 自动合批
                if (indicesPerPrim > 0 && _batches.Count > 0)
                {
                    ref DrawBatch prev = ref _batches[_batches.Count - 1];
                    if (prev.Kind == DrawBatchKind.DynamicIndexed
                        && prev.PrimitiveType == primType
                        && prev.BatchKey == cmd.BatchKey
                        && prev.StartIndex + prev.PrimitiveCount * indicesPerPrim == startIndex)
                    {
                        prev.PrimitiveCount += dynPrimCount;
                        mergedCount++;
                        continue;
                    }
                }

                ref DrawBatch dynBatch = ref _batches.AddRef();
                dynBatch.Kind = DrawBatchKind.DynamicIndexed;
                dynBatch.Target = cmd.Target;
                dynBatch.Material = cmd.Material;
                dynBatch.PrimitiveType = primType;
                dynBatch.BatchKey = cmd.BatchKey;
                dynBatch.StartIndex = startIndex;
                dynBatch.PrimitiveCount = dynPrimCount;
                dynBatch.HasWorldMatrix = false;
            }
        }

        // ==================== Pass 3: Single Upload & Execute ====================

        private void UploadDynamicBuffers(GraphicsDevice gd)
        {
            if (_uploadVerts.Count > 0 && _uploadIndices.Count > 0)
            {
                _gpuVertexBuffer.UploadDiscard(gd, _uploadVerts.RawArray, _uploadVerts.Count);
                _gpuIndexBuffer.UploadDiscard(gd, _uploadIndices.RawArray, _uploadIndices.Count);
            }

            if (_uploadInstances.Count > 0)
                _gpuInstanceBuffer.UploadDiscard(gd, _uploadInstances.RawArray, _uploadInstances.Count);
        }

        private void ExecuteBatches(GraphicsDevice gd, ref int drawCalls, ref int primitivesDrawn, ref int instancesDrawn)
        {
            RenderTargetModule targets = RenderManager.Targets;
            MaterialModule materials = RenderManager.Materials;

            RenderTargetScope offscreenScope = default;
            bool switchedOffscreen = false;
            int lastTargetId = -1;
            bool targetActive = false;

            MaterialHandle lastStateMaterial = default;
            bool lastHadWorldOverride = false;
            bool dynamicBuffersBound = false;

            try
            {
                int batchCount = _batches.Count;
                for (int i = 0; i < batchCount; i++)
                {
                    ref readonly DrawBatch batch = ref _batches[i];

                    // 1. 渲染目标切换（内置主屏目标 IsMainScreen==true 时零切换；无效或未就绪离屏目标严格跳过）
                    if (batch.Target.Id != lastTargetId)
                    {
                        bool prevSwitched = switchedOffscreen;
                        if (!targets.TryGet(batch.Target, out IRenderTarget? targetObj))
                        {
                            lastTargetId = batch.Target.Id;
                            targetActive = false;
                            continue;
                        }

                        if (!targetObj.IsMainScreen)
                        {
                            RenderTarget2D? resolvedRt = targetObj.Resolve(gd);
                            if (resolvedRt is null || resolvedRt.IsDisposed)
                            {
                                lastTargetId = batch.Target.Id;
                                targetActive = false;
                                continue;
                            }

                            if (!switchedOffscreen)
                            {
                                // 首次切入离屏时通过作用域栈保存原版绑定并切换目标
                                offscreenScope = targets.Push(gd, resolvedRt);
                                switchedOffscreen = true;
                            }
                            else
                            {
                                gd.SetRenderTarget(resolvedRt);
                                RenderManager.InvalidateViewContext();
                            }

                            targetObj.OnBound(gd);
                            lastStateMaterial = default;
                            lastHadWorldOverride = false;
                            lastTargetId = batch.Target.Id;
                            targetActive = true;
                        }
                        else
                        {
                            if (prevSwitched)
                            {
                                offscreenScope.Dispose();
                                offscreenScope = default;
                                switchedOffscreen = false;
                                lastStateMaterial = default;
                                lastHadWorldOverride = false;
                            }

                            lastTargetId = batch.Target.Id;
                            targetActive = true;
                        }
                    }

                    if (!targetActive)
                        continue;

                    // 2. 绑定材质（连续同材质带 WorldMatrix 覆写时免重复写管线状态与自定义 Uniform）
                    if (!materials.TryGet(batch.Material, out ManagedMaterial? mat))
                        continue;

                    bool materialChanged = batch.Material != lastStateMaterial;
                    bool needApply = materialChanged || batch.HasWorldMatrix || lastHadWorldOverride;
                    if (needApply)
                    {
                        // 始终走惰性缓存快路径，防止离屏切回主屏后读到过期上下文
                        ref readonly RenderFrameContext activeCtx = ref RenderManager.FrameContextRef;
                        if (!mat.ApplyToGpu(gd, in activeCtx, applyPipelineStates: materialChanged, applyUniforms: materialChanged, batch.HasWorldMatrix, in batch.WorldMatrix))
                            continue;

                        lastStateMaterial = batch.Material;
                        lastHadWorldOverride = batch.HasWorldMatrix;
                    }

                    // 3. 绑定几何缓冲并提交 DrawCall
                    switch (batch.Kind)
                    {
                        case DrawBatchKind.DynamicIndexed:
                        {
                            DynamicVertexBuffer? vb = _gpuVertexBuffer.Buffer;
                            DynamicIndexBuffer? ib = _gpuIndexBuffer.Buffer;
                            if (vb is null || ib is null)
                                continue;

                            if (!dynamicBuffersBound)
                            {
                                gd.SetVertexBuffer(vb);
                                gd.Indices = ib;
                                dynamicBuffersBound = true;
                            }

                            gd.DrawIndexedPrimitives(
                                batch.PrimitiveType,
                                baseVertex: 0,
                                minVertexIndex: 0,
                                numVertices: _uploadVerts.Count,
                                startIndex: batch.StartIndex,
                                primitiveCount: batch.PrimitiveCount);

                            drawCalls++;
                            primitivesDrawn += batch.PrimitiveCount;
                            break;
                        }

                        case DrawBatchKind.StaticIndexed:
                        {
                            IStaticGpuMesh? sm = batch.StaticMesh;
                            if (sm?.VertexBuffer is null || sm.IndexBuffer is null)
                                continue;

                            gd.SetVertexBuffer(sm.VertexBuffer);
                            gd.Indices = sm.IndexBuffer;
                            dynamicBuffersBound = false;

                            gd.DrawIndexedPrimitives(
                                batch.PrimitiveType,
                                baseVertex: 0,
                                minVertexIndex: 0,
                                numVertices: sm.VertexCount,
                                startIndex: 0,
                                primitiveCount: batch.PrimitiveCount);

                            drawCalls++;
                            primitivesDrawn += batch.PrimitiveCount;
                            break;
                        }

                        case DrawBatchKind.Instanced:
                        {
                            IStaticGpuMesh? baseSm = batch.StaticMesh;
                            DynamicVertexBuffer? instVb = _gpuInstanceBuffer.Buffer;
                            if (baseSm?.VertexBuffer is null || baseSm.IndexBuffer is null || instVb is null)
                                continue;

                            _instancedBindings[0] = new VertexBufferBinding(baseSm.VertexBuffer, vertexOffset: 0, instanceFrequency: 0);
                            _instancedBindings[1] = new VertexBufferBinding(instVb, vertexOffset: batch.InstanceOffset, instanceFrequency: 1);
                            gd.SetVertexBuffers(_instancedBindings);
                            gd.Indices = baseSm.IndexBuffer;
                            dynamicBuffersBound = false;

                            gd.DrawInstancedPrimitives(
                                baseSm.PrimitiveType,
                                baseVertex: 0,
                                minVertexIndex: 0,
                                numVertices: baseSm.VertexCount,
                                startIndex: 0,
                                primitiveCount: batch.PrimitiveCount,
                                instanceCount: batch.InstanceCount);

                            drawCalls++;
                            primitivesDrawn += batch.PrimitiveCount * batch.InstanceCount;
                            instancesDrawn += batch.InstanceCount;
                            break;
                        }
                    }
                }
            }
            finally
            {
                // 解绑全部顶点流（含硬件实例化 Stream 1）与索引缓冲，杜绝污染后续原版绘制或缓冲扩容
                gd.SetVertexBuffer(null);
                gd.Indices = null;

                if (switchedOffscreen)
                    offscreenScope.Dispose();

                _batches.Clear(clearReferences: true);
            }
        }

        // ==================== 内部辅助 ====================

        private IRenderBatcher[] BuildBatcherSnapshotLocked()
        {
            if (_batchersByType.Count == 0)
                return Array.Empty<IRenderBatcher>();

            IRenderBatcher[] snapshot = new IRenderBatcher[_batchersByType.Count];
            _batchersByType.Values.CopyTo(snapshot, 0);
            return snapshot;
        }

        private void ClearBatchers()
        {
            IRenderBatcher[] batchers = Volatile.Read(ref _batcherSnapshot);
            for (int i = 0; i < batchers.Length; i++)
                batchers[i].Clear();
        }

        private void EnqueueCommand(RenderTiming timing, RenderCommand cmd)
        {
            CommandBucket bucket = _buckets[(int)timing];
            lock (bucket.Lock)
            {
                if (RenderManager.IsUnloading)
                    return;

                bucket.Commands.Add(in cmd);
                if (timing == RenderTiming.Manual)
                    Interlocked.Increment(ref _manualPendingCount[cmd.Target.Id]);
            }
        }

        private SpriteBucketSlot AcquireIdleSpriteSlotLocked(ulong bucketKey)
        {
            if (_idleSpriteSlots.TryPop(out SpriteBucketSlot recycled))
            {
                recycled.BucketKey = bucketKey;
                return recycled;
            }

            var mesh = new DynamicMesh(initialVertexCapacity: 64, initialIndexCapacity: 96, PrimitiveType.TriangleList);
            MeshHandle handle = RenderManager.Meshes.RegisterProtected(mesh);
            return new SpriteBucketSlot { BucketKey = bucketKey, MeshHandle = handle, Mesh = mesh };
        }

        private int AppendDynamicVertices(ReadOnlySpan<UnifiedVertex> src, IMesh mesh)
        {
            int baseVertex = _uploadVerts.Allocate(src.Length, out Span<UnifiedVertex> dst);
            if (mesh.TryGetWorldMatrix(out Matrix worldMatrix))
            {
                for (int i = 0; i < src.Length; i++)
                {
                    UnifiedVertex v = src[i];
                    v.Position = Vector3.Transform(v.Position, worldMatrix);
                    Vector3 n = Vector3.TransformNormal(v.Normal, worldMatrix);
                    float lenSq = n.LengthSquared();
                    v.Normal = lenSq > 1e-6f ? n / MathF.Sqrt(lenSq) : v.Normal;
                    dst[i] = v;
                }
            }
            else
            {
                src.CopyTo(dst);
            }

            return baseVertex;
        }

        private int AppendRebasedIndices(ReadOnlySpan<int> src, int baseVertex)
        {
            int startIndex = _uploadIndices.Allocate(src.Length, out Span<int> dst);
            if (baseVertex == 0)
            {
                src.CopyTo(dst);
            }
            else
            {
                for (int i = 0; i < src.Length; i++)
                    dst[i] = src[i] + baseVertex;
            }

            return startIndex;
        }

        private static int CalculatePrimitiveCount(PrimitiveType type, int indexCount)
        {
            return type switch
            {
                PrimitiveType.TriangleList => indexCount / 3,
                PrimitiveType.TriangleStrip => indexCount >= 3 ? indexCount - 2 : 0,
                PrimitiveType.LineList => indexCount / 2,
                PrimitiveType.LineStrip => indexCount >= 2 ? indexCount - 1 : 0,
                _ => 0,
            };
        }
    }
}
