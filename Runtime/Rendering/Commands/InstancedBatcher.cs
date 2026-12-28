#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Terraria;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Rendering.Commands
{
    /// <summary>通用硬件实例化合批器，按渲染目标、排序前缀与基础网格聚拢实例并池化受保护的 <see cref="InstancedMesh"/>。</summary>
    public sealed class InstancedBatcher : IRenderBatcher, ILoadable
    {
        private const int MaxIdleSlots = 512;
        private const int MaxIdleBuckets = 256;
        private const int InitialInstanceCapacity = 64;

        private readonly struct BatchKey : IEquatable<BatchKey>
        {
            public readonly ulong CommandPrefix;
            public readonly MeshHandle BaseMesh;

            public BatchKey(ulong commandPrefix, MeshHandle baseMesh)
            {
                CommandPrefix = commandPrefix;
                BaseMesh = baseMesh;
            }

            public bool Equals(BatchKey other) => CommandPrefix == other.CommandPrefix && BaseMesh == other.BaseMesh;
            public override bool Equals(object? obj) => obj is BatchKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(CommandPrefix, BaseMesh.Id);
        }

        private struct BatchSlot
        {
            public ulong CommandPrefix;
            public MeshHandle MeshHandle;
            public InstancedMesh Mesh;
        }

        private sealed class TargetBatchBucket
        {
            public RenderTargetHandle Handle;
            public readonly Dictionary<BatchKey, int> ActiveMap = new();
            public readonly List<BatchSlot> ActiveSlots = new();
            public int SlotCount;
            public bool InDirtyList;
        }

        private readonly object _lock = new();
        private readonly TargetBatchBucket?[] _targetBuckets = new TargetBatchBucket?[RenderTargetHandle.MaxSlots];
        private readonly BoundedObjectPool<TargetBatchBucket> _bucketPool = new(16, MaxIdleBuckets, static () => new TargetBatchBucket());
        private ValueBuffer<ushort> _dirtyTargetIndices = new(16, 16);
        private readonly BoundedObjectPool<BatchSlot> _idleSlots = new(32, MaxIdleSlots);
        private readonly List<BatchSlot> _usedThisFrame = new(32);
        private readonly List<BatchSlot> _submitScratch = new(32);
        private volatile bool _unloaded;

        /// <summary>当前模组加载周期内的全局默认实例。</summary>
        public static InstancedBatcher? Instance { get; private set; }

        public void Load(Mod mod)
        {
            if (Main.dedServ)
                return;

            _unloaded = false;
            Instance = this;
            RenderManager.Commands.RegisterBatcher(this);
        }

        public void Unload()
        {
            _unloaded = true;
            if (ReferenceEquals(Instance, this))
                Instance = null;

            RenderManager.Commands.UnregisterBatcher<InstancedBatcher>();

            lock (_lock)
            {
                bool unloading = RenderManager.IsUnloading;
                ReadOnlySpan<ushort> dirty = _dirtyTargetIndices.AsReadOnlySpan();
                for (int i = 0; i < dirty.Length; i++)
                {
                    int idx = dirty[i];
                    TargetBatchBucket? bucket = _targetBuckets[idx];
                    if (bucket is null)
                        continue;

                    for (int j = 0; j < bucket.ActiveSlots.Count; j++)
                        ReleaseSlotForUnloadLocked(bucket.ActiveSlots[j], unloading);

                    ResetBucketLocked(bucket);
                    Volatile.Write(ref _targetBuckets[idx], null);
                }

                _dirtyTargetIndices.Clear(clearReferences: false);
                _bucketPool.Clear();

                for (int i = 0; i < _usedThisFrame.Count; i++)
                    ReleaseSlotForUnloadLocked(_usedThisFrame[i], unloading);

                _usedThisFrame.Clear();

                while (_idleSlots.TryPop(out BatchSlot idle))
                    ReleaseSlotForUnloadLocked(idle, unloading);
            }
        }

        /// <summary>提交单条硬件实例化绘制数据并自动聚拢合批。</summary>
        public void Submit(RenderTargetHandle target, MaterialHandle material, MeshHandle baseMesh, in InstanceData instance, byte subLayer = 0, sbyte sortOrder = 0)
        {
            if (_unloaded || Main.dedServ || RenderManager.IsUnloading || !material.IsValid || !baseMesh.IsValid)
                return;

            if (!RenderManager.Targets.IsAlive(target))
                return;

            ulong prefix = RenderCommand.PackSpriteBucketKey(target, subLayer, sortOrder, material);
            var key = new BatchKey(prefix, baseMesh);
            int idx = target.Index;

            lock (_lock)
            {
                if (_unloaded || RenderManager.IsUnloading)
                    return;

                TargetBatchBucket? bucket = _targetBuckets[idx];
                if (bucket is null)
                {
                    bucket = _bucketPool.Rent();
                    bucket.Handle = target;
                    bucket.SlotCount = 0;
                    Volatile.Write(ref _targetBuckets[idx], bucket);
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
                    _dirtyTargetIndices.Add(in uIdx);
                }

                if (!bucket.ActiveMap.TryGetValue(key, out int slotIndex))
                {
                    if (!TryAcquireSlotLocked(in key, out BatchSlot slot))
                        return;

                    slotIndex = bucket.ActiveSlots.Count;
                    bucket.ActiveSlots.Add(slot);
                    bucket.ActiveMap[key] = slotIndex;
                    Volatile.Write(ref bucket.SlotCount, bucket.ActiveSlots.Count);
                }

                bucket.ActiveSlots[slotIndex].Mesh.Add(in instance);
            }
        }

        /// <summary>向内置渲染目标提交单条硬件实例化绘制数据并自动聚拢合批。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Submit(BuiltInRenderTarget target, MaterialHandle material, MeshHandle baseMesh, in InstanceData instance, byte subLayer = 0, sbyte sortOrder = 0)
            => Submit(BuiltInRenderTargets.Get(target), material, baseMesh, in instance, subLayer, sortOrder);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasPending(RenderTargetHandle target)
        {
            if (_unloaded || !target.IsValid)
                return false;

            TargetBatchBucket? bucket = Volatile.Read(ref _targetBuckets[target.Index]);
            return bucket is not null && bucket.Handle == target && Volatile.Read(ref bucket.SlotCount) > 0;
        }

        /// <inheritdoc />
        public void Submit(RenderTargetHandle target, RenderCommandModule commands)
        {
            if (_unloaded || Main.dedServ || RenderManager.IsUnloading || !target.IsValid)
                return;

            int idx = target.Index;
            TargetBatchBucket? peek = Volatile.Read(ref _targetBuckets[idx]);
            if (peek is null || peek.Handle != target || Volatile.Read(ref peek.SlotCount) == 0)
                return;

            _submitScratch.Clear();
            lock (_lock)
            {
                if (_unloaded || RenderManager.IsUnloading)
                    return;

                TargetBatchBucket? bucket = _targetBuckets[idx];
                if (bucket is null || bucket.Handle != target || bucket.ActiveSlots.Count == 0)
                    return;

                int count = bucket.ActiveSlots.Count;
                for (int i = 0; i < count; i++)
                {
                    BatchSlot slot = bucket.ActiveSlots[i];
                    _submitScratch.Add(slot);
                    _usedThisFrame.Add(slot);
                }

                ResetBucketLocked(bucket);
                Volatile.Write(ref _targetBuckets[idx], null);
                _bucketPool.Return(bucket);
            }

            // 锁外向命令模块提交，杜绝与命令桶锁嵌套
            try
            {
                for (int i = 0; i < _submitScratch.Count; i++)
                {
                    BatchSlot slot = _submitScratch[i];
                    var prefix = new RenderCommand(slot.CommandPrefix);
                    commands.Submit(prefix.Target, prefix.Material, slot.MeshHandle, prefix.SubLayer, prefix.SortOrder);
                }
            }
            finally
            {
                _submitScratch.Clear();
            }
        }

        /// <inheritdoc />
        public void Clear()
        {
            lock (_lock)
            {
                bool unloading = RenderManager.IsUnloading;
                ReadOnlySpan<ushort> dirty = _dirtyTargetIndices.AsReadOnlySpan();
                for (int i = 0; i < dirty.Length; i++)
                {
                    int idx = dirty[i];
                    TargetBatchBucket? bucket = _targetBuckets[idx];
                    if (bucket is null)
                        continue;

                    for (int j = 0; j < bucket.ActiveSlots.Count; j++)
                        RecycleSlotLocked(bucket.ActiveSlots[j], unloading);

                    ResetBucketLocked(bucket);
                    Volatile.Write(ref _targetBuckets[idx], null);
                    if (!unloading)
                        _bucketPool.Return(bucket);
                }

                _dirtyTargetIndices.Clear(clearReferences: false);

                for (int i = 0; i < _usedThisFrame.Count; i++)
                    RecycleSlotLocked(_usedThisFrame[i], unloading);

                _usedThisFrame.Clear();

                if (unloading)
                {
                    _bucketPool.Clear();
                    while (_idleSlots.TryPop(out BatchSlot idle))
                        idle.Mesh.ResetForPool(default);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ResetBucketLocked(TargetBatchBucket bucket)
        {
            bucket.ActiveSlots.Clear();
            bucket.ActiveMap.Clear();
            Volatile.Write(ref bucket.SlotCount, 0);
            bucket.Handle = RenderTargetHandle.Invalid;
            bucket.InDirtyList = false;
        }

        private bool TryAcquireSlotLocked(in BatchKey key, out BatchSlot slot)
        {
            if (_idleSlots.TryPop(out BatchSlot recycled))
            {
                recycled.CommandPrefix = key.CommandPrefix;
                recycled.Mesh.BaseMesh = key.BaseMesh;
                slot = recycled;
                return true;
            }

            var mesh = new InstancedMesh(key.BaseMesh, InitialInstanceCapacity);
            MeshHandle handle = RenderManager.Meshes.RegisterProtected(mesh);
            if (!handle.IsValid)
            {
                slot = default;
                return false;
            }

            slot = new BatchSlot
            {
                CommandPrefix = key.CommandPrefix,
                MeshHandle = handle,
                Mesh = mesh,
            };
            return true;
        }

        private void RecycleSlotLocked(BatchSlot slot, bool unloading)
        {
            slot.Mesh.ResetForPool(default);
            slot.CommandPrefix = 0;
            if (unloading)
                return;

            if (!_idleSlots.Return(in slot))
                RenderManager.Meshes.UnregisterProtected(slot.MeshHandle);
        }

        private static void ReleaseSlotForUnloadLocked(BatchSlot slot, bool unloading)
        {
            slot.Mesh.ResetForPool(default);
            if (!unloading && slot.MeshHandle.IsValid)
                RenderManager.Meshes.UnregisterProtected(slot.MeshHandle);
        }
    }
}
