#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Foundation.Collections;

namespace Apotheosis.Runtime.Events
{
    /// <summary>表示一个按事件类型保存双缓冲数据的通道。</summary>
    internal abstract class EventChannel : IIndexedSwapItem
    {
        private int _swapListIndex = RuntimeConstants.InvalidIndex;

        /// <summary>获取或设置稳定事件 ID。</summary>
        public ushort EventId { get; protected set; }

        /// <summary>获取当前通道的关注引用计数。</summary>
        public int RegisterCount;

        /// <summary>获取通道是否仍有待处理事件。</summary>
        public abstract bool HasBufferedEvents { get; }

        /// <summary>获取通道是否没有关注者且没有缓冲事件。</summary>
        public bool IsIdle
        {
            get
            {
                return RegisterCount == 0 && !HasBufferedEvents;
            }
        }

        int IIndexedSwapItem.SwapListIndex
        {
            get
            {
                return _swapListIndex;
            }
            set
            {
                _swapListIndex = value;
            }
        }

        /// <summary>切换当前帧的事件缓冲区。</summary>
        public abstract void Flip();

        /// <summary>清理通道并将其归还类型池。</summary>
        public abstract void ResetAndReturnToPool();
    }

    /// <summary>保存指定事件类型的双缓冲事件并复用通道实例。</summary>
    internal sealed class EventChannel<TEvent> : EventChannel where TEvent : struct
    {
        private static readonly BoundedObjectPool<EventChannel<TEvent>> Pool = new(initialCapacity: 8, maxSize: 256);

        private ValueBuffer<TEvent> _ready;
        private ValueBuffer<TEvent> _pending;

        private EventChannel()
        {
        }

        /// <summary>从类型池租用指定事件 ID 的通道。</summary>
        public static EventChannel<TEvent> Rent(ushort eventId)
        {
            EventChannel<TEvent> channel = Pool.Rent(static () => new EventChannel<TEvent>());
            channel.EventId = eventId;
            channel.RegisterCount = 0;
            ((IIndexedSwapItem)channel).SwapListIndex = RuntimeConstants.InvalidIndex;
            return channel;
        }

        /// <summary>获取通道是否仍有待处理事件。</summary>
        public override bool HasBufferedEvents
        {
            get
            {
                return _ready.Count > 0 || _pending.Count > 0;
            }
        }

        /// <summary>将事件追加到待下一次切换读取的缓冲区。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Push(in TEvent evt)
        {
            _pending.Add(in evt);
        }

        /// <summary>读取当前帧已切换的事件。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ReadOnlySpan<TEvent> Read()
        {
            return _ready.AsReadOnlySpan();
        }

        /// <summary>清空旧读取区并切换双缓冲区。</summary>
        public override void Flip()
        {
            _ready.Clear();

            ValueBuffer<TEvent> previousReady = _ready;
            _ready = _pending;
            _pending = previousReady;
        }

        /// <summary>清空通道状态并将实例归还类型池。</summary>
        public override void ResetAndReturnToPool()
        {
            _ready.Clear();
            _pending.Clear();
            RegisterCount = 0;
            EventId = RuntimeConstants.IndexNone;
            ((IIndexedSwapItem)this).SwapListIndex = RuntimeConstants.InvalidIndex;
            Pool.Return(this);
        }
    }
}
