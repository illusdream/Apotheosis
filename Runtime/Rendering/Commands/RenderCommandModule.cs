#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// <summary>渲染命令提交与按目标 O(1) 分桶合批调度模块。</summary>
    public sealed class RenderCommandModule
    {
        private const int InitialCommandBucketCapacity = 64;
        private const int InitialSortCapacity = 256;
        private const int InitialBatchCapacity = 64;
        private const int InitialVertexCapacity = 1024;
        private const int InitialIndexCapacity = 4096;
        private const int InitialInstanceCapacity = 256;
        private const int MaxIdleSpriteSlots = 512;
        private const int MaxIdleTargetBuckets = 256;

        private sealed class TargetCommandBucket
        {
            public RenderTargetHandle Handle;
            public ValueBuffer<RenderCommand> Commands = new(InitialCommandBucketCapacity, InitialCommandBucketCapacity);
            public int CommandCount;
            public bool InDirtyList;
        }

        private struct SpriteBucketSlot
        {
            public ulong BucketKey;
            public MeshHandle MeshHandle;
            public DynamicMesh Mesh;
        }

        private sealed class TargetSpriteBucket
        {
            public RenderTargetHandle Handle;
            public readonly Dictionary<ulong, int> ActiveMap = new();
            public readonly List<SpriteBucketSlot> ActiveSlots = new();
            public int SlotCount;
            public bool InDirtyList;
        }

        // 按 Target.Index 直接索引的 O(1) 命令桶（池化懒分配）与本帧脏目标跟踪
        private readonly object _commandLock = new();
        private readonly TargetCommandBucket?[] _commandBuckets = new TargetCommandBucket?[RenderTargetHandle.MaxSlots];
        private readonly BoundedObjectPool<TargetCommandBucket> _commandBucketPool = new(16, MaxIdleTargetBuckets, static () => new TargetCommandBucket());
        private ValueBuffer<ushort> _dirtyCommandTargets = new(16, 16);

        // 按 Target.Index 直接索引的 O(1) 2D 精灵合批桶（池化懒分配）与精灵网格复用池
        private readonly object _spriteLock = new();
        private readonly TargetSpriteBucket?[] _spriteBuckets = new TargetSpriteBucket?[RenderTargetHandle.MaxSlots];
        private readonly BoundedObjectPool<TargetSpriteBucket> _spriteBucketPool = new(16, MaxIdleTargetBuckets, static () => new TargetSpriteBucket());
        private ValueBuffer<ushort> _dirtySpriteTargets = new(16, 16);
        private readonly BoundedObjectPool<SpriteBucketSlot> _idleSpriteSlots = new(32, MaxIdleSpriteSlots);
        private readonly List<SpriteBucketSlot> _flushingSpriteSlots = new();

        // 按 Type 键名的合批器注册表与扁平只读快照（热路径遍历 0 GC）
        private readonly object _batcherLock = new();
        private readonly Dictionary<Type, IRenderBatcher> _batchersByType = new();
        private IRenderBatcher[] _batcherSnapshot = Array.Empty<IRenderBatcher>();

        // 主线程 Flush 专用 CPU 聚拢缓冲（按峰值常驻复用，稳态 0 GC）
        private ValueBuffer<RenderCommand> _sortScratch = new(InitialSortCapacity, InitialSortCapacity);
        private ValueBuffer<DrawBatch> _batches = new(InitialBatchCapacity, InitialBatchCapacity);
        private ValueBuffer<UnifiedVertex> _uploadVerts = new(InitialVertexCapacity, InitialVertexCapacity);
        private ValueBuffer<int> _uploadIndices = new(InitialIndexCapacity, InitialIndexCapacity);
        private ValueBuffer<InstanceData> _uploadInstances = new(InitialInstanceCapacity, InitialInstanceCapacity);

        // 主线程共享 GPU 动态缓冲
        private readonly DynamicGpuVertexBuffer<UnifiedVertex> _gpuVertexBuffer = new(UnifiedVertex.Declaration, InitialVertexCapacity);
        private readonly DynamicGpuIndexBuffer<int> _gpuIndexBuffer = new(IndexElementSize.ThirtyTwoBits, InitialIndexCapacity);
        private readonly DynamicGpuVertexBuffer<InstanceData> _gpuInstanceBuffer = new(InstanceData.Declaration, InitialInstanceCapacity);
        private readonly VertexBufferBinding[] _instancedBindings = new VertexBufferBinding[2];

        // 双缓冲单目标统计：_currentTargetStats 记录本帧累计，EndFrame 翻转到 _lastFrameTargetStats 供面板稳定展示
        private ValueBuffer<RenderTargetFrameStats> _currentTargetStats = new(16, 16);
        private ValueBuffer<RenderTargetFrameStats> _lastFrameTargetStats = new(16, 16);
        private RenderCommandStats _lastFrameTotalStats;

        /// <summary>O(1) 无重锁查询指定渲染目标在当前帧是否仍有待刷出的命令、精灵或合批器数据。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasPendingCommands(RenderTargetHandle target)
        {
            if (!target.IsValid)
                return false;

            int idx = target.Index;
            TargetCommandBucket? cmdBucket = Volatile.Read(ref _commandBuckets[idx]);
            if (cmdBucket is not null && cmdBucket.Handle == target && Volatile.Read(ref cmdBucket.CommandCount) > 0)
                return true;

            TargetSpriteBucket? spriteBucket = Volatile.Read(ref _spriteBuckets[idx]);
            if (spriteBucket is not null && spriteBucket.Handle == target && Volatile.Read(ref spriteBucket.SlotCount) > 0)
                return true;

            IRenderBatcher[] batchers = Volatile.Read(ref _batcherSnapshot);
            for (int i = 0; i < batchers.Length; i++)
            {
                if (batchers[i].HasPending(target))
                    return true;
            }

            return false;
        }

        /// <summary>获取上一完整帧所有目标汇总后的总计统计。</summary>
        public RenderCommandStats GetLastFrameTotalStats() => _lastFrameTotalStats;

        /// <summary>获取上一完整帧按渲染目标记录的统计快照。</summary>
        public ReadOnlySpan<RenderTargetFrameStats> GetLastFrameTargetStats() => _lastFrameTargetStats.AsReadOnlySpan();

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

        /// <summary>提交一条渲染命令。</summary>
        public void Submit(RenderTargetHandle target, MaterialHandle material, MeshHandle mesh, byte subLayer = 0, sbyte sortOrder = 0)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !material.IsValid || !mesh.IsValid)
                return;

            if (!RenderManager.Targets.IsAlive(target))
                return;

            RenderCommand cmd = RenderCommand.Pack(target, subLayer, sortOrder, material, mesh);
            EnqueueCommand(target, in cmd);
        }

        /// <summary>向内置渲染目标提交一条渲染命令。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Submit(BuiltInRenderTarget target, MaterialHandle material, MeshHandle mesh, byte subLayer = 0, sbyte sortOrder = 0)
            => Submit(BuiltInRenderTargets.Get(target), material, mesh, subLayer, sortOrder);

        /// <summary>提交一个 2D 精灵四边形（自动按贴图与状态复用材质并合批）。</summary>
        public void DrawSprite(RenderTargetHandle target, Texture2D texture, Vector2 worldPosition, Color color,
            Rectangle? sourceRect = null, float rotation = 0f, Vector2 origin = default, Vector2? scale = null,
            BlendState? blendState = null, SamplerState? samplerState = null,
            byte subLayer = 0, sbyte sortOrder = 0, Vector4 custom = default, float depthZ = 0f)
        {
            if (Main.dedServ || RenderManager.IsUnloading || texture is null || texture.IsDisposed || !RenderManager.Targets.IsAlive(target))
                return;

            MaterialHandle material = RenderManager.Materials.GetOrCreateSpriteMaterial(texture, blendState, samplerState);
            DrawSpriteWithMaterial(target, material, texture, worldPosition, color, sourceRect, rotation, origin, scale, subLayer, sortOrder, custom, depthZ);
        }

        /// <summary>使用指定材质提交一个 2D 精灵四边形。</summary>
        public void DrawSpriteWithMaterial(RenderTargetHandle target, MaterialHandle material, Texture2D? referenceTextureForSize,
            Vector2 worldPosition, Color color, Rectangle? sourceRect = null, float rotation = 0f, Vector2 origin = default,
            Vector2? scale = null, byte subLayer = 0, sbyte sortOrder = 0, Vector4 custom = default, float depthZ = 0f)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !material.IsValid)
                return;

            if (!RenderManager.Targets.IsAlive(target))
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
            int idx = target.Index;

            lock (_spriteLock)
            {
                if (RenderManager.IsUnloading)
                    return;

                TargetSpriteBucket? sb = _spriteBuckets[idx];
                if (sb is null)
                {
                    sb = _spriteBucketPool.Rent();
                    sb.Handle = target;
                    sb.SlotCount = 0;
                    Volatile.Write(ref _spriteBuckets[idx], sb);
                }
                else
                {
                    // 帧末 Commands.EndFrame() 严格先于 Targets.EndFrame()，同帧内桶索引不会跨代复用
                    Debug.Assert(sb.Handle == target);
                }

                if (!sb.InDirtyList)
                {
                    sb.InDirtyList = true;
                    ushort uIdx = (ushort)idx;
                    _dirtySpriteTargets.Add(in uIdx);
                }

                if (!sb.ActiveMap.TryGetValue(bucketKey, out int listIndex))
                {
                    SpriteBucketSlot slot = AcquireIdleSpriteSlotLocked(bucketKey);
                    listIndex = sb.ActiveSlots.Count;
                    sb.ActiveSlots.Add(slot);
                    sb.ActiveMap[bucketKey] = listIndex;
                    Volatile.Write(ref sb.SlotCount, sb.ActiveSlots.Count);
                }

                sb.ActiveSlots[listIndex].Mesh.AddSpriteQuad(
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

        /// <summary>在主线程刷出指定渲染目标的全部待渲染命令、精灵与合批器数据。</summary>
        public void Flush(RenderTargetHandle target)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !target.IsValid)
                return;

            if (!RenderManager.Targets.TryGet(target, out IRenderTarget? targetObj))
                return;

            RenderManager.Shaders.AssertMainThread("RenderCommandModule.Flush");
            SubmitBatchers(target);

            int idx = target.Index;

            // 1. O(1) 摘取该目标的命令桶并归还桶池
            _sortScratch.Clear(clearReferences: false);
            TargetCommandBucket? peekCmd = Volatile.Read(ref _commandBuckets[idx]);
            if (peekCmd is not null && peekCmd.Handle == target && Volatile.Read(ref peekCmd.CommandCount) > 0)
            {
                lock (_commandLock)
                {
                    TargetCommandBucket? bucket = _commandBuckets[idx];
                    if (bucket is not null && bucket.Handle == target)
                    {
                        if (bucket.Commands.Count > 0)
                            _sortScratch.AddRange(bucket.Commands.AsReadOnlySpan());

                        ResetCommandBucketLocked(bucket);
                        Volatile.Write(ref _commandBuckets[idx], null);
                        _commandBucketPool.Return(bucket);
                    }
                }
            }

            // 2. O(1) 摘取该目标的 2D 精灵桶并归还桶池
            _flushingSpriteSlots.Clear();
            TargetSpriteBucket? peekSprite = Volatile.Read(ref _spriteBuckets[idx]);
            if (peekSprite is not null && peekSprite.Handle == target && Volatile.Read(ref peekSprite.SlotCount) > 0)
            {
                lock (_spriteLock)
                {
                    TargetSpriteBucket? sb = _spriteBuckets[idx];
                    if (sb is not null && sb.Handle == target)
                    {
                        if (sb.ActiveSlots.Count > 0)
                            _flushingSpriteSlots.AddRange(sb.ActiveSlots);

                        ResetSpriteBucketLocked(sb);
                        Volatile.Write(ref _spriteBuckets[idx], null);
                        _spriteBucketPool.Return(sb);
                    }
                }
            }

            if (_sortScratch.Count == 0 && _flushingSpriteSlots.Count == 0)
                return;

            ExecuteExtracted(target, targetObj);
        }

        /// <summary>翻转帧统计并 O(活跃目标数) 清理未消费命令桶、精灵桶与合批器。</summary>
        internal void EndFrame()
        {
            int cmd = 0, dc = 0, merged = 0, verts = 0, prims = 0, inst = 0;
            ReadOnlySpan<RenderTargetFrameStats> curStats = _currentTargetStats.AsReadOnlySpan();
            for (int i = 0; i < curStats.Length; i++)
            {
                RenderCommandStats s = curStats[i].Stats;
                cmd += s.CommandsSubmitted;
                dc += s.DrawCallsIssued;
                merged += s.BatchesMerged;
                verts += s.DynamicVertices;
                prims += s.PrimitivesDrawn;
                inst += s.InstancesDrawn;
            }

            _lastFrameTotalStats = new RenderCommandStats(cmd, dc, merged, verts, prims, inst);
            _lastFrameTargetStats.CopyFrom(curStats);
            _currentTargetStats.Clear(clearReferences: false);

            bool unloading = RenderManager.IsUnloading;
            lock (_commandLock)
            {
                ReadOnlySpan<ushort> dirtyCmds = _dirtyCommandTargets.AsReadOnlySpan();
                for (int i = 0; i < dirtyCmds.Length; i++)
                {
                    int idx = dirtyCmds[i];
                    TargetCommandBucket? bucket = _commandBuckets[idx];
                    if (bucket is null)
                        continue;

                    ResetCommandBucketLocked(bucket);
                    Volatile.Write(ref _commandBuckets[idx], null);
                    if (!unloading)
                        _commandBucketPool.Return(bucket);
                }

                _dirtyCommandTargets.Clear(clearReferences: false);
            }

            lock (_spriteLock)
            {
                ReadOnlySpan<ushort> dirtySprites = _dirtySpriteTargets.AsReadOnlySpan();
                for (int i = 0; i < dirtySprites.Length; i++)
                {
                    int idx = dirtySprites[i];
                    TargetSpriteBucket? sb = _spriteBuckets[idx];
                    if (sb is null)
                        continue;

                    RecycleSpriteSlotsLocked(sb, unloading);
                    ResetSpriteBucketLocked(sb);
                    Volatile.Write(ref _spriteBuckets[idx], null);
                    if (!unloading)
                        _spriteBucketPool.Return(sb);
                }

                _dirtySpriteTargets.Clear(clearReferences: false);
            }

            ClearBatchers();
        }

        private void ExecuteExtracted(RenderTargetHandle target, IRenderTarget targetObj)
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

                // Pass 3: 单次上传动态 GPU Buffer + 保护原版管线状态顺序执行该目标全部 DrawBatch
                UploadDynamicBuffers(gd);

                int drawCalls = 0;
                int primitivesDrawn = 0;
                int instancesDrawn = 0;

                using (RenderStateScope.Capture(gd))
                {
                    ExecuteBatches(gd, targetObj, ref drawCalls, ref primitivesDrawn, ref instancesDrawn);
                }

                AccumulateTargetStats(target, count, drawCalls, mergedCount, _uploadVerts.Count, primitivesDrawn, instancesDrawn);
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
            lock (_commandLock)
            {
                ReadOnlySpan<ushort> dirtyCmds = _dirtyCommandTargets.AsReadOnlySpan();
                for (int i = 0; i < dirtyCmds.Length; i++)
                {
                    int idx = dirtyCmds[i];
                    TargetCommandBucket? bucket = _commandBuckets[idx];
                    if (bucket is not null)
                    {
                        ResetCommandBucketLocked(bucket);
                        Volatile.Write(ref _commandBuckets[idx], null);
                    }
                }

                _dirtyCommandTargets.Clear(clearReferences: false);
                _commandBucketPool.Clear();
            }

            lock (_spriteLock)
            {
                ReadOnlySpan<ushort> dirtySprites = _dirtySpriteTargets.AsReadOnlySpan();
                for (int i = 0; i < dirtySprites.Length; i++)
                {
                    int idx = dirtySprites[i];
                    TargetSpriteBucket? sb = _spriteBuckets[idx];
                    if (sb is not null)
                    {
                        ResetSpriteBucketLocked(sb);
                        Volatile.Write(ref _spriteBuckets[idx], null);
                    }
                }

                _dirtySpriteTargets.Clear(clearReferences: false);
                _spriteBucketPool.Clear();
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
            _currentTargetStats.Clear(clearReferences: false);
            _lastFrameTargetStats.Clear(clearReferences: false);
            _lastFrameTotalStats = default;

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

        private void ExecuteBatches(GraphicsDevice gd, IRenderTarget targetObj, ref int drawCalls, ref int primitivesDrawn, ref int instancesDrawn)
        {
            MaterialModule materials = RenderManager.Materials;
            RenderTargetScope offscreenScope = default;
            bool switchedOffscreen = false;

            MaterialHandle lastStateMaterial = default;
            bool lastHadWorldOverride = false;
            bool dynamicBuffersBound = false;

            try
            {
                // 单次 Flush 严格绑定单一目标：主屏目标零切换，离屏目标一次性解析压栈并在 finally 恢复
                if (!targetObj.IsMainScreen)
                {
                    RenderTarget2D? resolvedRt = targetObj.Resolve(gd);
                    if (resolvedRt is null || resolvedRt.IsDisposed)
                        return;

                    offscreenScope = RenderManager.Targets.Push(gd, resolvedRt);
                    switchedOffscreen = true;
                    targetObj.OnBound(gd);
                }

                int batchCount = _batches.Count;
                for (int i = 0; i < batchCount; i++)
                {
                    ref readonly DrawBatch batch = ref _batches[i];

                    // 1. 绑定材质（连续同材质带 WorldMatrix 覆写时免重复写管线状态与自定义 Uniform）
                    if (!materials.TryGet(batch.Material, out ManagedMaterial? mat))
                        continue;

                    bool materialChanged = batch.Material != lastStateMaterial;
                    bool needApply = materialChanged || batch.HasWorldMatrix || lastHadWorldOverride;
                    if (needApply)
                    {
                        ref readonly RenderFrameContext activeCtx = ref RenderManager.FrameContextRef;
                        if (!mat.ApplyToGpu(gd, in activeCtx, applyPipelineStates: materialChanged, applyUniforms: materialChanged, batch.HasWorldMatrix, in batch.WorldMatrix))
                            continue;

                        lastStateMaterial = batch.Material;
                        lastHadWorldOverride = batch.HasWorldMatrix;
                    }

                    // 2. 绑定几何缓冲并提交 DrawCall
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

        private void SubmitBatchers(RenderTargetHandle target)
        {
            IRenderBatcher[] batchers = Volatile.Read(ref _batcherSnapshot);
            for (int i = 0; i < batchers.Length; i++)
                batchers[i].Submit(target, this);
        }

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

        private void EnqueueCommand(RenderTargetHandle target, in RenderCommand cmd)
        {
            int idx = target.Index;
            lock (_commandLock)
            {
                if (RenderManager.IsUnloading)
                    return;

                TargetCommandBucket? bucket = _commandBuckets[idx];
                if (bucket is null)
                {
                    bucket = _commandBucketPool.Rent();
                    bucket.Handle = target;
                    bucket.CommandCount = 0;
                    Volatile.Write(ref _commandBuckets[idx], bucket);
                }
                else
                {
                    // 帧末 Commands.EndFrame() 严格先于 Targets.EndFrame()，同帧内桶索引不会跨代复用
                    Debug.Assert(bucket.Handle == target);
                }

                if (!bucket.InDirtyList)
                {
                    bucket.InDirtyList = true;
                    ushort uIdx = (ushort)idx;
                    _dirtyCommandTargets.Add(in uIdx);
                }

                bucket.Commands.Add(in cmd);
                Volatile.Write(ref bucket.CommandCount, bucket.Commands.Count);
            }
        }

        private void AccumulateTargetStats(RenderTargetHandle target, int cmds, int drawCalls, int merged, int verts, int prims, int instances)
        {
            Span<RenderTargetFrameStats> span = _currentTargetStats.AsSpan();
            for (int i = 0; i < span.Length; i++)
            {
                if (span[i].Target != target)
                    continue;

                RenderCommandStats prev = span[i].Stats;
                span[i] = new RenderTargetFrameStats(target, new RenderCommandStats(
                    prev.CommandsSubmitted + cmds,
                    prev.DrawCallsIssued + drawCalls,
                    prev.BatchesMerged + merged,
                    prev.DynamicVertices + verts,
                    prev.PrimitivesDrawn + prims,
                    prev.InstancesDrawn + instances));
                return;
            }

            var entry = new RenderTargetFrameStats(target, new RenderCommandStats(cmds, drawCalls, merged, verts, prims, instances));
            _currentTargetStats.Add(in entry);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ResetCommandBucketLocked(TargetCommandBucket bucket)
        {
            bucket.Commands.Clear(clearReferences: false);
            Volatile.Write(ref bucket.CommandCount, 0);
            bucket.Handle = RenderTargetHandle.Invalid;
            bucket.InDirtyList = false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ResetSpriteBucketLocked(TargetSpriteBucket sb)
        {
            sb.ActiveSlots.Clear();
            sb.ActiveMap.Clear();
            Volatile.Write(ref sb.SlotCount, 0);
            sb.Handle = RenderTargetHandle.Invalid;
            sb.InDirtyList = false;
        }

        private void RecycleSpriteSlotsLocked(TargetSpriteBucket sb, bool unloading)
        {
            for (int i = 0; i < sb.ActiveSlots.Count; i++)
            {
                SpriteBucketSlot slot = sb.ActiveSlots[i];
                slot.Mesh.Clear();
                slot.BucketKey = 0;
                if (!unloading && !_idleSpriteSlots.Return(in slot))
                    RenderManager.Meshes.UnregisterProtected(slot.MeshHandle);
            }

            sb.ActiveSlots.Clear();
            sb.ActiveMap.Clear();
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
