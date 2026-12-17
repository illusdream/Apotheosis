#nullable enable
using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Animation.Curves;

namespace Apotheosis.Runtime.Animation.Timeline
{
    /// <summary>管理已组装蓝图的对象绑定、播放进度和属性初值。</summary>
    public sealed class TimelineRuntime(TimelineAsset asset)
    {
        // 蓝图组装完成后再创建实例。目标和运行态轨道组共用槽位索引，换绑时只替换一组。
        private readonly object?[] _targets = new object?[asset.Slots.Count];
        private readonly ITimelineTrackRuntime[]?[] _bySlot = new ITimelineTrackRuntime[asset.Slots.Count][];
        // 绑定变化时按槽位顺序拍平，逐帧采样无需查找槽位或跳过空组。
        private readonly List<ITimelineTrackRuntime> _tracks = new();
        private readonly float _duration = asset.Duration;
        // 默认完成后保留初值，避免重播把尾帧当作新基准；仅 Stop 或完成时要求还原才释放。
        private bool _captured;
        // 用双精度连续累时，避免反复累加折叠后的单精度时间产生漂移或丢失往返方向。
        private double _cursor;

        /// <summary>当前实例使用的时间轴蓝图。</summary>
        public TimelineAsset Asset { get; } = asset;
        /// <summary>当前播放状态。</summary>
        public TimelinePlayState State { get; private set; }
        /// <summary>当前在时间轴上的采样位置。</summary>
        public float Time { get; private set; }
        /// <summary>播放倍率，负值表示倒放。</summary>
        public float Speed { get; set; } = 1f;
        /// <summary>当前实例的时间包裹模式。</summary>
        public WrapMode WrapMode { get; set; } = asset.WrapMode;
        /// <summary>自然播放完成时是否还原轨道初值。</summary>
        public bool RestoreOnComplete { get; set; }
        /// <summary>自然播放完成后触发的回调。</summary>
        public Action<TimelineRuntime>? OnCompleted { get; set; }
        /// <summary>当前实例对应的全部对象槽位。</summary>
        public IReadOnlyList<ObjectTrack> Slots => Asset.Slots;

        /// <summary>按强类型槽位绑定目标，传入 null 解除绑定。</summary>
        public void Bind<TTarget>(ObjectTrack<TTarget> track, TTarget? target) where TTarget : class
        {
            if (track.Asset != Asset)
                throw new ArgumentException("Track belongs to another timeline.", nameof(track));
            BindSlot(track.SlotIndex, target);
        }

        /// <summary>按槽位索引绑定目标，传入 null 解除绑定。</summary>
        public void BindSlot(int slotIndex, object? target)
        {
            if (BindCore(Slots[slotIndex], target) is string reason)
                throw new ArgumentException(reason);
        }

        /// <summary>按槽位标识尝试绑定或解绑，失败时返回原因。</summary>
        public bool TryBind(string slotId, object? target, out string? reason)
        {
            reason = Asset.TryGetSlot(slotId, out ObjectTrack? slot) ? BindCore(slot, target) : $"Unknown slot: {slotId}.";
            return reason is null;
        }

        private string? BindCore(ObjectTrack slot, object? target)
        {
            if (target is not null && !slot.TargetType.IsInstanceOfType(target))
                return $"Slot {slot.SlotId} requires {slot.TargetType}.";

            int index = slot.SlotIndex;
            if (ReferenceEquals(_targets[index], target))
                return null;

            // 已采样时先还原旧目标，再为新目标捕获初值，其他槽位沿用原来的基准。
            if (_captured && _bySlot[index] is { } previous)
            {
                foreach (ITimelineTrackRuntime old in previous)
                    old.RestoreInitial();
            }

            _targets[index] = target;
            _bySlot[index] = null;
            if (target is not null)
            {
                ITimelineTrackRuntime[] group = new ITimelineTrackRuntime[slot.Tracks.Count];
                for (int i = 0; i < group.Length; i++)
                {
                    group[i] = slot.Tracks[i].CreateRuntime(target);
                    if (_captured)
                        group[i].CaptureInitial();
                }
                _bySlot[index] = group;
            }

            _tracks.Clear();
            foreach (ITimelineTrackRuntime[]? group in _bySlot)
            {
                if (group is not null)
                    _tracks.AddRange(group);
            }
            return null;
        }

