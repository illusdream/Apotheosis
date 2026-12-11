#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation;

namespace Apotheosis.Runtime.Entities
{
    /// <summary>追踪原版实体数组映射、活槽绑定身份与 OnKill 同帧防重分配标记。</summary>
    internal sealed class EntityLiveTracker<TEntity>
        where TEntity : class
    {
        private struct LiveEntry
        {
            public TEntity? BoundEntity;
            public long EntityIdentity;
            public int WhoAmI;
            public int AliveListIndex;
        }

        private readonly ushort[] _whoAmIToSlot;
        private readonly TEntity?[] _killedEntity;
        private readonly long[] _killedIdentity;
        private readonly bool[] _killedTracked;
        private readonly List<int> _killedIndices = new(16);
        private readonly List<ushort> _aliveSlots = new(64);
        private readonly Func<TEntity?[]> _getEntities;
        private readonly Func<TEntity, int> _getWhoAmI;
        private readonly Func<TEntity, bool> _isActive;
        private readonly Func<TEntity, long> _getIdentity;
        private LiveEntry[] _entries;

        public EntityLiveTracker(
            int maxEntities,
            int initialCapacity,
            Func<TEntity?[]> getEntities,
            Func<TEntity, int> getWhoAmI,
            Func<TEntity, bool> isActive,
            Func<TEntity, long> getIdentity)
        {
            _whoAmIToSlot = new ushort[maxEntities];
            _killedEntity = new TEntity?[maxEntities];
            _killedIdentity = new long[maxEntities];
            _killedTracked = new bool[maxEntities];
            _entries = new LiveEntry[initialCapacity];
            _getEntities = getEntities;
            _getWhoAmI = getWhoAmI;
            _isActive = isActive;
            _getIdentity = getIdentity;
        }

        public int AliveCount
        {
            get
            {
                return _aliveSlots.Count;
            }
        }

        public void EnsureCapacity(int newCapacity)
        {
            if (newCapacity > _entries.Length)
            {
                Array.Resize(ref _entries, newCapacity);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TEntity?[] GetEntitiesSnapshot()
        {
            return _getEntities();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryValidateActive([NotNullWhen(true)] TEntity? entity, out int whoAmI, out long identity)
        {
            if (entity is null || !_isActive(entity))
            {
                whoAmI = RuntimeConstants.InvalidIndex;
                identity = 0;
                return false;
            }

            return TryValidateInMainArray(entity, out whoAmI, out identity);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryValidateInMainArray([NotNullWhen(true)] TEntity? entity, out int whoAmI, out long identity)
        {
            if (entity is null)
            {
                whoAmI = RuntimeConstants.InvalidIndex;
                identity = 0;
                return false;
            }

            int index = _getWhoAmI(entity);
            TEntity?[] entities = _getEntities();
            if ((uint)index >= (uint)_whoAmIToSlot.Length
                || (uint)index >= (uint)entities.Length
                || !ReferenceEquals(entities[index], entity))
            {
                whoAmI = RuntimeConstants.InvalidIndex;
                identity = 0;
                return false;
            }

            whoAmI = index;
            identity = _getIdentity(entity);
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ushort GetMappedSlot(int whoAmI)
        {
            return _whoAmIToSlot[whoAmI];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ClearMappedSlot(int whoAmI)
        {
            _whoAmIToSlot[whoAmI] = RuntimeConstants.IndexNone;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MatchesBound(ushort slot, TEntity entity, long identity)
        {
            ref readonly LiveEntry entry = ref _entries[slot];
            return ReferenceEquals(entry.BoundEntity, entity) && entry.EntityIdentity == identity;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MatchesBound(ushort slot, int whoAmI, TEntity entity, long identity)
        {
            ref readonly LiveEntry entry = ref _entries[slot];
            return entry.WhoAmI == whoAmI
                && ReferenceEquals(entry.BoundEntity, entity)
                && entry.EntityIdentity == identity;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Bind(ushort slot, int whoAmI, TEntity entity, long identity)
        {
            ref LiveEntry entry = ref _entries[slot];
            entry.WhoAmI = whoAmI;
            entry.BoundEntity = entity;
            entry.EntityIdentity = identity;
            entry.AliveListIndex = _aliveSlots.Count;

            _aliveSlots.Add(slot);
            _whoAmIToSlot[whoAmI] = slot;
        }

        public void Unbind(ushort slot)
        {
            ref LiveEntry entry = ref _entries[slot];
            int whoAmI = entry.WhoAmI;
            if ((uint)whoAmI < (uint)_whoAmIToSlot.Length && _whoAmIToSlot[whoAmI] == slot)
            {
                _whoAmIToSlot[whoAmI] = RuntimeConstants.IndexNone;
            }

            int idx = entry.AliveListIndex;
            int last = _aliveSlots.Count - 1;
            if ((uint)idx < (uint)_aliveSlots.Count)
            {
                if (idx != last)
                {
                    ushort moved = _aliveSlots[last];
                    _aliveSlots[idx] = moved;
                    _entries[moved].AliveListIndex = idx;
                }

                _aliveSlots.RemoveAt(last);
            }

            entry.AliveListIndex = RuntimeConstants.InvalidIndex;
            entry.WhoAmI = RuntimeConstants.InvalidIndex;
            entry.BoundEntity = null;
            entry.EntityIdentity = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsLiveBound(ushort slot, [NotNullWhen(true)] out TEntity? entity)
        {
            ref readonly LiveEntry entry = ref _entries[slot];
            int whoAmI = entry.WhoAmI;
            TEntity?[] entities = _getEntities();
            if ((uint)whoAmI < (uint)entities.Length
                && (uint)whoAmI < (uint)_whoAmIToSlot.Length
                && _whoAmIToSlot[whoAmI] == slot)
            {
                TEntity? candidate = entities[whoAmI];
                if (candidate is not null
                    && _isActive(candidate)
                    && ReferenceEquals(entry.BoundEntity, candidate)
                    && entry.EntityIdentity == _getIdentity(candidate))
                {
                    entity = candidate;
                    return true;
                }
            }

            entity = null;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryInspectAliveAt(int listIndex, TEntity?[] entities, out ushort slot, [NotNullWhen(true)] out TEntity? liveEntity)
        {
            slot = _aliveSlots[listIndex];
            ref readonly LiveEntry entry = ref _entries[slot];
            int whoAmI = entry.WhoAmI;
            TEntity? entity = (uint)whoAmI < (uint)entities.Length
                ? entities[whoAmI]
                : null;

            if (entity is not null
                && _isActive(entity)
                && (uint)whoAmI < (uint)_whoAmIToSlot.Length
                && _whoAmIToSlot[whoAmI] == slot
                && ReferenceEquals(entry.BoundEntity, entity)
                && entry.EntityIdentity == _getIdentity(entity))
            {
                liveEntity = entity;
                return true;
            }

            liveEntity = null;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsKilledEntity(int whoAmI, TEntity entity, long identity)
        {
            TEntity? killed = _killedEntity[whoAmI];
            return killed is not null
                && ReferenceEquals(killed, entity)
                && _killedIdentity[whoAmI] == identity;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RecordKilledEntity(int whoAmI, TEntity entity, long identity)
        {
            _killedEntity[whoAmI] = entity;
            _killedIdentity[whoAmI] = identity;
            if (!_killedTracked[whoAmI])
            {
                _killedTracked[whoAmI] = true;
                _killedIndices.Add(whoAmI);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ClearKilledMarkerIfDifferent(int whoAmI, TEntity entity, long identity)
        {
            TEntity? killed = _killedEntity[whoAmI];
            if (killed is not null
                && (!ReferenceEquals(killed, entity) || _killedIdentity[whoAmI] != identity))
            {
                _killedEntity[whoAmI] = null;
                _killedIdentity[whoAmI] = 0;
            }
        }

        public void PruneKilledMarkers(TEntity?[] entities)
        {
            for (int i = _killedIndices.Count - 1; i >= 0; i--)
            {
                int whoAmI = _killedIndices[i];
                TEntity? killed = _killedEntity[whoAmI];
                TEntity? current = (uint)whoAmI < (uint)entities.Length
                    ? entities[whoAmI]
                    : null;
                if (killed is not null
                    && current is not null
                    && _isActive(current)
                    && ReferenceEquals(killed, current)
                    && _killedIdentity[whoAmI] == _getIdentity(current))
                {
                    continue;
                }

                _killedEntity[whoAmI] = null;
                _killedIdentity[whoAmI] = 0;
                _killedTracked[whoAmI] = false;

                int last = _killedIndices.Count - 1;
                if (i != last)
                {
                    _killedIndices[i] = _killedIndices[last];
                }

                _killedIndices.RemoveAt(last);
            }
        }

        public void Clear(int clearLimit)
        {
            int limit = Math.Min(clearLimit, _entries.Length - 1);
            for (int i = 1; i <= limit; i++)
            {
                ref LiveEntry entry = ref _entries[i];
                entry.WhoAmI = RuntimeConstants.InvalidIndex;
                entry.AliveListIndex = RuntimeConstants.InvalidIndex;
                entry.BoundEntity = null;
                entry.EntityIdentity = 0;
            }

            Array.Clear(_whoAmIToSlot);
            Array.Clear(_killedEntity);
            Array.Clear(_killedIdentity);
            Array.Clear(_killedTracked);
            _killedIndices.Clear();
            _aliveSlots.Clear();
        }
    }
}
