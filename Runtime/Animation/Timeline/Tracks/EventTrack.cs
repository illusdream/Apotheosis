#nullable enable
using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Animation.Timeline
{
    /// <summary>事件触发时的时间戳和时间轴总时长。</summary>
    public readonly struct TimelineEventContext(float time, float duration)
    {
        public float Time { get; } = time;
        public float Duration { get; } = duration;
    }

    /// <summary>可序列化的时间轴事件非泛型基类。</summary>
    [JsonPolymorphic]
    public abstract partial class TimelineEvent(float time)
    {
        /// <summary>事件触发时间戳。</summary>
        [JsonField("t")]
        public float Time { get; } = ValidateTime(time);

        private static float ValidateTime(float time)
        {
            if (!float.IsFinite(time))
                throw new ArgumentOutOfRangeException(nameof(time), time, "Event time must be finite.");
            return time;
        }
    }

    /// <summary>逆变时间轴瞬时事件契约。</summary>
    public interface ITimelineEvent<in TTarget> where TTarget : class
    {
        /// <summary>事件触发时间戳。</summary>
        float Time { get; }
        /// <summary>在指定目标上执行瞬时事件。</summary>
        void Invoke(TTarget target, in TimelineEventContext context);
    }

    /// <summary>可复用的时间轴事件节点。</summary>
    public abstract class TimelineEvent<TTarget>(float time) : TimelineEvent(time), ITimelineEvent<TTarget> where TTarget : class
    {
        public abstract void Execute(TTarget target, in TimelineEventContext context);

        void ITimelineEvent<TTarget>.Invoke(TTarget target, in TimelineEventContext context) => Execute(target, in context);
    }

    /// <summary>按播放方向触发经过的瞬时事件。</summary>
    public sealed class EventTrack<TTarget>(string name = "Events") : TimelineTrack(name) where TTarget : class
    {
        private readonly List<ITimelineEvent<TTarget>> _events = new();

        /// <summary>按时间升序排列的事件。</summary>
        public IReadOnlyList<ITimelineEvent<TTarget>> Events => _events;
        /// <summary>轨道中的事件数量。</summary>
        public int Count => _events.Count;

        /// <summary>添加事件节点并返回当前轨道。</summary>
        public EventTrack<TTarget> Add(ITimelineEvent<TTarget> evt)
        {
            ArgumentNullException.ThrowIfNull(evt);
            // 相同时间戳保留添加顺序，倒放时按相反顺序触发。
            int index = Count;
            while (index > 0 && _events[index - 1].Time > evt.Time)
                index--;
            _events.Insert(index, evt);
            return this;
        }

        /// <inheritdoc/>
        public override bool IsCompatibleWith(Type targetType) => typeof(TTarget).IsAssignableFrom(targetType);

        internal override float ComputeDuration() => Count == 0 ? 0f : _events[^1].Time;
        internal override ITimelineTrackRuntime CreateRuntime(object target, TimelineRuntime playback) => new Runtime(this, (TTarget)target, playback);

        private sealed class Runtime(EventTrack<TTarget> track, TTarget target, TimelineRuntime playback) : ITimelineEventRuntime
        {
            public void Advance(in TimelineSegment segment)
            {
                if (track.Muted)
                    return;

                uint version = playback.PlaybackVersion;
                for (int i = 0; i < track.Count; i++)
                {
                    ITimelineEvent<TTarget> timelineEvent = track._events[segment.Reverse ? track.Count - 1 - i : i];
                    if (!segment.Contains(timelineEvent.Time))
                        continue;
                    TimelineEventContext context = new(timelineEvent.Time, segment.Duration);
                    timelineEvent.Invoke(target, in context);
                    if (track.Muted || version != playback.PlaybackVersion)
                        return;
                }
            }
        }
    }
}
