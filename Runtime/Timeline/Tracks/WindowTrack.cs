#nullable enable
using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Timeline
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

    /// <summary>单个 <see cref="TimelineRuntime"/> 播放实例对应的窗口运行态，可安全持有每播放私有状态。</summary>
    public interface ITimelineWindowInstance<in TTarget>
    {
        /// <summary>进入窗口时触发。</summary>
        void OnEnter(TTarget target, in TimelineWindowContext context);
        /// <summary>停留在窗口内时逐帧触发。</summary>
        void OnTick(TTarget target, in TimelineWindowContext context) { }
        /// <summary>离开窗口或中止时触发。</summary>
        void OnExit(TTarget target, in TimelineWindowContext context);
        /// <summary>离开窗口或中止时若目标已失效则触发，用于释放不依赖目标的外部资源句柄。</summary>
        void OnAbort() { }
    }

    /// <summary>逆变时间轴持续窗口配置契约。</summary>
    public interface ITimelineWindow<in TTarget>
    {
        /// <summary>窗口起始时间戳。</summary>
        float StartTime { get; }
        /// <summary>窗口结束时间戳。</summary>
        float EndTime { get; }
        /// <summary>为单个 <see cref="TimelineRuntime"/> 播放实例创建对应的窗口运行态。</summary>
        ITimelineWindowInstance<TTarget> CreateInstance();
    }

    /// <summary>可复用的时间轴窗口配置蓝图，由 <see cref="TimelineAsset"/> 跨播放实例共享，严禁在子类字段存储可变运行态。</summary>
    public abstract class TimelineWindow<TTarget>(float startTime, float endTime) : TimelineWindow(startTime, endTime), ITimelineWindow<TTarget>
    {
        /// <summary>为单个 <see cref="TimelineRuntime"/> 播放实例创建对应的窗口运行态。</summary>
        public abstract ITimelineWindowInstance<TTarget> CreateInstance();
    }

    /// <summary>在指定时间区间内触发进入、更新和退出回调。</summary>
    public sealed class WindowTrack<TTarget>(string name = "Windows") : TimelineTrack<TTarget>(name)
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

        internal override float ComputeDuration()
        {
            float end = 0f;
            foreach (ITimelineWindow<TTarget> window in _windows)
                end = Math.Max(end, window.EndTime);
            return end;
        }

        internal override ITimelineTrackRuntime CreateRuntime(TimelineTargetGetter<TTarget> getTarget, TimelineRuntime owner) => new Runtime(this, getTarget, owner);

        private sealed class Runtime : ITimelineWindowRuntime
        {
            private readonly WindowTrack<TTarget> _track;
            private readonly TimelineTargetGetter<TTarget> _getTarget;
            private readonly TimelineRuntime _owner;
            // 激活状态与窗口运行态均只属于本次绑定，回调前先更新激活标记，避免重入时重复退出。
            private readonly bool[] _active;
            private readonly ITimelineWindowInstance<TTarget>[] _instances;

            public Runtime(WindowTrack<TTarget> track, TimelineTargetGetter<TTarget> getTarget, TimelineRuntime owner)
            {
                _track = track;
                _getTarget = getTarget;
                _owner = owner;
                int count = track.Count;
                if (count == 0)
                {
                    _active = Array.Empty<bool>();
                    _instances = Array.Empty<ITimelineWindowInstance<TTarget>>();
                    return;
                }

                _active = new bool[count];
                _instances = new ITimelineWindowInstance<TTarget>[count];
                for (int i = 0; i < count; i++)
                {
                    ITimelineWindowInstance<TTarget> instance = track._windows[i].CreateInstance()
                        ?? throw new InvalidOperationException($"Timeline window '{track._windows[i].GetType().FullName}' returned a null runtime instance.");
                    _instances[i] = instance;
                }
            }

            public void Advance(in TimelineSegment segment)
            {
                uint version = _owner.PlaybackVersion;
                for (int i = 0; i < _active.Length && !_track.Muted && version == _owner.PlaybackVersion; i++)
                {
                    ITimelineWindow<TTarget> window = _track._windows[i];
                    ITimelineWindowInstance<TTarget> instance = _instances[i];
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
                        if (!_getTarget(out TTarget enterTarget))
                            continue;
                        _active[i] = true;
                        float enterTime = crossed ? boundary : segment.To;
                        if (fromInside)
                            enterTime = segment.From;
                        TimelineWindowContext enter = new(enterTime, window.StartTime, window.EndTime, segment.Duration);
                        instance.OnEnter(enterTarget, in enter);
                        if (_track.Muted || version != _owner.PlaybackVersion)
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

                    if (_getTarget(out TTarget tickTarget))
                    {
                        TimelineWindowContext tick = new(segment.To, window.StartTime, window.EndTime, segment.Duration);
                        instance.OnTick(tickTarget, in tick);
                    }
                    else
                    {
                        // 目标在活跃窗口内失效时当帧立刻中止并清活跃标记，防止外部资源句柄延迟释放或重复中止。
                        _active[i] = false;
                        instance.OnAbort();
                    }
                }
                if (_track.Muted)
                    ExitAll(segment.To, segment.Duration);
            }

            private void Exit(int index, float time, float duration)
            {
                // 无论目标是否仍有效，均先清零活跃标记，防止失效叶目标导致窗口永久卡在活跃态。
                _active[index] = false;
                if (!_getTarget(out TTarget target))
                {
                    _instances[index].OnAbort();
                    return;
                }
                ITimelineWindow<TTarget> window = _track._windows[index];
                TimelineWindowContext context = new(time, window.StartTime, window.EndTime, duration);
                _instances[index].OnExit(target, in context);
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