        /// <summary>检查指定槽位是否属于本蓝图且已绑定。</summary>
        public bool IsBound(ObjectTrack track) => track.Asset == Asset && _targets[track.SlotIndex] is not null;

        /// <summary>按标识检查槽位是否已绑定。</summary>
        public bool IsBound(string slotId) => Asset.TryGetSlot(slotId, out ObjectTrack? slot) && IsBound(slot);

        /// <summary>检查全部槽位是否已绑定，失败时指出首个缺失的槽位。</summary>
        public bool TryValidateBindings(out string? reason)
        {
            // 按索引检查目标，避免通过只读列表接口枚举时分配枚举器。
            IReadOnlyList<ObjectTrack> slots = Slots;
            for (int i = 0; i < slots.Count; i++)
            {
                if (_targets[i] is null)
                {
                    reason = $"Unbound slot: {slots[i].SlotId}.";
                    return false;
                }
            }
            reason = null;
            return true;
        }

        /// <summary>开始播放并立即采样，默认正放从头开始、倒放从尾帧开始。</summary>
        public void Play(float? startTime = null)
        {
            State = TimelinePlayState.Playing;
            EvaluateAt(startTime ?? (Speed < 0f ? _duration : 0f));
        }

        /// <summary>暂停正在播放的时间轴。</summary>
        public void Pause()
        {
            if (State == TimelinePlayState.Playing)
                State = TimelinePlayState.Paused;
        }

        /// <summary>从暂停位置继续播放。</summary>
        public void Resume()
        {
            if (State == TimelinePlayState.Paused)
                State = TimelinePlayState.Playing;
        }

        /// <summary>停止播放并重置进度，默认还原属性初值。</summary>
        public void Stop(bool restoreInitial = true)
        {
            ReleaseCapture(restoreInitial);
            State = TimelinePlayState.Stopped;
            _cursor = 0d;
            Time = 0f;
        }

        private void ReleaseCapture(bool restoreInitial)
        {
            if (restoreInitial && _captured)
            {
                foreach (ITimelineTrackRuntime track in _tracks)
                    track.RestoreInitial();
            }
            _captured = false;
        }

        /// <summary>按时间增量推进播放、采样轨道并处理自然完成。</summary>
        public void Tick(float deltaTime = 1f / 60f)
        {
            if (State != TimelinePlayState.Playing)
                return;

            double step = (double)deltaTime * Speed;
            _cursor += step;
            if (step != 0d)
                Time = FoldCursor();
            SampleTracks();
            // 先采样端点并按需还原，再通知回调，保证回调观察到最终状态。
            if (_duration <= 0f || (WrapMode == WrapMode.Clamp && ((step > 0d && _cursor >= _duration) || (step < 0d && _cursor <= 0d))))
            {
                if (RestoreOnComplete)
                    ReleaseCapture(restoreInitial: true);
                State = TimelinePlayState.Completed;
                OnCompleted?.Invoke(this);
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

        /// <summary>定位并采样时间轴，不改变播放状态。</summary>
        public void EvaluateAt(float time)
        {
            // 手动定位和倒放起点允许采样尾帧，往返播放还需保留方向。
            Time = AnimationCurve<float>.WrapTime(time, 0f, _duration, WrapMode, WrapMode);
            _cursor = WrapMode == WrapMode.PingPong ? time : Time;
            SampleTracks();
        }

        private void SampleTracks()
        {
            if (!_captured)
            {
                // 所有轨道先读完初值，避免前一条轨道写入后影响后续捕获。
                foreach (ITimelineTrackRuntime track in _tracks)
                    track.CaptureInitial();
                _captured = true;
            }

            foreach (ITimelineTrackRuntime track in _tracks)
                track.Evaluate(Time);
        }
    }
}
