#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Rendering.Commands;
using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Terraria;

namespace Apotheosis.Runtime.Rendering.Instances
{
    /// <summary>持久化渲染实例管理模块，负责代际句柄分配、对象池复用与帧前集中提交。</summary>
    public sealed class RenderInstanceModule
    {
        private const int InitialSlotCapacity = 64;
        private const int MaxSlots = ushort.MaxValue;
        private const int MaxPooledInstances = 512;
        private const string InstanceCapacityExceededMessage = "渲染实例数量已达 2 字节槽位上限 (65535)。";

        private struct Slot
        {
            public ushort Generation;
            public int DenseIndex;
            public RenderInstance? Instance;
        }

        private readonly struct PendingResourceRelease
        {
            public readonly MaterialHandle Material;
            public readonly MeshHandle StaticInstanceMesh;

            public PendingResourceRelease(MaterialHandle material, MeshHandle staticInstanceMesh)
            {
                Material = material;
                StaticInstanceMesh = staticInstanceMesh;
            }
        }

        private readonly object _lock = new();

        // 1-based 槽位表（索引 0 保留为 Invalid），配合紧凑数组实现 O(1) 查询、O(1) Swap-Remove 与缓存友好遍历
        private Slot[] _slots = new Slot[InitialSlotCapacity + 1];
        private int _highWaterMark;
        private ValueBuffer<RenderInstance> _denseInstances = new(initialCapacity: 64, defaultGrowCapacity: 64);
        private ValueBuffer<ushort> _freeSlots = new(initialCapacity: 32, defaultGrowCapacity: 32);
        private readonly BoundedObjectPool<RenderInstance> _pool = new(initialCapacity: 32, maxSize: MaxPooledInstances, static () => new RenderInstance());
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

        /// <summary>创建一个持久化渲染实例并返回代际句柄。</summary>
        public RenderInstanceHandle Create(RenderTargetHandle target, MaterialHandle material, MeshHandle mesh, byte subLayer = 0, short sortOrder = 0)
            => CreateCore(target, material, mesh, subLayer, sortOrder, ownsStaticInstance: false);

        /// <summary>向内置渲染目标创建一个持久化渲染实例并返回代际句柄。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RenderInstanceHandle Create(BuiltInRenderTarget target, MaterialHandle material, MeshHandle mesh, byte subLayer = 0, short sortOrder = 0)
            => Create(new RenderTargetHandle((byte)target), material, mesh, subLayer, sortOrder);

        /// <summary>基于共享静态网格与变换节点句柄创建持久化渲染实例，释放时自动回收代理实例而不销毁共享网格。</summary>
        public RenderInstanceHandle CreateStatic(RenderTargetHandle target, MaterialHandle material, MeshHandle sharedStaticMesh, TransformHandle transformNodeHandle,
            byte subLayer = 0, short sortOrder = 0)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !material.IsValid || !sharedStaticMesh.IsValid)
                return RenderInstanceHandle.Invalid;

            MeshHandle meshHandle = RenderManager.Meshes.AcquireStaticInstance(sharedStaticMesh, transformNodeHandle);
            if (!meshHandle.IsValid)
                return RenderInstanceHandle.Invalid;

