#nullable enable
using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Curves;

namespace Apotheosis.Runtime.Timeline
{
    /// <summary>管理已组装蓝图的输入绑定、播放进度和轨道运行态。</summary>
    public sealed class TimelineRuntime
    {
        private readonly TimelineContext _context = new();
        // 蓝图组装完成后再创建实例。输入与槽位运行态分组管理，换绑时仅替换该输入下属叶槽位。
        private readonly TimelineInput?[] _inputs;
        private readonly uint[] _inputVersions;
        private readonly ITimelineTrackRuntime[]?[] _bySlot;
        // 绑定变化时按槽位顺序拍平，逐帧采样无需查找槽位或跳过空组。
        private readonly List<ITimelineSampledRuntime> _sampledTracks = new();
        private readonly List<ITimelineEventRuntime> _eventTracks = new();
        private readonly List<ITimelineWindowRuntime> _windowTracks = new();
        private List<AnimationRuntime>? _evalScratch;
        private readonly float _duration;
        // 用双精度连续累时，避免反复累加折叠后的单精度时间产生漂移或丢失往返方向。
        private double _cursor;
        private bool _includeStart;
        // 派发可被定位、暂停或换绑打断，窗口清理只让位于新的播放或停止。
        private uint _lifecycleVersion;
        private int _exitDepth;
        internal uint PlaybackVersion { get; private set; }

        /// <summary>使用指定时间轴蓝图创建播放实例，并自动绑定顶层全局上下文轨道。</summary>
        public TimelineRuntime(TimelineAsset asset)
        {
            Asset = asset ?? throw new ArgumentNullException(nameof(asset));
            _inputs = new TimelineInput?[asset.Inputs.Count];
            _inputVersions = new uint[asset.Inputs.Count];
            _bySlot = new ITimelineTrackRuntime[asset.Slots.Count][];
            _duration = asset.Duration;
            WrapMode = asset.WrapMode;

            if (asset.GlobalSlot is { Tracks.Count: > 0 } globalSlot)
            {
                TimelineContext context = _context;
                TimelineTargetGetter<TimelineContext> getter = (out TimelineContext target) =>
                {
                    target = context;
                    return true;
                };
                ITimelineTrackRuntime[] group = new ITimelineTrackRuntime[globalSlot.Tracks.Count];
                for (int i = 0; i < group.Length; i++)
                    group[i] = ((TimelineTrack<TimelineContext>)globalSlot.Tracks[i]).CreateRuntime(getter, this);
                _bySlot[globalSlot.SlotIndex] = group;
                RebuildBuckets();
            }
        }

        /// <summary>当前实例使用的时间轴蓝图。</summary>
        public TimelineAsset Asset { get; }
        /// <summary>当前播放状态。</summary>
        public TimelinePlayState State { get; private set; }
        /// <summary>当前在时间轴上的采样位置。</summary>
        public float Time { get; private set; }
        /// <summary>播放倍率，负值表示倒放。</summary>
        public float Speed { get; set; } = 1f;
        /// <summary>当前实例的时间包裹模式。</summary>
        public WrapMode WrapMode { get; set; }
        /// <summary>自然播放完成时是否还原全部采样轨道初值。</summary>
        public bool RestoreOnComplete { get; set; }
        /// <summary>自然播放完成后触发的回调。</summary>
        public Action<TimelineRuntime>? OnCompleted { get; set; }
        /// <summary>当前实例对应的全部输入声明元数据。</summary>
        public IReadOnlyList<TimelineInputBindingInfo> Inputs => Asset.Inputs;

