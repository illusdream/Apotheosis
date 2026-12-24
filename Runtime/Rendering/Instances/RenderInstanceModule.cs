#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Rendering.Commands;
using Terraria;

namespace Apotheosis.Runtime.Rendering.Instances
{
    /// <summary>持久化渲染实例管理模块，负责代际句柄分配、生命周期追踪与帧前集中提交。</summary>
    public sealed class RenderInstanceModule
    {
        private const int InitialSlotCapacity = 64;
        private const int MaxSlots = ushort.MaxValue;
        private const string InstanceCapacityExceededMessage = "渲染实例数量已达 2 字节槽位上限 (65535)。";

        private struct Slot
        {
            public ushort Generation;
            public int DenseIndex;
            public RenderInstance? Instance;
        }

        private readonly struct SubmitEntry(RenderInstance instance, RenderInstanceHandle handle)
        {
            public readonly RenderInstance Instance = instance;
            public readonly RenderInstanceHandle Handle = handle;
        }

        private readonly object _lock = new();

        // 1-based 槽位表（索引 0 保留为 Invalid），配合紧凑数组实现 O(1) 查询、O(1) Swap-Remove 与缓存友好遍历
        private Slot[] _slots = new Slot[InitialSlotCapacity + 1];
        private int _highWaterMark;
        private ValueBuffer<RenderInstance> _denseInstances = new(initialCapacity: 64, defaultGrowCapacity: 64);
        private ValueBuffer<ushort> _freeSlots = new(initialCapacity: 32, defaultGrowCapacity: 32);
        private ValueBuffer<SubmitEntry> _submitScratch = new(initialCapacity: 64, defaultGrowCapacity: 64);
        private ValueBuffer<RenderInstance> _releaseScratch = new(initialCapacity: 64, defaultGrowCapacity: 64);
        private int _releaseScratchInUse;
        private int _epoch;

        /// <summary>当前活跃渲染实例数量。</summary>
        public int ActiveCount
        {
            get
            {
                lock (_lock)
                    return _denseInstances.Count;
            }
        }

        /// <summary>当前模块清理/卸载代际号。</summary>
        public int Epoch => Volatile.Read(ref _epoch);

        /// <summary>注册一个渲染实例并返回代际句柄。</summary>
        public RenderInstanceHandle Register(RenderInstance instance)
        {
            ArgumentNullException.ThrowIfNull(instance);
            if (Main.dedServ || RenderManager.IsUnloading)
                return RenderInstanceHandle.Invalid;

            lock (_lock)
            {
                if (RenderManager.IsUnloading)
                    return RenderInstanceHandle.Invalid;

                if (instance.Handle.IsValid)
                    throw new InvalidOperationException($"渲染实例已注册: {instance.Handle}");

                ushort idx = 0;
                bool allocatedFromFree = false;
                int prevHighWaterMark = _highWaterMark;

                try
                {
                    idx = AllocateSlot(out ushort gen, out allocatedFromFree);
                    _denseInstances.EnsureCapacity(_denseInstances.Count + 1);

                    var handle = new RenderInstanceHandle(idx, gen);
                    instance.Handle = handle;

                    int denseIdx = _denseInstances.Add(in instance);
                    ref Slot slot = ref _slots[idx];
                    slot.Generation = gen;
                    slot.DenseIndex = denseIdx;
                    slot.Instance = instance;
                    return handle;
                }
                catch
                {
                    instance.Handle = RenderInstanceHandle.Invalid;
                    if (idx != 0)
                    {
                        if (allocatedFromFree)
                            _freeSlots.Add(idx);
                        else
                            _highWaterMark = prevHighWaterMark;
                    }

                    throw;
                }
            }
        }

        /// <summary>O(1) 校验句柄对应的渲染实例是否仍存活。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsAlive(RenderInstanceHandle handle)
        {
            if (!handle.IsValid)
                return false;

            lock (_lock)
            {
                ushort idx = handle.Index;
                if (idx > _highWaterMark || idx >= _slots.Length)
                    return false;

                ref readonly Slot slot = ref _slots[idx];
                return slot.Instance is not null && slot.Generation == handle.Generation;
            }
        }

        /// <summary>O(1) 尝试解析句柄对应的 <see cref="RenderInstance"/>。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet(RenderInstanceHandle handle, [NotNullWhen(true)] out RenderInstance? instance)
        {
            if (handle.IsValid)
            {
                lock (_lock)
                {
                    ushort idx = handle.Index;
                    if (idx <= _highWaterMark && idx < _slots.Length)
                    {
                        ref readonly Slot slot = ref _slots[idx];
                        if (slot.Instance is not null && slot.Generation == handle.Generation)
                        {
                            instance = slot.Instance;
                            return true;
                        }
                    }
                }
            }

            instance = null;
            return false;
        }

