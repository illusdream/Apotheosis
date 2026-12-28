#nullable enable
using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Animation;

namespace Apotheosis.Runtime.Timeline
{
    /// <summary>附着在对象槽位上的轨道蓝图。</summary>
    public abstract class TimelineTrack(string name)
    {
        /// <summary>轨道名称。</summary>
        public string Name { get; set; } = name;
        /// <summary>是否跳过该轨道的采样与写入。</summary>
        public bool Muted { get; set; }
        /// <summary>返回轨道是否兼容指定的槽位目标类型。</summary>
        public virtual bool IsCompatibleWith(Type targetType) => true;
        internal abstract float ComputeDuration();
    }

    /// <summary>绑定强类型目标（支持引用类型与值类型）的轨道蓝图基类。</summary>
    public abstract class TimelineTrack<TTarget>(string name) : TimelineTrack(name)
    {
        /// <inheritdoc/>
        public override bool IsCompatibleWith(Type targetType) => targetType == typeof(TTarget);
        internal abstract ITimelineTrackRuntime CreateRuntime(TimelineTargetGetter<TTarget> getTarget, TimelineRuntime owner);
    }

    internal interface ITimelineTrackRuntime { }

    internal interface ITimelineSampledRuntime : ITimelineTrackRuntime
    {
        AnimationRuntime? CurrentAnimationTarget { get; }
        void Evaluate(float time);
        void Reset();
    }

    internal interface ITimelineEventRuntime : ITimelineTrackRuntime
    {
        void Advance(in TimelineSegment segment);
    }

    internal interface ITimelineWindowRuntime : ITimelineTrackRuntime
    {
        void Advance(in TimelineSegment segment);
        void ExitAll(float time, float duration);
    }

    // 单调子段始终包含终点，起点只在首帧或循环换圈时计入。
    internal readonly struct TimelineSegment(float from, float to, bool reverse, bool includeStart, float duration)
    {
        public readonly float From = from;
        public readonly float To = to;
        public readonly bool Reverse = reverse;
        public readonly bool IncludeStart = includeStart;
        public readonly float Duration = duration;

        public bool Contains(float time)
        {
            if (!IncludeStart && time == From)
                return false;
            return Reverse ? time <= From && time >= To : time >= From && time <= To;
        }
    }

    /// <summary>声明一个独立绑定的对象槽位及其轨道。</summary>
    public abstract class ObjectTrack
    {
        private readonly List<TimelineTrack> _tracks = new();
        internal TimelineAsset? Asset { get; private set; }

        /// <summary>槽位在所属蓝图中的索引。</summary>
        public int SlotIndex { get; private set; } = -1;
        /// <summary>槽位在所属蓝图中的唯一标识。</summary>
        public string SlotId { get; }
        /// <summary>槽位接受的目标类型。</summary>
        public abstract Type TargetType { get; }
        /// <summary>按添加顺序作用于同一目标的轨道。</summary>
        public IReadOnlyList<TimelineTrack> Tracks => _tracks;

        internal ObjectTrack(string slotId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(slotId);
            SlotId = slotId;
        }

        internal void Attach(TimelineAsset asset, int slotIndex)
        {
            Asset = asset;
            SlotIndex = slotIndex;
        }

        /// <summary>向槽位追加轨道并返回该轨道实例。</summary>
        public TTrack AddTrack<TTrack>(TTrack track) where TTrack : TimelineTrack
        {
            ArgumentNullException.ThrowIfNull(track);
            if (!track.IsCompatibleWith(TargetType))
                throw new ArgumentException($"Track '{track.GetType().FullName}' is incompatible with slot '{SlotId}' ({TargetType.FullName}).", nameof(track));
            _tracks.Add(track);
            return track;
        }
    }

    /// <summary>指定绑定目标类型的对象轨道。</summary>
    public sealed class ObjectTrack<TTarget> : ObjectTrack
    {
        /// <inheritdoc/>
        public override Type TargetType => typeof(TTarget);
        internal ObjectTrack(string slotId) : base(slotId) { }

        /// <summary>添加瞬时事件轨道。</summary>
        public EventTrack<TTarget> AddEventTrack(string name = "Events") => AddTrack(new EventTrack<TTarget>(name));
        /// <summary>添加持续窗口轨道。</summary>
        public WindowTrack<TTarget> AddWindowTrack(string name = "Windows") => AddTrack(new WindowTrack<TTarget>(name));
    }
}
