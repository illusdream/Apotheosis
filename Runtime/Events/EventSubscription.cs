#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation;

namespace Apotheosis.Runtime.Events
{
    /// <summary>表示一个可用于注销事件关注的订阅凭证。</summary>
    public readonly struct EventSubscription : IEquatable<EventSubscription>
    {
        /// <summary>表示无效的事件订阅凭证。</summary>
        public static readonly EventSubscription Invalid = default;

        internal readonly EventDispatcher? Dispatcher;
        internal readonly ushort EventId;
        internal readonly uint ResetEpoch;

        internal EventSubscription(EventDispatcher dispatcher, ushort eventId, uint resetEpoch)
        {
            Dispatcher = dispatcher;
            EventId = eventId;
            ResetEpoch = resetEpoch;
        }

        /// <summary>获取凭证是否包含有效的订阅标识。</summary>
        public bool HasValue
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return Dispatcher is not null
                    && EventId != RuntimeConstants.IndexNone
                    && ResetEpoch != RuntimeConstants.IndexNone;
            }
        }

        /// <summary>获取凭证是否仍属于分发器当前重置代。</summary>
        public bool IsValid
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return HasValue && Dispatcher!.IsEpochCurrent(ResetEpoch);
            }
        }

        /// <summary>比较两个事件订阅凭证是否相等。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(EventSubscription other)
        {
            return ReferenceEquals(Dispatcher, other.Dispatcher)
                && EventId == other.EventId
                && ResetEpoch == other.ResetEpoch;
        }

        /// <summary>比较对象是否为相等的事件订阅凭证。</summary>
        public override bool Equals(object? obj)
        {
            return obj is EventSubscription other && Equals(other);
        }

        /// <summary>获取事件订阅凭证的哈希码。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override int GetHashCode()
        {
            return HashCode.Combine(Dispatcher, EventId, ResetEpoch);
        }

        /// <summary>比较两个事件订阅凭证是否相等。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(EventSubscription left, EventSubscription right)
        {
            return left.Equals(right);
        }

        /// <summary>比较两个事件订阅凭证是否不相等。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(EventSubscription left, EventSubscription right)
        {
            return !left.Equals(right);
        }

        /// <summary>获取事件订阅凭证的文本表示。</summary>
        public override string ToString()
        {
            return HasValue
                ? nameof(EventSubscription) + '(' + EventId.ToString() + '#' + ResetEpoch.ToString() + ')'
                : nameof(EventSubscription) + '(' + nameof(Invalid) + ')';
        }
    }
}