        /// <summary>O(1) 尝试按派生类型解析句柄对应的渲染实例。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet<T>(RenderInstanceHandle handle, [NotNullWhen(true)] out T? instance) where T : RenderInstance
        {
            if (TryGet(handle, out RenderInstance? raw) && raw is T typed)
            {
                instance = typed;
                return true;
            }

            instance = null;
            return false;
        }

        /// <summary>直接获取句柄对应的渲染实例；无效或已释放时抛出异常。</summary>
        public RenderInstance Get(RenderInstanceHandle handle)
        {
            if (TryGet(handle, out RenderInstance? instance))
                return instance;

            throw new InvalidOperationException($"无效或已释放的 RenderInstanceHandle: {handle}");
        }

        /// <summary>按派生类型直接获取句柄对应的渲染实例；无效、已释放或类型不匹配时抛出异常。</summary>
        public T Get<T>(RenderInstanceHandle handle) where T : RenderInstance
        {
            if (TryGet(handle, out T? instance))
                return instance;

            throw new InvalidOperationException($"无效、已释放或类型不匹配的 RenderInstanceHandle ({typeof(T).Name}): {handle}");
        }

        /// <summary>释放指定句柄对应的渲染实例并触发其释放回调（幂等）。</summary>
        public void Release(RenderInstanceHandle handle)
        {
            if (!handle.IsValid)
                return;

            RenderInstance? released;
            lock (_lock)
            {
                ushort idx = handle.Index;
                if (idx > _highWaterMark || idx >= _slots.Length)
                    return;

                ref Slot slot = ref _slots[idx];
                RenderInstance? inst = slot.Instance;
                if (inst is null || slot.Generation != handle.Generation)
                    return;

                // O(1) Swap-Remove 紧凑数组并同步尾元素 DenseIndex，清除尾部引用防止 GC 滞留
                int denseIdx = slot.DenseIndex;
                int lastIdx = _denseInstances.Count - 1;
                if (denseIdx != lastIdx)
                {
                    RenderInstance moved = _denseInstances[lastIdx];
                    _denseInstances[denseIdx] = moved;
                    _slots[moved.Handle.Index].DenseIndex = denseIdx;
                }

                _denseInstances.SetCount(lastIdx, clearReferences: true);

                slot.Instance = null;
                slot.DenseIndex = -1;
                slot.Generation = NextGeneration(slot.Generation);
                _freeSlots.Add(idx);

                inst.Handle = RenderInstanceHandle.Invalid;
                released = inst;
            }

            // 锁外回调，允许重入 Release / Clear / Register
            released.OnReleased();
        }

        /// <summary>释放全部当前活跃实例并推进代际防止旧句柄误命中。</summary>
        public void Clear()
        {
            bool claimedScratch = false;
            RenderInstance[]? overflowBatch = null;

            lock (_lock)
            {
                Volatile.Write(ref _epoch, _epoch + 1);
                int count = _denseInstances.Count;
                if (count == 0)
                    return;

                claimedScratch = Interlocked.CompareExchange(ref _releaseScratchInUse, 1, 0) == 0;
                if (claimedScratch)
                    _releaseScratch.Clear(clearReferences: true);
                else
                    overflowBatch = new RenderInstance[count];

                _freeSlots.EnsureCapacity(_freeSlots.Count + count);
                ReadOnlySpan<RenderInstance> active = _denseInstances.AsReadOnlySpan();
                for (int i = 0; i < active.Length; i++)
                {
                    RenderInstance inst = active[i];
                    ushort idx = inst.Handle.Index;
                    ref Slot slot = ref _slots[idx];
                    slot.Instance = null;
                    slot.DenseIndex = -1;
                    slot.Generation = NextGeneration(slot.Generation);
                    _freeSlots.Add(idx);

                    inst.Handle = RenderInstanceHandle.Invalid;
                    if (claimedScratch)
                        _releaseScratch.Add(in inst);
                    else
                        overflowBatch![i] = inst;
                }

                _denseInstances.Clear(clearReferences: true);
            }

            InvokeReleaseCallbacks(claimedScratch, overflowBatch);
        }