            try
            {
                RenderInstanceHandle handle = CreateCore(target, material, meshHandle, subLayer, sortOrder, ownsStaticInstance: true);
                if (!handle.IsValid)
                    RenderManager.Meshes.ReleaseStaticInstance(meshHandle);
                return handle;
            }
            catch
            {
                RenderManager.Meshes.ReleaseStaticInstance(meshHandle);
                throw;
            }
        }

        /// <summary>向内置渲染目标基于共享静态网格与变换节点句柄创建持久化渲染实例。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RenderInstanceHandle CreateStatic(BuiltInRenderTarget target, MaterialHandle material, MeshHandle sharedStaticMesh, TransformHandle transformNodeHandle,
            byte subLayer = 0, short sortOrder = 0)
            => CreateStatic(new RenderTargetHandle((byte)target), material, sharedStaticMesh, transformNodeHandle, subLayer, sortOrder);

        /// <summary>基于共享静态网格与局部静态变换创建持久化渲染实例，释放时自动回收代理实例而不销毁共享网格。</summary>
        public RenderInstanceHandle CreateStatic(RenderTargetHandle target, MaterialHandle material, MeshHandle sharedStaticMesh, Transform3D localTransform,
            byte subLayer = 0, short sortOrder = 0)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !material.IsValid || !sharedStaticMesh.IsValid)
                return RenderInstanceHandle.Invalid;

            MeshHandle meshHandle = RenderManager.Meshes.AcquireStaticInstance(sharedStaticMesh, localTransform);
            if (!meshHandle.IsValid)
                return RenderInstanceHandle.Invalid;

            try
            {
                RenderInstanceHandle handle = CreateCore(target, material, meshHandle, subLayer, sortOrder, ownsStaticInstance: true);
                if (!handle.IsValid)
                    RenderManager.Meshes.ReleaseStaticInstance(meshHandle);
                return handle;
            }
            catch
            {
                RenderManager.Meshes.ReleaseStaticInstance(meshHandle);
                throw;
            }
        }

        /// <summary>向内置渲染目标基于共享静态网格与局部静态变换创建持久化渲染实例。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RenderInstanceHandle CreateStatic(BuiltInRenderTarget target, MaterialHandle material, MeshHandle sharedStaticMesh, Transform3D localTransform,
            byte subLayer = 0, short sortOrder = 0)
            => CreateStatic(new RenderTargetHandle((byte)target), material, sharedStaticMesh, localTransform, subLayer, sortOrder);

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

        /// <summary>直接获取句柄对应的渲染实例；无效或已释放时抛出异常。</summary>
        public RenderInstance Get(RenderInstanceHandle handle)
        {
            if (TryGet(handle, out RenderInstance? instance))
                return instance;

            throw new InvalidOperationException($"无效或已释放的 RenderInstanceHandle: {handle}");
        }

        /// <summary>释放指定句柄对应的渲染实例并回收其独占资源（幂等）。</summary>
        public void Release(RenderInstanceHandle handle)
        {
            if (!handle.IsValid)
                return;

            MaterialHandle ownedMaterial;
            MeshHandle ownedStaticInstanceMesh;

            lock (_lock)
            {
                ushort idx = handle.Index;
                if (idx > _highWaterMark || idx >= _slots.Length)
                    return;

                ref Slot slot = ref _slots[idx];
                RenderInstance? inst = slot.Instance;
                if (inst is null || slot.Generation != handle.Generation)
                    return;

                // O(1) Swap-Remove 紧凑数组并同步尾元素 DenseIndex，SetCount(clearReferences: true) 清除尾部引用防止 GC 滞留
                int denseIdx = slot.DenseIndex;
                int lastIdx = _denseInstances.Count - 1;
                if (denseIdx != lastIdx)
                {
                    RenderInstance moved = _denseInstances[lastIdx];
                    _denseInstances[denseIdx] = moved;
                    _slots[moved.Handle.Index].DenseIndex = denseIdx;
                }

                _denseInstances.SetCount(lastIdx, clearReferences: true);

                // 推进槽位代际（跳过 0）并压回空闲栈，递增代际防止旧句柄复用误命中
                slot.Instance = null;
                slot.DenseIndex = -1;
                slot.Generation = NextGeneration(slot.Generation);
                _freeSlots.Add(idx);

                inst.DetachOwnedResourcesAndResetForPool(out ownedMaterial, out ownedStaticInstanceMesh);
                _pool.Return(inst);
            }

            // 锁外释放独占材质与静态网格代理，严禁跨模块嵌套锁
            ReleaseDetachedResources(ownedMaterial, ownedStaticInstanceMesh);
        }

        /// <summary>释放全部当前活跃实例及其独占资源，递增代际防止旧句柄复用误命中。</summary>
        public void Clear()
        {
            List<PendingResourceRelease>? pendingReleases = null;

            lock (_lock)
            {
                int count = _denseInstances.Count;
                if (count > 0)
                {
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

                        inst.DetachOwnedResourcesAndResetForPool(out MaterialHandle ownedMaterial, out MeshHandle ownedStaticInstanceMesh);
                        if (ownedMaterial.IsValid || ownedStaticInstanceMesh.IsValid)
                        {
                            pendingReleases ??= new List<PendingResourceRelease>();
                            pendingReleases.Add(new PendingResourceRelease(ownedMaterial, ownedStaticInstanceMesh));
                        }

                        _pool.Return(inst);
                    }

                    _denseInstances.Clear(clearReferences: true);
                }

                Volatile.Write(ref _epoch, _epoch + 1);
            }

            // 锁外逐个释放独占材质与静态网格代理，避免跨模块嵌套锁；无 owned 资源时保持 0 字节分配
            if (pendingReleases is not null)
            {
                for (int i = 0; i < pendingReleases.Count; i++)
                {
                    PendingResourceRelease item = pendingReleases[i];
                    ReleaseDetachedResources(item.Material, item.StaticInstanceMesh);
                }
            }
        }

        internal void SubmitAll(RenderCommandModule commands)
        {
            if (Main.dedServ || RenderManager.IsUnloading)
                return;

            // 锁序严格单向：Instances._lock -> Commands._lock，避免与 Clear/Unload 并发遍历产生竞态
            lock (_lock)
            {
                if (RenderManager.IsUnloading)
                    return;

                ReadOnlySpan<RenderInstance> active = _denseInstances.AsReadOnlySpan();
                for (int i = 0; i < active.Length; i++)
                {
                    RenderInstance inst = active[i];
                    if (!inst.Visible || !inst.Material.IsValid || !inst.Mesh.IsValid)
                        continue;

                    commands.Submit(inst.Target, inst.Material, inst.Mesh, inst.SubLayer, inst.SortOrder);
                }
            }
        }

        internal void Unload()
        {
            lock (_lock)
            {
                Volatile.Write(ref _epoch, _epoch + 1);

                ReadOnlySpan<RenderInstance> active = _denseInstances.AsReadOnlySpan();
                for (int i = 0; i < active.Length; i++)
                    active[i].ResetForPool();

                _denseInstances.Clear(clearReferences: true);
                _freeSlots.Clear(clearReferences: false);
                _pool.Clear();

                int clearLen = Math.Min(_highWaterMark + 1, _slots.Length);
                if (clearLen > 0)
                    Array.Clear(_slots, 0, clearLen);

                _highWaterMark = 0;
            }
        }

        private RenderInstanceHandle CreateCore(RenderTargetHandle target, MaterialHandle material, MeshHandle mesh, byte subLayer, short sortOrder, bool ownsStaticInstance)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !material.IsValid || !mesh.IsValid)
                return RenderInstanceHandle.Invalid;

            lock (_lock)
            {
                if (RenderManager.IsUnloading)
                    return RenderInstanceHandle.Invalid;

                ushort idx = 0;
                bool allocatedFromFree = false;
                int prevHighWaterMark = _highWaterMark;
                RenderInstance? inst = null;

                try
                {
                    idx = AllocateSlot(out ushort gen, out allocatedFromFree);
                    _denseInstances.EnsureCapacity(_denseInstances.Count + 1);
                    inst = _pool.Rent();

                    var handle = new RenderInstanceHandle(idx, gen);
                    inst.Initialize(handle, target, material, mesh, subLayer, sortOrder, ownsStaticInstance);

                    int denseIdx = _denseInstances.Add(in inst);
                    ref Slot slot = ref _slots[idx];
                    slot.Generation = gen;
                    slot.DenseIndex = denseIdx;
                    slot.Instance = inst;
                    return handle;
                }
                catch
                {
                    if (inst is not null)
                    {
                        inst.ResetForPool();
                        _pool.Return(inst);
                    }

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

        private static void ReleaseDetachedResources(MaterialHandle ownedMaterial, MeshHandle ownedStaticInstanceMesh)
        {
            if (ownedMaterial.IsValid)
                RenderManager.Materials.Release(ownedMaterial);

            if (ownedStaticInstanceMesh.IsValid)
                RenderManager.Meshes.ReleaseStaticInstance(ownedStaticInstanceMesh);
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