        /// <summary>按输入标识绑定或解绑输入集合，返回强类型绑定结果。</summary>
        public TimelineBindResult BindInput(string inputId, TimelineInput? input)
        {
            if (string.IsNullOrEmpty(inputId) || !Asset.TryGetInput(inputId, out TimelineInputBindingInfo? info))
                return TimelineBindResult.NotFound;

            if (input is not null && !info.Descriptor.RootType.IsInstanceOfType(input))
                return TimelineBindResult.TypeMismatch;

            int inputIndex = info.InputIndex;
            TimelineInput? previousInput = _inputs[inputIndex];
            if (ReferenceEquals(previousInput, input))
                return TimelineBindResult.Ok;

            // 退出回调仍应看到旧输入下的动画属性，再还原初值并替换运行态。
            PlaybackVersion++;
            uint expectedVersion = _inputVersions[inputIndex];
            TimelineInputSlotBinding[] slotBindings = info.SlotBindingsArray;
            if (previousInput is not null && slotBindings.Length > 0)
            {
                _exitDepth++;
                try
                {
                    for (int i = 0; i < slotBindings.Length; i++)
                    {
                        if (_bySlot[slotBindings[i].SlotIndex] is not { } previousGroup)
                            continue;
                        for (int j = 0; j < previousGroup.Length; j++)
                        {
                            if (previousGroup[j] is ITimelineWindowRuntime window)
                                window.ExitAll(Time, _duration);
                            if (_inputVersions[inputIndex] != expectedVersion)
                                return TimelineBindResult.Ok;
                        }
                    }
                }
                finally
                {
                    _exitDepth--;
                }

                for (int i = 0; i < slotBindings.Length; i++)
                {
                    if (_bySlot[slotBindings[i].SlotIndex] is not { } previousGroup)
                        continue;
                    for (int j = 0; j < previousGroup.Length; j++)
                    {
                        if (previousGroup[j] is ITimelineSampledRuntime sampled)
                            sampled.Reset();
                    }
                }
            }

            _inputVersions[inputIndex] = expectedVersion + 1;
            _inputs[inputIndex] = input;

            IReadOnlyList<ObjectTrack> slots = Asset.Slots;
            for (int i = 0; i < slotBindings.Length; i++)
            {
                int slotIndex = slotBindings[i].SlotIndex;
                _bySlot[slotIndex] = null;
                if (input is null)
                    continue;

                ObjectTrack slot = slots[slotIndex];
                ITimelineTrackRuntime[] group = new ITimelineTrackRuntime[slot.Tracks.Count];
                for (int j = 0; j < group.Length; j++)
                    group[j] = slotBindings[i].Member.CreateTrackRuntime(slot.Tracks[j], input, this);
                _bySlot[slotIndex] = group;
            }

            RebuildBuckets();
            return TimelineBindResult.Ok;
        }

        /// <summary>尝试按输入标识绑定或解绑输入集合。</summary>
        public bool TryBindInput(string inputId, TimelineInput? input) => BindInput(inputId, input) == TimelineBindResult.Ok;

        /// <summary>检查指定标识的输入是否已绑定非空实例。</summary>
        public bool IsInputBound(string inputId)
            => !string.IsNullOrEmpty(inputId) && Asset.TryGetInput(inputId, out TimelineInputBindingInfo? info) && _inputs[info.InputIndex] is not null;

