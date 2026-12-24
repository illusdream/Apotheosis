#nullable enable

using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Collections;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    internal interface IProjectileModifierChannel
    {
        int Count { get; }
        bool IsEmpty { get; }
        bool ContainsHandle(ProjectileModifierHandle handle);
        bool Remove(ProjectileModifierHandle handle);
        void Clear();
        void Tick(ulong currentTick);
    }

    internal sealed class ProjectileModifierChannel<TData> : IProjectileModifierChannel where TData : struct
    {
        private ValueBuffer<ProjectileModifierSlot<TData>> _slots = new(initialCapacity: 0, defaultGrowCapacity: 4);

        public int Count => _slots.Count;
        public bool IsEmpty => _slots.Count == 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ref ProjectileModifierSlot<TData> GetSlotRef(int index) => ref _slots[index];
        public void Add(in TData data, int durationTicks, int shots) => AddWithHandle(ProjectileModifierHandle.Invalid, in data, durationTicks, shots);
        public bool ContainsHandle(ProjectileModifierHandle handle) => FindHandleIndex(handle) >= 0;
        public void Clear() => _slots.Clear();

        public bool TryGet(ProjectileModifierHandle handle, ulong currentTick, out ProjectileModifierSlot<TData> slot)
        {
            int idx = FindHandleIndex(handle);
            if (idx >= 0 && !IsExpired(in _slots[idx], currentTick))
            {
                slot = _slots[idx];
                return true;
            }

            slot = default;
            return false;
        }

        public bool TryRefresh(ProjectileModifierHandle handle, in TData data, int durationTicks, int shots)
        {
            int idx = FindHandleIndex(handle);
            if (idx < 0) return false;
            WriteSlot(ref _slots[idx], handle, in data, durationTicks, shots);
            return true;
        }

        public void AddWithHandle(ProjectileModifierHandle handle, in TData data, int durationTicks, int shots)
        {
            if (durationTicks != 0 && shots != 0)
                WriteSlot(ref _slots.AddRef(), handle, in data, durationTicks, shots);
        }

        public bool Remove(ProjectileModifierHandle handle)
        {
            int idx = FindHandleIndex(handle);
            if (idx < 0) return false;
            SwapRemoveAt(idx);
            return true;
        }

        public void Tick(ulong currentTick)
        {
            for (int i = _slots.Count - 1; i >= 0; i--)
            {
                ref ProjectileModifierSlot<TData> slot = ref _slots[i];
                if (IsExpired(in slot, currentTick) || (slot.RemainingTicks > 0 && --slot.RemainingTicks == 0))
                    SwapRemoveAt(i);
            }
        }

        public bool CollectAndConsume(ulong currentTick, ProjectileModifierKind<TData> kind, ref TData aggregated)
        {
            bool collected = false;
            for (int i = _slots.Count - 1; i >= 0; i--)
            {
                ref ProjectileModifierSlot<TData> slot = ref _slots[i];
                if (IsExpired(in slot, currentTick)) { SwapRemoveAt(i); continue; }
                kind.AccumulateInto(ref aggregated, in slot.Data);
                collected = true;
                ConsumeShot(ref slot, currentTick);
            }
            return collected;
        }

        private int FindHandleIndex(ProjectileModifierHandle handle)
        {
            if (!handle.IsValid) return -1;
            for (int i = 0; i < _slots.Count; i++)
                if (_slots[i].Handle == handle) return i;
            return -1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteSlot(ref ProjectileModifierSlot<TData> slot, ProjectileModifierHandle handle, in TData data, int durationTicks, int shots) => slot = new()
        {
            Handle = handle, Data = data, RemainingTicks = durationTicks, RemainingShots = shots, LastConsumedTick = ProjectileModifierSlot.UnconsumedTick,
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsExpired(in ProjectileModifierSlot<TData> slot, ulong currentTick)
            => slot.RemainingTicks == 0 || (slot.RemainingShots == 0 && slot.LastConsumedTick != currentTick);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void ConsumeShot(ref ProjectileModifierSlot<TData> slot, ulong currentTick)
        {
            // 同一帧齐射只扣减 1 次，归零后保留至帧末供同帧后续弹丸共享。
            if (slot.RemainingShots > 0 && slot.LastConsumedTick != currentTick) { slot.RemainingShots--; slot.LastConsumedTick = currentTick; }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SwapRemoveAt(int index)
        {
            int last = _slots.Count - 1;
            if (index != last) _slots[index] = _slots[last];
            _slots.SetCount(last);
        }
    }
}
