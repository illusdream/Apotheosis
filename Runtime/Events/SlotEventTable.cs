#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using Apotheosis.Runtime.Entities;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Foundation.Collections;

namespace Apotheosis.Runtime.Events
{
    /// <summary>按实体槽位和代际托管事件分发器。</summary>
    internal sealed class SlotEventTable
    {
        /// <summary>记录槽位绑定的分发器及其活跃索引。</summary>
        private struct SlotEntry
        {
            public static readonly SlotEntry Empty = new SlotEntry
            {
                Dispatcher = null,
                Generation = RuntimeConstants.IndexNone,
                ActiveIndex = RuntimeConstants.InvalidIndex
            };

            public EventDispatcher? Dispatcher;
            public ushort Generation;
            public int ActiveIndex;
        }

        private SlotEntry[] _slots;
        private ValueBuffer<ushort> _activeSlots;
        private readonly int _maxCapacity;
        private readonly Func<ushort, ushort, EntityHandleState> _getState;
        private readonly BoundedObjectPool<EventDispatcher> _pool;

        /// <summary>使用指定的实体状态查询和共享池初始化槽位表。</summary>
        internal SlotEventTable(int initialCapacity, int maxCapacity, Func<ushort, ushort, EntityHandleState> getState, BoundedObjectPool<EventDispatcher> pool)
        {
            int capacity = Math.Clamp(initialCapacity, 1, maxCapacity);
            _slots = new SlotEntry[capacity];
            _activeSlots = new ValueBuffer<ushort>(capacity);
            _maxCapacity = maxCapacity;
            _getState = getState;
            _pool = pool;
        }

        /// <summary>获取绑定了分发器的槽位数。</summary>
        internal int ActiveCount
        {
            get
            {
                return _activeSlots.Count;
            }
        }

        /// <summary>查找存活实体或墓碑的已有分发器。</summary>
        internal bool TryGet(ushort slot, ushort generation, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            dispatcher = null;
            if (GetStateAndPrune(slot, generation) == EntityHandleState.Invalid || slot >= _slots.Length)
            {
                return false;
            }

            ref SlotEntry entry = ref _slots[slot];
            if (entry.Dispatcher is null)
            {
                return false;
            }

            if (entry.Generation != generation)
            {
                ReleaseSlot(slot);
                return false;
            }

            dispatcher = entry.Dispatcher;
            return true;
        }

        /// <summary>查找或创建存活实体的分发器。</summary>
        internal bool TryGetOrCreate(ushort slot, ushort generation, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            if (GetStateAndPrune(slot, generation) != EntityHandleState.Alive)
            {
                dispatcher = null;
                return false;
            }

            EnsureCapacity(slot);
            ref SlotEntry entry = ref _slots[slot];
            if (entry.Dispatcher is not null)
            {
                if (entry.Generation == generation)
                {
                    dispatcher = entry.Dispatcher;
                    return true;
                }

                ReleaseSlot(slot);
            }

            dispatcher = _pool.Rent();
            int activeIndex = _activeSlots.Add(slot);
            entry = new SlotEntry { Dispatcher = dispatcher, Generation = generation, ActiveIndex = activeIndex };
            return true;
        }

        /// <summary>翻转有效槽位的事件缓冲并回收失效或空置的分发器。</summary>
        internal void FlipBuffers()
        {
            // 倒序遍历，尾部换入的槽位本帧已经处理过。
            for (int i = _activeSlots.Count - 1; i >= 0; i--)
            {
                ushort slot = _activeSlots[i];
                ref SlotEntry entry = ref _slots[slot];
                EventDispatcher? dispatcher = entry.Dispatcher;
                if (dispatcher is null)
                {
                    RemoveActiveAt(i);
                    continue;
                }

                if (_getState(slot, entry.Generation) == EntityHandleState.Invalid)
                {
                    ReleaseSlot(slot);
                    continue;
                }

                dispatcher.Flip();
                if (dispatcher.IsIdle)
                {
                    ReleaseSlot(slot);
                }
            }
        }

        /// <summary>清空所有槽位绑定并归还分发器。</summary>
        internal void Clear()
        {
            foreach (ushort slot in _activeSlots.AsReadOnlySpan())
            {
                EventDispatcher? dispatcher = _slots[slot].Dispatcher;
                _slots[slot] = SlotEntry.Empty;
                if (dispatcher is not null)
                {
                    dispatcher.Reset();
                    _pool.Return(dispatcher);
                }
            }

            _activeSlots.Clear(clearReferences: false);
        }

        private EntityHandleState GetStateAndPrune(ushort slot, ushort generation)
        {
            if (slot >= _maxCapacity || generation == RuntimeConstants.IndexNone)
            {
                return EntityHandleState.Invalid;
            }

            // 旧句柄失效时只能释放自身代际，不能误清同槽的新绑定。
            EntityHandleState state = _getState(slot, generation);
            if (state == EntityHandleState.Invalid && slot < _slots.Length && _slots[slot].Dispatcher is not null && _slots[slot].Generation == generation)
            {
                ReleaseSlot(slot);
            }

            return state;
        }

        private void EnsureCapacity(ushort slot)
        {
            if (slot < _slots.Length)
            {
                return;
            }

            int capacity = _slots.Length;
            while (capacity <= slot)
            {
                capacity = Math.Min(capacity * 2, _maxCapacity);
            }

            Array.Resize(ref _slots, capacity);
        }

        private void ReleaseSlot(ushort slot)
        {
            ref SlotEntry entry = ref _slots[slot];
            EventDispatcher? dispatcher = entry.Dispatcher;
            if (dispatcher is null)
            {
                return;
            }

            int removeIndex = entry.ActiveIndex;
            _slots[slot] = SlotEntry.Empty;
            RemoveActiveAt(removeIndex);
            dispatcher.Reset();
            _pool.Return(dispatcher);
        }

        private void RemoveActiveAt(int removeIndex)
        {
            int lastIndex = _activeSlots.Count - 1;
            if (removeIndex != lastIndex)
            {
                ushort movedSlot = _activeSlots[lastIndex];
                _activeSlots[removeIndex] = movedSlot;
                _slots[movedSlot].ActiveIndex = removeIndex;
            }

            _activeSlots.SetCount(lastIndex, clearReferences: false);
        }
    }
}
