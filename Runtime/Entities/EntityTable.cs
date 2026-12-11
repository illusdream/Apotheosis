#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation;

namespace Apotheosis.Runtime.Entities
{
    /// <summary>实体句柄当前对应的槽位状态。</summary>
    public enum EntityHandleState : byte
    {
        /// <summary>句柄无效、未分配或已超过墓碑保留期回收。</summary>
        Invalid = 0,

        /// <summary>对应实体当前存活。</summary>
        Alive = 1,

        /// <summary>对应实体已消亡，处于墓碑快照保留期。</summary>
        Tombstone = 2
    }

    /// <summary>供 Projectile 与 NPC 共用的懒分配实体槽位总控表，协调活体追踪与墓碑快照存储。</summary>
    internal sealed class EntityTable<TEntity, TSnapshot>
        where TEntity : class
        where TSnapshot : struct
    {
        private struct SlotMeta
        {
            public ushort Generation;
            public EntityHandleState State;
        }

        private readonly EntityLiveTracker<TEntity> _liveTracker;
        private readonly EntitySnapshotStore<TSnapshot> _snapshots;
        private readonly Stack<ushort> _freeSlots = new(64);
        private readonly Func<TEntity, TSnapshot> _createSnapshot;
        private SlotMeta[] _slots;
        private int _highWaterMark;

        public EntityTable(
            int maxEntities,
            Func<TEntity?[]> getEntities,
            Func<TEntity, int> getWhoAmI,
            Func<TEntity, bool> isActive,
            Func<TEntity, long> getIdentity,
            Func<TEntity, TSnapshot> createSnapshot,
            int initialCapacity = 64)
        {
            int capacity = Math.Clamp(initialCapacity, 16, ushort.MaxValue + 1);
            _slots = new SlotMeta[capacity];
            _liveTracker = new EntityLiveTracker<TEntity>(maxEntities, capacity, getEntities, getWhoAmI, isActive, getIdentity);
            _snapshots = new EntitySnapshotStore<TSnapshot>(capacity);
            _createSnapshot = createSnapshot;
        }

        internal int AliveCount
        {
            get
            {
                return _liveTracker.AliveCount;
            }
        }

        internal int TombstoneCount
        {
            get
            {
                return _snapshots.TombstoneCount;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ushort NextGeneration(ushort current)
        {
            ushort next = unchecked((ushort)(current + 1));
            return next == RuntimeConstants.IndexNone
                ? RuntimeConstants.InitialGeneration
                : next;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetOrAllocate(TEntity? entity, out ushort slot, out ushort generation)
        {
            slot = RuntimeConstants.IndexNone;
            generation = RuntimeConstants.IndexNone;
            if (!_liveTracker.TryValidateActive(entity, out int whoAmI, out long identity))
            {
                return false;
            }

            if (_liveTracker.IsKilledEntity(whoAmI, entity, identity))
            {
                return false;
            }

            _liveTracker.ClearKilledMarkerIfDifferent(whoAmI, entity, identity);

            ushort existing = _liveTracker.GetMappedSlot(whoAmI);
            if (existing != RuntimeConstants.IndexNone)
            {
                ref readonly SlotMeta meta = ref _slots[existing];
                if (meta.State == EntityHandleState.Alive
                    && _liveTracker.MatchesBound(existing, entity, identity))
                {
                    slot = existing;
                    generation = meta.Generation;
                    return true;
                }

                // 同槽位已换新实体：保留旧缓存快照转墓碑并解绑，再为新实体分配新槽
                _liveTracker.ClearMappedSlot(whoAmI);
                TransitionToTombstone(existing);
            }

            return TryAllocateSlow(entity, whoAmI, identity, out slot, out generation);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetExisting(TEntity? entity, out ushort slot, out ushort generation)
        {
            slot = RuntimeConstants.IndexNone;
            generation = RuntimeConstants.IndexNone;
            if (!_liveTracker.TryValidateActive(entity, out int whoAmI, out long identity))
            {
                return false;
            }

            if (_liveTracker.IsKilledEntity(whoAmI, entity, identity))
            {
                return false;
            }

            ushort existing = _liveTracker.GetMappedSlot(whoAmI);
            if (existing == RuntimeConstants.IndexNone)
            {
                return false;
            }

            ref readonly SlotMeta meta = ref _slots[existing];
            if (meta.State != EntityHandleState.Alive
                || !_liveTracker.MatchesBound(existing, whoAmI, entity, identity))
            {
                return false;
            }

            slot = existing;
            generation = meta.Generation;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityHandleState GetState(ushort slot, ushort generation)
        {
            if (slot == RuntimeConstants.IndexNone
                || generation == RuntimeConstants.IndexNone
                || (uint)slot >= (uint)_slots.Length)
            {
                return EntityHandleState.Invalid;
            }

            ref readonly SlotMeta meta = ref _slots[slot];
            if (meta.Generation != generation)
            {
                return EntityHandleState.Invalid;
            }

            if (meta.State == EntityHandleState.Alive)
            {
                return _liveTracker.IsLiveBound(slot, out _)
                    ? EntityHandleState.Alive
                    : EntityHandleState.Tombstone;
            }

            return meta.State;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetLive(ushort slot, ushort generation, [NotNullWhen(true)] out TEntity? entity)
        {
            if (slot != RuntimeConstants.IndexNone
                && generation != RuntimeConstants.IndexNone
                && (uint)slot < (uint)_slots.Length)
            {
                ref readonly SlotMeta meta = ref _slots[slot];
                if (meta.Generation == generation
                    && meta.State == EntityHandleState.Alive
                    && _liveTracker.IsLiveBound(slot, out entity))
                {
                    return true;
                }
            }

            entity = null;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetSnapshot(ushort slot, ushort generation, out TSnapshot snapshot)
        {
            if (slot != RuntimeConstants.IndexNone
                && generation != RuntimeConstants.IndexNone
                && (uint)slot < (uint)_slots.Length)
            {
                ref readonly SlotMeta meta = ref _slots[slot];
                if (meta.Generation == generation)
                {
                    if (meta.State == EntityHandleState.Alive)
                    {
                        snapshot = _liveTracker.IsLiveBound(slot, out TEntity? live)
                            ? _createSnapshot(live)
                            : _snapshots.GetSnapshot(slot);
                        return true;
                    }

                    if (meta.State == EntityHandleState.Tombstone)
                    {
                        snapshot = _snapshots.GetSnapshot(slot);
                        return true;
                    }
                }
            }

            snapshot = default;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnEntityKill(TEntity? entity)
        {
            if (!_liveTracker.TryValidateInMainArray(entity, out int whoAmI, out long identity))
            {
                return;
            }

            // 记录已进入 OnKill 的实体身份，阻止同次死亡后续钩子在 active 归零前新建活槽
            _liveTracker.RecordKilledEntity(whoAmI, entity, identity);

            ushort slot = _liveTracker.GetMappedSlot(whoAmI);
            if (slot == RuntimeConstants.IndexNone)
            {
                return;
            }

            if (_slots[slot].State == EntityHandleState.Alive
                && _liveTracker.MatchesBound(slot, entity, identity))
            {
                _snapshots.SetSnapshot(slot, _createSnapshot(entity));
            }

            _liveTracker.ClearMappedSlot(whoAmI);
            TransitionToTombstone(slot);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnEntitySpawn(TEntity? entity)
        {
            if (!_liveTracker.TryValidateInMainArray(entity, out int whoAmI, out long identity))
            {
                return;
            }

            _liveTracker.ClearKilledMarkerIfDifferent(whoAmI, entity, identity);

            ushort oldSlot = _liveTracker.GetMappedSlot(whoAmI);
            if (oldSlot == RuntimeConstants.IndexNone)
            {
                return;
            }

            // 若 Mod*.OnSpawn 或更早钩子已为本次新生实体分配句柄，幂等早退
            if (_slots[oldSlot].State == EntityHandleState.Alive
                && _liveTracker.MatchesBound(oldSlot, entity, identity))
            {
                return;
            }

            // 保留旧槽位缓存快照，禁止新实体数据污染旧句柄
            _liveTracker.ClearMappedSlot(whoAmI);
            TransitionToTombstone(oldSlot);
        }

        public void StepFrameEnd()
        {
            TEntity?[] entities = _liveTracker.GetEntitiesSnapshot();

            // 先巡检活槽，再递减回收墓碑，最后清理死亡标记，保证上半帧 OnKill 与静默失活的保留周期一致
            for (int i = _liveTracker.AliveCount - 1; i >= 0; i--)
            {
                if (_liveTracker.TryInspectAliveAt(i, entities, out ushort slot, out TEntity? liveEntity))
                {
                    _snapshots.SetSnapshot(slot, _createSnapshot(liveEntity));
                    continue;
                }

                TransitionToTombstone(slot);
            }

            for (int i = _snapshots.TombstoneCount - 1; i >= 0; i--)
            {
                if (_snapshots.TryExpireTombstoneAt(i, out ushort slot))
                {
                    RecycleExpiredSlot(slot);
                }
            }

            _liveTracker.PruneKilledMarkers(entities);
        }

        public void Clear()
        {
            int limit = Math.Min(_highWaterMark, _slots.Length - 1);
            for (int i = 1; i <= limit; i++)
            {
                ref SlotMeta meta = ref _slots[i];
                if (meta.State != EntityHandleState.Invalid)
                {
                    meta.Generation = NextGeneration(meta.Generation);
                }

                meta.State = EntityHandleState.Invalid;
            }

            _liveTracker.Clear(limit);
            _snapshots.Clear(limit);
            _freeSlots.Clear();
            _highWaterMark = 0;
        }

        private bool TryAllocateSlow(TEntity entity, int whoAmI, long identity, out ushort slot, out ushort generation)
        {
            if (!_freeSlots.TryPop(out slot))
            {
                int next = _highWaterMark + 1;
                if (next > ushort.MaxValue)
                {
                    slot = RuntimeConstants.IndexNone;
                    generation = RuntimeConstants.IndexNone;
                    return false;
                }

                EnsureCapacity(next);
                _highWaterMark = next;
                slot = (ushort)next;
            }

            ref SlotMeta meta = ref _slots[slot];
            if (meta.Generation == RuntimeConstants.IndexNone)
            {
                meta.Generation = RuntimeConstants.InitialGeneration;
            }

            meta.State = EntityHandleState.Alive;
            _liveTracker.Bind(slot, whoAmI, entity, identity);
            _snapshots.ResetForAlive(slot, _createSnapshot(entity));
            generation = meta.Generation;
            return true;
        }

        private void EnsureCapacity(int requiredSlot)
        {
            if (requiredSlot < _slots.Length)
            {
                return;
            }

            int newCapacity = Math.Min(ushort.MaxValue + 1, _slots.Length * 2);
            if (newCapacity <= requiredSlot)
            {
                newCapacity = Math.Min(ushort.MaxValue + 1, requiredSlot + 1);
            }

            Array.Resize(ref _slots, newCapacity);
            _liveTracker.EnsureCapacity(newCapacity);
            _snapshots.EnsureCapacity(newCapacity);
        }

        private void TransitionToTombstone(ushort slot)
        {
            ref SlotMeta meta = ref _slots[slot];
            if (meta.State != EntityHandleState.Alive)
            {
                return;
            }

            _liveTracker.Unbind(slot);
            meta.State = EntityHandleState.Tombstone;
            _snapshots.EnterTombstone(slot);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void RecycleExpiredSlot(ushort slot)
        {
            ref SlotMeta meta = ref _slots[slot];
            meta.State = EntityHandleState.Invalid;
            meta.Generation = NextGeneration(meta.Generation);
            _freeSlots.Push(slot);
        }
    }
}
