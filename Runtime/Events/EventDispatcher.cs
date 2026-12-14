#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Foundation.Collections;

namespace Apotheosis.Runtime.Events
{
    /// <summary>管理已注册事件通道并分发双缓冲事件。</summary>
    public sealed class EventDispatcher : IIndexedSwapItem
    {
        private EventChannel?[] _channelsById = Array.Empty<EventChannel?>();
        private readonly IndexedSwapList<EventChannel> _activeChannels = new(4);
        private int _totalRegisterCount;
        private uint _resetEpoch = RuntimeConstants.InitialGeneration;

        int IIndexedSwapItem.SwapListIndex { get; set; } = RuntimeConstants.InvalidIndex;

        /// <summary>获取所有事件类型的关注引用总数。</summary>
        public int TotalRegisterCount
        {
            get
            {
                return _totalRegisterCount;
            }
        }

        /// <summary>获取当前活跃通道数。</summary>
        public int ActiveChannelCount
        {
            get
            {
                return _activeChannels.Count;
            }
        }

        /// <summary>获取分发器是否没有关注者和活跃通道。</summary>
        public bool IsIdle
        {
            get
            {
                return _totalRegisterCount == 0 && _activeChannels.Count == 0;
            }
        }

        /// <summary>注册一个事件类型的关注。</summary>
        public EventSubscription Register<TEvent>() where TEvent : struct
        {
            ushort eventId = EventTypeRegistry.GetId<TEvent>();
            if (eventId == RuntimeConstants.IndexNone)
            {
                return EventSubscription.Invalid;
            }

            if (eventId >= _channelsById.Length)
            {
                int newCapacity = Math.Min(EventTypeRegistry.MaxEventCount + 1, Math.Max(eventId + 1, Math.Max(4, _channelsById.Length * 2)));
                Array.Resize(ref _channelsById, newCapacity);
            }

            EventChannel? channel = _channelsById[eventId];
            if (channel is null)
            {
                channel = EventChannel<TEvent>.Rent(eventId);
                _channelsById[eventId] = channel;
                _activeChannels.Add(channel);
            }

            channel.RegisterCount++;
            _totalRegisterCount++;
            return new EventSubscription(this, eventId, _resetEpoch);
        }

        /// <summary>移除一个事件订阅。</summary>
        public bool Unregister(ref EventSubscription subscription)
        {
            if (!subscription.HasValue)
            {
                return false;
            }

            if (!ReferenceEquals(subscription.Dispatcher, this))
            {
                return false;
            }

            if (subscription.ResetEpoch != _resetEpoch)
            {
                subscription = EventSubscription.Invalid;
                return false;
            }

            ushort eventId = subscription.EventId;
            subscription = EventSubscription.Invalid;
            if ((uint)eventId >= (uint)_channelsById.Length
                || _channelsById[eventId] is not EventChannel channel
                || channel.RegisterCount <= 0)
            {
                return false;
            }

            channel.RegisterCount--;
            _totalRegisterCount--;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool IsEpochCurrent(uint epoch)
        {
            return epoch != RuntimeConstants.IndexNone && epoch == _resetEpoch;
        }

        private static uint NextEpoch(uint current)
        {
            uint next = unchecked(current + 1);
            return next == RuntimeConstants.IndexNone
                ? RuntimeConstants.InitialGeneration
                : next;
        }

        /// <summary>检查一个事件类型当前是否有关注者。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsRegistered<TEvent>() where TEvent : struct
        {
            ushort eventId = EventTypeRegistry.GetId<TEvent>();
            return (uint)eventId < (uint)_channelsById.Length
                && _channelsById[eventId] is EventChannel channel
                && channel.RegisterCount > 0;
        }

        /// <summary>向已注册的事件类型追加一个事件。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Push<TEvent>(in TEvent evt) where TEvent : struct
        {
            ushort eventId = EventTypeRegistry.GetId<TEvent>();
            if (eventId == RuntimeConstants.IndexNone
                || (uint)eventId >= (uint)_channelsById.Length
                || _channelsById[eventId] is not EventChannel channel
                || channel.RegisterCount <= 0)
            {
                return false;
            }

            ((EventChannel<TEvent>)channel).Push(in evt);
            return true;
        }

        /// <summary>读取一个事件类型当前帧的事件。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ReadOnlySpan<TEvent> Read<TEvent>() where TEvent : struct
        {
            ushort eventId = EventTypeRegistry.GetId<TEvent>();
            if (eventId == RuntimeConstants.IndexNone
                || (uint)eventId >= (uint)_channelsById.Length
                || _channelsById[eventId] is not EventChannel channel)
            {
                return ReadOnlySpan<TEvent>.Empty;
            }

            return ((EventChannel<TEvent>)channel).Read();
        }

        /// <summary>切换所有活跃通道的双缓冲区。</summary>
        public void Flip()
        {
            for (int i = _activeChannels.Count - 1; i >= 0; i--)
            {
                EventChannel channel = _activeChannels[i];
                channel.Flip();
                if (channel.IsIdle)
                {
                    _channelsById[channel.EventId] = null;
                    _activeChannels.Remove(channel);
                    channel.ResetAndReturnToPool();
                }
            }
        }

        /// <summary>清空所有通道、缓冲事件和关注计数。</summary>
        public void Reset()
        {
            for (int i = _activeChannels.Count - 1; i >= 0; i--)
            {
                EventChannel channel = _activeChannels[i];
                _channelsById[channel.EventId] = null;
                _activeChannels.Remove(channel);
                channel.ResetAndReturnToPool();
            }

            _totalRegisterCount = 0;
            _resetEpoch = NextEpoch(_resetEpoch);
        }
    }
}
