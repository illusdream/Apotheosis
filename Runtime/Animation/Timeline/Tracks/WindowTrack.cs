#nullable enable
using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Animation.Timeline
{
    /// <summary>窗口回调的时间、局部进度和时间轴总时长。</summary>
    public readonly struct TimelineWindowContext(float time, float startTime, float endTime, float duration)
    {
        public float Time { get; } = time;
        public float StartTime { get; } = startTime;
        public float EndTime { get; } = endTime;
        public float LocalTime => Time - StartTime;
        public float Progress => EndTime > StartTime ? Math.Clamp(LocalTime / (EndTime - StartTime), 0f, 1f) : 0f;
        public float Duration { get; } = duration;
    }

    /// <summary>可序列化的时间轴窗口非泛型基类。</summary>
    [JsonPolymorphic]
    public abstract partial class TimelineWindow(float startTime, float endTime)
    {
        /// <summary>窗口起始时间戳。</summary>
        [JsonField("start")]
        public float StartTime { get; } = ValidateStartTime(startTime);

        /// <summary>窗口结束时间戳。</summary>
        [JsonField("end")]
        public float EndTime { get; } = ValidateEndTime(startTime, endTime);

        private static float ValidateStartTime(float startTime)
        {
            if (!float.IsFinite(startTime))
                throw new ArgumentOutOfRangeException(nameof(startTime), startTime, "Window start time must be finite.");
            return startTime;
        }

        private static float ValidateEndTime(float startTime, float endTime)
        {
            if (!float.IsFinite(endTime) || endTime < startTime)
                throw new ArgumentOutOfRangeException(nameof(endTime), endTime, "Window end time must be finite and greater than or equal to start time.");
            return endTime;
        }
    }

    /// <summary>逆变时间轴持续窗口契约。</summary>
    public interface ITimelineWindow<in TTarget> where TTarget : class
    {
        /// <summary>窗口起始时间戳。</summary>
        float StartTime { get; }
        /// <summary>窗口结束时间戳。</summary>
        float EndTime { get; }
        /// <summary>进入窗口时触发。</summary>
        void OnEnter(TTarget target, in TimelineWindowContext context);
        /// <summary>停留在窗口内时逐帧触发。</summary>
        void OnTick(TTarget target, in TimelineWindowContext context);
        /// <summary>离开窗口或中止时触发。</summary>
        void OnExit(TTarget target, in TimelineWindowContext context);
    }

    /// <summary>可复用的时间轴窗口节点。</summary>
    public abstract class TimelineWindow<TTarget>(float startTime, float endTime) : TimelineWindow(startTime, endTime), ITimelineWindow<TTarget> where TTarget : class
    {
        public virtual void OnEnter(TTarget target, in TimelineWindowContext context) { }
        public virtual void OnTick(TTarget target, in TimelineWindowContext context) { }
        public virtual void OnExit(TTarget target, in TimelineWindowContext context) { }
    }

    /// <summary>在指定时间区间内触发进入、更新和退出回调。</summary>
    public sealed class WindowTrack<TTarget>(string name = "Windows") : TimelineTrack(name) where TTarget : class
    {
        private readonly List<ITimelineWindow<TTarget>> _windows = new();

        /// <summary>按添加顺序排列的窗口。</summary>
        public IReadOnlyList<ITimelineWindow<TTarget>> Windows => _windows;
        /// <summary>轨道中的窗口数量。</summary>
        public int Count => _windows.Count;

        /// <summary>添加窗口节点并返回当前轨道。</summary>
        public WindowTrack<TTarget> Add(ITimelineWindow<TTarget> window)
        {
            ArgumentNullException.ThrowIfNull(window);
            _windows.Add(window);
            return this;
        }

        /// <inheritdoc/>
        public override bool IsCompatibleWith(Type targetType) => typeof(TTarget).IsAssignableFrom(targetType);

        internal override float ComputeDuration()
        {
            float end = 0f;
            foreach (ITimelineWindow<TTarget> window in _windows)
                end = Math.Max(end, window.EndTime);
            return end;
        }

        internal override ITimelineTrackRuntime CreateRuntime(object target, TimelineRuntime playback) => new Runtime(this, (TTarget)target, playback);

        private sealed class Runtime(WindowTrack<TTarget> track, TTarget target, TimelineRuntime playback) : ITimelineWindowRuntime
        {
            // 激活状态只属于本次绑定，回调前先更新，避免重入时重复退出。
            private readonly bool[] _active = new bool[track.Count];

            public void Advance(in TimelineSegment segment)
            {
                uint version = playback.PlaybackVersion;
                for (int i = 0; i < _active.Length && !track.Muted && version == playback.PlaybackVersion; i++)
                {
                    ITimelineWindow<TTarget> window = track._windows[i];
                    bool wasActive = _active[i];
                    bool inside = segment.To >= window.StartTime && segment.To <= window.EndTime;
                    bool startsInside = segment.From >= window.StartTime && segment.From <= window.EndTime;
                    if (!wasActive)
                    {
                        // 单步越过整个窗口时也要成对触发进入与退出，但不补发更新。
                        float boundary = segment.Reverse ? window.EndTime : window.StartTime;
                        bool crossed = segment.Contains(boundary);
                        bool fromInside = segment.IncludeStart && startsInside;
                        if (!inside && !crossed && !fromInside)
                            continue;
                        _active[i] = true;
                        float enterTime = crossed ? boundary : segment.To;
                        if (fromInside)
                            enterTime = segment.From;
                        TimelineWindowContext enter = new(enterTime, window.StartTime, window.EndTime, segment.Duration);
                        window.OnEnter(target, in enter);
                        if (track.Muted || version != playback.PlaybackVersion)
                            break;
                    }

                    if (!inside)
                    {
                        float exitTime = segment.Reverse ? window.StartTime : window.EndTime;
                        // 静默定位已跳出窗口时，在本段起点补退出。
                        if (wasActive && !startsInside)
                            exitTime = segment.From;
                        Exit(i, exitTime, segment.Duration);
                        continue;
                    }
                    TimelineWindowContext tick = new(segment.To, window.StartTime, window.EndTime, segment.Duration);
                    window.OnTick(target, in tick);
                }
                if (track.Muted)
                    ExitAll(segment.To, segment.Duration);
            }

            private void Exit(int index, float time, float duration)
            {
                _active[index] = false;
                ITimelineWindow<TTarget> window = track._windows[index];
                TimelineWindowContext context = new(time, window.StartTime, window.EndTime, duration);
                window.OnExit(target, in context);
            }

            public void ExitAll(float time, float duration)
            {
                for (int i = 0; i < _active.Length; i++)
                {
                    if (_active[i])
                        Exit(i, time, duration);
                }
            }
        }
    }
}
