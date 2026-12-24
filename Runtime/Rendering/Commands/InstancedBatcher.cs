#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Terraria;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Rendering.Commands
{
    /// <summary>通用硬件实例化合批器，按渲染时机、排序前缀与基础网格聚拢实例并池化受保护的 <see cref="InstancedMesh"/>。</summary>
    public sealed class InstancedBatcher : IRenderBatcher, ILoadable
    {
        private const int MaxIdleSlots = 512;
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

        private sealed class TimingBucket
        {
            public readonly Dictionary<BatchKey, int> ActiveMap = new();
            public readonly List<BatchSlot> ActiveSlots = new();
        }

        private readonly object _lock = new();
        private readonly TimingBucket[] _buckets;
        private readonly BoundedObjectPool<BatchSlot> _idleSlots = new(32, MaxIdleSlots);
        private readonly List<BatchSlot> _usedThisFrame = new(32);
        private readonly List<BatchSlot> _submitScratch = new(32);
        private volatile bool _unloaded;

        /// <summary>当前模组加载周期内的全局默认实例。</summary>
        public static InstancedBatcher? Instance { get; private set; }

        public InstancedBatcher()
        {
            _buckets = new TimingBucket[RenderTimingConstants.Count];
            for (int i = 0; i < _buckets.Length; i++)
                _buckets[i] = new TimingBucket();
        }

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
                for (int i = 0; i < _buckets.Length; i++)
                {
                    TimingBucket bucket = _buckets[i];
                    for (int j = 0; j < bucket.ActiveSlots.Count; j++)
                        ReleaseSlotForUnloadLocked(bucket.ActiveSlots[j], unloading);

                    bucket.ActiveSlots.Clear();
                    bucket.ActiveMap.Clear();
                }

                for (int i = 0; i < _usedThisFrame.Count; i++)
                    ReleaseSlotForUnloadLocked(_usedThisFrame[i], unloading);

                _usedThisFrame.Clear();

                while (_idleSlots.TryPop(out BatchSlot idle))
                    ReleaseSlotForUnloadLocked(idle, unloading);
            }
        }

        /// <summary>提交单条硬件实例化绘制数据并自动聚拢合批。</summary>
        public void Submit(RenderTargetHandle target, MaterialHandle material, MeshHandle baseMesh, in InstanceData instance, byte subLayer = 0, short sortOrder = 0)
        {
            if (_unloaded || Main.dedServ || RenderManager.IsUnloading || !material.IsValid || !baseMesh.IsValid)
                return;

            if (!RenderManager.Targets.TryGetTiming(target, out RenderTiming timing))
                return;

            ulong prefix = RenderCommand.PackSpriteBucketKey(target, subLayer, sortOrder, material);
            var key = new BatchKey(prefix, baseMesh);

            lock (_lock)
            {
                if (_unloaded || RenderManager.IsUnloading)
                    return;

                TimingBucket bucket = _buckets[(int)timing];
                if (!bucket.ActiveMap.TryGetValue(key, out int slotIndex))
                {
                    if (!TryAcquireSlotLocked(in key, out BatchSlot slot))
                        return;

                    slotIndex = bucket.ActiveSlots.Count;
                    bucket.ActiveSlots.Add(slot);
                    bucket.ActiveMap[key] = slotIndex;
                }

                bucket.ActiveSlots[slotIndex].Mesh.Add(in instance);
            }
        }

        /// <summary>向内置渲染目标提交单条硬件实例化绘制数据并自动聚拢合批。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Submit(BuiltInRenderTarget target, MaterialHandle material, MeshHandle baseMesh, in InstanceData instance, byte subLayer = 0, short sortOrder = 0)
            => Submit(new RenderTargetHandle((byte)target), material, baseMesh, in instance, subLayer, sortOrder);

        /// <inheritdoc />
        public void Submit(RenderTiming timing, RenderCommandModule commands)
        {
            if (_unloaded || Main.dedServ || RenderManager.IsUnloading)
                return;

            _submitScratch.Clear();
            lock (_lock)
            {
                if (_unloaded || RenderManager.IsUnloading)
                    return;

                TimingBucket bucket = _buckets[(int)timing];
                int count = bucket.ActiveSlots.Count;
                if (count == 0)
                    return;

                for (int i = 0; i < count; i++)
                {
                    BatchSlot slot = bucket.ActiveSlots[i];
                    _submitScratch.Add(slot);
                    _usedThisFrame.Add(slot);
                }

                bucket.ActiveSlots.Clear();
                bucket.ActiveMap.Clear();
            }

            // 锁外向命令模块提交，杜绝与 CommandBucket.Lock 嵌套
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
                for (int i = 0; i < _buckets.Length; i++)
                {
                    TimingBucket bucket = _buckets[i];
                    for (int j = 0; j < bucket.ActiveSlots.Count; j++)
                        RecycleSlotLocked(bucket.ActiveSlots[j], unloading);

                    bucket.ActiveSlots.Clear();
                    bucket.ActiveMap.Clear();
                }

                for (int i = 0; i < _usedThisFrame.Count; i++)
                    RecycleSlotLocked(_usedThisFrame[i], unloading);

                _usedThisFrame.Clear();

                if (unloading)
                {
                    while (_idleSlots.TryPop(out BatchSlot idle))
                        idle.Mesh.ResetForPool(default);
                }
            }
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