        internal void SubmitAll(RenderCommandModule commands)
        {
            if (Main.dedServ || RenderManager.IsUnloading)
                return;

            _submitScratch.Clear(clearReferences: true);
            lock (_lock)
            {
                if (RenderManager.IsUnloading || _denseInstances.Count == 0)
                    return;

                ReadOnlySpan<RenderInstance> active = _denseInstances.AsReadOnlySpan();
                Span<SubmitEntry> dst = _submitScratch.AllocateSpan(active.Length);
                for (int i = 0; i < active.Length; i++)
                {
                    RenderInstance inst = active[i];
                    dst[i] = new SubmitEntry(inst, inst.Handle);
                }
            }

            // 锁外回调：前置 OnSubmit 可安全重入 Release/Register，校验代际句柄以防池化 LIFO 复用被旧快照误提交
            try
            {
                ReadOnlySpan<SubmitEntry> snapshot = _submitScratch.AsReadOnlySpan();
                for (int i = 0; i < snapshot.Length; i++)
                {
                    ref readonly SubmitEntry entry = ref snapshot[i];
                    if (entry.Instance.Handle == entry.Handle && entry.Instance.Visible)
                        entry.Instance.OnSubmit(commands);
                }
            }
            finally
            {
                _submitScratch.Clear(clearReferences: true);
            }
        }

        internal void Unload()
        {
            bool claimedScratch = false;
            RenderInstance[]? overflowBatch = null;

            lock (_lock)
            {
                Volatile.Write(ref _epoch, _epoch + 1);

                int count = _denseInstances.Count;
                if (count > 0)
                {
                    claimedScratch = Interlocked.CompareExchange(ref _releaseScratchInUse, 1, 0) == 0;
                    if (claimedScratch)
                        _releaseScratch.Clear(clearReferences: true);
                    else
                        overflowBatch = new RenderInstance[count];

                    ReadOnlySpan<RenderInstance> active = _denseInstances.AsReadOnlySpan();
                    for (int i = 0; i < active.Length; i++)
                    {
                        RenderInstance inst = active[i];
                        inst.Handle = RenderInstanceHandle.Invalid;
                        if (claimedScratch)
                            _releaseScratch.Add(in inst);
                        else
                            overflowBatch![i] = inst;
                    }
                }

                _denseInstances.Clear(clearReferences: true);
                _freeSlots.Clear(clearReferences: false);

                int clearLen = Math.Min(_highWaterMark + 1, _slots.Length);
                if (clearLen > 0)
                    Array.Clear(_slots, 0, clearLen);

                _highWaterMark = 0;
            }

            if (claimedScratch || overflowBatch is not null)
                InvokeReleaseCallbacks(claimedScratch, overflowBatch);
        }

        private void InvokeReleaseCallbacks(bool claimedScratch, RenderInstance[]? overflowBatch)
        {
            if (claimedScratch)
            {
                try
                {
                    ReadOnlySpan<RenderInstance> released = _releaseScratch.AsReadOnlySpan();
                    for (int i = 0; i < released.Length; i++)
                        released[i].OnReleased();
                }
                finally
                {
                    _releaseScratch.Clear(clearReferences: true);
                    Volatile.Write(ref _releaseScratchInUse, 0);
                }
            }
            else if (overflowBatch is not null)
            {
                for (int i = 0; i < overflowBatch.Length; i++)
                    overflowBatch[i].OnReleased();
            }
        }

        private ushort AllocateSlot(out ushort generation, out bool fromFreeList)
        {
            if (_freeSlots.Count > 0)
            {
                int lastFree = _freeSlots.Count - 1;
                ushort reused = _freeSlots[lastFree];
                _freeSlots.SetCount(lastFree, clearReferences: false);

                ushort gen = _slots[reused].Generation;
                if (gen == 0)
                {
                    gen = 1;
                    _slots[reused].Generation = 1;
                }

                generation = gen;
                fromFreeList = true;
                return reused;
            }

            int next = _highWaterMark + 1;
            if (next > MaxSlots)
                throw new InvalidOperationException(InstanceCapacityExceededMessage);

            if (next >= _slots.Length)
            {
                int newLen = Math.Min(MaxSlots + 1, _slots.Length * 2);
                Array.Resize(ref _slots, newLen);
            }

            _highWaterMark = next;
            ushort idx = (ushort)next;
            ushort initialGen = _slots[idx].Generation;
            if (initialGen == 0)
            {
                initialGen = 1;
                _slots[idx].Generation = 1;
            }

            generation = initialGen;
            fromFreeList = false;
            return idx;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ushort NextGeneration(ushort current)
            => current == ushort.MaxValue ? (ushort)1 : (ushort)(current + 1);
    }
}