        /// <summary>收集当前活跃采样轨道对应的动画运行时，去重后刷新混合器并求值写回。</summary>
        public void EvaluateBoundAnimations()
        {
            int count = _sampledTracks.Count;
            if (count == 0)
                return;

            // 单目标走零分配快速路径，仅多目标时复用实例缓存列表去重。
            AnimationRuntime? first = null;
            List<AnimationRuntime>? scratch = null;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    AnimationRuntime? anim = _sampledTracks[i].CurrentAnimationTarget;
                    if (anim is null)
                        continue;

                    if (first is null)
                    {
                        first = anim;
                    }
                    else if (ReferenceEquals(anim, first))
                    {
                        continue;
                    }
                    else
                    {
                        if (scratch is null)
                        {
                            scratch = _evalScratch ??= new List<AnimationRuntime>(4);
                            scratch.Clear();
                            scratch.Add(first);
                        }
                        else if (scratch.Contains(anim))
                        {
                            continue;
                        }

                        scratch.Add(anim);
                    }

                    anim.Mixer.Update(0f);
                    anim.Evaluate();
                }
            }
            finally
            {
                scratch?.Clear();
            }
        }

        /// <summary>开始播放并立即采样，默认正放从头开始、倒放从尾帧开始。</summary>
        public void Play(float? startTime = null)
        {
            PlaybackVersion++;
            if (!ExitWindows(Time, ++_lifecycleVersion))
                return;
            State = TimelinePlayState.Playing;
            EvaluateAt(startTime ?? (Speed < 0f ? _duration : 0f));
            _includeStart = true;
        }

        /// <summary>暂停正在播放的时间轴。</summary>
        public void Pause()
        {
            if (State == TimelinePlayState.Playing)
            {
                PlaybackVersion++;
                State = TimelinePlayState.Paused;
            }
        }

        /// <summary>从暂停位置继续播放。</summary>
        public void Resume()
        {
            if (State == TimelinePlayState.Paused)
                State = TimelinePlayState.Playing;
        }

        /// <summary>停止播放并重置进度，默认释放活跃的采样轨道状态。</summary>
        public void Stop(bool restoreInitial = true)
        {
            PlaybackVersion++;
            if (!ExitWindows(Time, ++_lifecycleVersion))
                return;
            ResetSampledTracks(restoreInitial);
            _includeStart = false;
            State = TimelinePlayState.Stopped;
            _cursor = 0d;
            Time = 0f;
        }

        /// <summary>按时间增量推进播放、采样轨道并处理自然完成。</summary>
        public void Tick(float deltaTime = 1f / 60f)
        {
            if (State != TimelinePlayState.Playing)
                return;

            double previous = _cursor;
            float from = Time;
            double step = (double)deltaTime * Speed;
            _cursor += step;
            if (step != 0d)
                Time = FoldCursor();
            SampleTracks();
            bool includeStart = _includeStart;
            _includeStart = false;
            if ((_eventTracks.Count != 0 || _windowTracks.Count != 0) && !AdvanceStep(previous, from, includeStart))
                return;

            // 尾帧仍在窗口内时，先闭合窗口再按策略复位采样轨道并通知完成。
            if (_duration <= 0f || (WrapMode == WrapMode.Clamp && ((step > 0d && _cursor >= _duration) || (step < 0d && _cursor <= 0d))))
            {
                if (!ExitWindows(Time, _lifecycleVersion))
                    return;
                if (RestoreOnComplete)
                    ResetSampledTracks(restoreInitial: true);
                else
                    ResetInputsWithResetOnComplete();
                State = TimelinePlayState.Completed;
                OnCompleted?.Invoke(this);
            }
        }

        /// <summary>定位并采样时间轴，可选触发经过的事件与窗口。</summary>
        public void EvaluateAt(float time, bool fireEvents = false)
        {
            PlaybackVersion++;
            double previous = _cursor;
            float from = Time;
            bool includeStart = _includeStart;
            // 手动定位允许采样尾帧，保留连续游标以识别跨圈和折返。
            Time = AnimationCurve<float>.WrapTime(time, 0f, _duration, WrapMode, WrapMode);
            _cursor = WrapMode != WrapMode.Clamp && float.IsFinite(time) ? time : Time;
            if (fireEvents || _cursor != previous)
                _includeStart = false;
            SampleTracks();
            if (fireEvents && _exitDepth == 0 && (_eventTracks.Count != 0 || _windowTracks.Count != 0))
                AdvanceStep(previous, from, includeStart);
        }

        private bool AdvanceStep(double previous, float from, bool includeStart)
        {
            bool reverse = _cursor < previous;
            if (_duration <= 0f || WrapMode == WrapMode.Clamp || previous == _cursor)
                return Advance(from, Time, reverse, includeStart);

            // 往返折叠关于零点对称，倒放时镜像游标，让折返方向只由区间奇偶决定。
            bool loop = WrapMode == WrapMode.Loop;
            double period = !loop && reverse ? -_duration : _duration;
            double first = Math.Floor(previous / period);
            double last = Math.Floor(_cursor / period);
            if (loop && previous == _duration && from == _duration)
                first = 0d; // 手动定位和倒放起点允许停在尾帧。
            if (loop && _cursor == _duration && Time == _duration)
                last = 0d;
            if (!loop)
                reverse = first % 2d != 0d;

            double crossings = Math.Abs(last - first);
            if (crossings == 0d)
                return Advance(from, Time, reverse, includeStart);

            // 极端倍率下折叠重复周期，保留首尾及往返奇偶，避免无界派发。
            if (crossings > 1_000_000d)
                crossings = 2d + crossings % 2d;
            for (int i = 0; i < crossings; i++)
            {
                float edge = reverse ? 0f : _duration;
                // 倒放恰从零点换圈时，旧端点已在上一帧更新过窗口。
                if ((from != edge || includeStart) && !Advance(from, edge, reverse, includeStart))
                    return false;
                if (loop)
                {
                    uint version = PlaybackVersion;
                    if (!ExitWindows(edge, _lifecycleVersion) || version != PlaybackVersion)
                        return false;
                }
                from = loop ? _duration - edge : edge;
                includeStart = loop;
                if (!loop)
                    reverse = !reverse;
            }
            // 往返恰好停在折返点时，上段已经采样了该端点。
            return (!loop && from == Time) || Advance(from, Time, reverse, includeStart);
        }

        private bool Advance(float from, float to, bool reverse, bool includeStart)
        {
            TimelineSegment segment = new(from, to, reverse, includeStart, _duration);
            uint version = PlaybackVersion;
            foreach (ITimelineEventRuntime track in _eventTracks)
            {
                track.Advance(in segment);
                if (version != PlaybackVersion)
                    return false;
            }
            foreach (ITimelineWindowRuntime track in _windowTracks)
            {
                track.Advance(in segment);
                if (version != PlaybackVersion)
                    return false;
            }
            return true;
        }

        private bool ExitWindows(float time, uint lifecycle)
        {
            // 退出回调可能换绑其它输入并重建拍平列表，按槽位读取当前轨道组。
            _exitDepth++;
            try
            {
                for (int i = 0; i < _bySlot.Length; i++)
                {
                    if (_bySlot[i] is not { } group)
                        continue;
                    for (int j = 0; j < group.Length; j++)
                    {
                        if (group[j] is not ITimelineWindowRuntime window)
                            continue;
                        window.ExitAll(time, _duration);
                        if (lifecycle != _lifecycleVersion)
                            return false;
                    }
                }
                return true;
            }
            finally
            {
                _exitDepth--;
            }
        }

        private float FoldCursor()
        {
            if (_duration <= 0f)
                return 0f;

            // 连续循环按半开区间折叠，取模后才转换为单精度。
            if (WrapMode == WrapMode.Loop)
            {
                double remainder = _cursor % _duration;
                return (float)(remainder < 0d ? remainder + _duration : remainder);
            }
            if (WrapMode == WrapMode.PingPong)
            {
                double period = 2d * _duration;
                double phase = Math.Abs(_cursor % period);
                return (float)(phase <= _duration ? phase : period - phase);
            }
            return (float)Math.Clamp(_cursor, 0d, _duration);
        }

        private void SampleTracks()
        {
            for (int i = 0; i < _sampledTracks.Count; i++)
                _sampledTracks[i].Evaluate(Time);
        }

        private void RebuildBuckets()
        {
            _sampledTracks.Clear();
            _eventTracks.Clear();
            _windowTracks.Clear();
            for (int i = 0; i < _bySlot.Length; i++)
            {
                if (_bySlot[i] is not { } group)
                    continue;
                for (int j = 0; j < group.Length; j++)
                {
                    ITimelineTrackRuntime track = group[j];
                    if (track is ITimelineSampledRuntime sampled)
                        _sampledTracks.Add(sampled);
                    else if (track is ITimelineEventRuntime events)
                        _eventTracks.Add(events);
                    else if (track is ITimelineWindowRuntime windows)
                        _windowTracks.Add(windows);
                }
            }
        }

        private void ResetSampledTracks(bool restoreInitial)
        {
            if (!restoreInitial)
                return;

            for (int i = 0; i < _sampledTracks.Count; i++)
                _sampledTracks[i].Reset();
        }

        private void ResetInputsWithResetOnComplete()
        {
            IReadOnlyList<TimelineInputBindingInfo> inputs = Asset.Inputs;
            for (int i = 0; i < inputs.Count; i++)
            {
                if (_inputs[i] is null || !inputs[i].Descriptor.ResetOnComplete)
                    continue;

                TimelineInputSlotBinding[] bindings = inputs[i].SlotBindingsArray;
                for (int j = 0; j < bindings.Length; j++)
                {
                    if (_bySlot[bindings[j].SlotIndex] is not { } group)
                        continue;
                    for (int k = 0; k < group.Length; k++)
                    {
                        if (group[k] is ITimelineSampledRuntime sampled)
                            sampled.Reset();
                    }
                }
            }
        }
    }
}
