#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation;

namespace Apotheosis.Runtime.Entities
{
    /// <summary>按槽位保存实体快照并管理 2 周期墓碑保留倒计时。</summary>
    internal sealed class EntitySnapshotStore<TSnapshot>
        where TSnapshot : struct
    {
        private const byte TombstoneRetentionSteps = 2;

        private readonly List<ushort> _tombstoneSlots = new(64);
        private TSnapshot[] _snapshots;
        private byte[] _tombstoneTicksLeft;

        public EntitySnapshotStore(int initialCapacity)
        {
            _snapshots = new TSnapshot[initialCapacity];
            _tombstoneTicksLeft = new byte[initialCapacity];
        }

        public int TombstoneCount
        {
            get
            {
                return _tombstoneSlots.Count;
            }
        }

        public void EnsureCapacity(int newCapacity)
        {
            if (newCapacity > _snapshots.Length)
            {
                Array.Resize(ref _snapshots, newCapacity);
                Array.Resize(ref _tombstoneTicksLeft, newCapacity);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ResetForAlive(ushort slot, in TSnapshot snapshot)
        {
            _snapshots[slot] = snapshot;
            _tombstoneTicksLeft[slot] = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetSnapshot(ushort slot, in TSnapshot snapshot)
        {
            _snapshots[slot] = snapshot;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TSnapshot GetSnapshot(ushort slot)
        {
            return _snapshots[slot];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnterTombstone(ushort slot)
        {
            _tombstoneTicksLeft[slot] = TombstoneRetentionSteps;
            _tombstoneSlots.Add(slot);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryExpireTombstoneAt(int listIndex, out ushort expiredSlot)
        {
            ushort slot = _tombstoneSlots[listIndex];
            if (_tombstoneTicksLeft[slot] > 1)
            {
                _tombstoneTicksLeft[slot]--;
                expiredSlot = RuntimeConstants.IndexNone;
                return false;
            }

            _tombstoneTicksLeft[slot] = 0;
            _snapshots[slot] = default;

            int last = _tombstoneSlots.Count - 1;
            if (listIndex != last)
            {
                _tombstoneSlots[listIndex] = _tombstoneSlots[last];
            }

            _tombstoneSlots.RemoveAt(last);
            expiredSlot = slot;
            return true;
        }

        public void Clear(int clearLimit)
        {
            int limit = Math.Min(clearLimit, _snapshots.Length - 1);
            if (limit > 0)
            {
                Array.Clear(_snapshots, 1, limit);
                Array.Clear(_tombstoneTicksLeft, 1, limit);
            }

            _tombstoneSlots.Clear();
        }
    }
}
