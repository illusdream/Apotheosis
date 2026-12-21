#nullable enable
using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Mathematics;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Timeline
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
        internal abstract ITimelineTrackRuntime CreateRuntime(object target, TimelineRuntime playback);
    }

    internal interface ITimelineTrackRuntime { }

    internal interface ITimelinePropertyRuntime : ITimelineTrackRuntime
    {
        void CaptureInitial();
        void Evaluate(float time);
        void RestoreInitial();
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
        internal TimelineAsset Asset { get; }

        /// <summary>槽位在所属蓝图中的索引。</summary>
        public int SlotIndex { get; }
        /// <summary>槽位在所属蓝图中的唯一标识。</summary>
        public string SlotId { get; }
        /// <summary>槽位接受的目标类型。</summary>
        public abstract Type TargetType { get; }
        /// <summary>按添加顺序作用于同一目标的轨道。</summary>
        public IReadOnlyList<TimelineTrack> Tracks => _tracks;

        internal ObjectTrack(TimelineAsset asset, string slotId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(slotId);
            Asset = asset;
            SlotIndex = asset.Slots.Count;
            SlotId = slotId;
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
    public sealed class ObjectTrack<TTarget> : ObjectTrack where TTarget : class
    {
        /// <inheritdoc/>
        public override Type TargetType => typeof(TTarget);
        internal ObjectTrack(TimelineAsset asset, string slotId) : base(asset, slotId) { }

        /// <summary>添加瞬时事件轨道。</summary>
        public EventTrack<TTarget> AddEventTrack(string name = "Events") => AddTrack(new EventTrack<TTarget>(name));
        /// <summary>添加持续窗口轨道。</summary>
        public WindowTrack<TTarget> AddWindowTrack(string name = "Windows") => AddTrack(new WindowTrack<TTarget>(name));

        /// <summary>添加使用指定累加器混合片段的属性轨道。</summary>
        public PropertyTrack<TTarget, TValue, TAccumulator> AddPropertyTrack<TValue, TAccumulator>(IValueWriter<TTarget, TValue> writer, string? name = null)
            where TAccumulator : struct, IValueAccumulator<TValue> => AddTrack(new PropertyTrack<TTarget, TValue, TAccumulator>(writer, name));

        /// <summary>添加浮点数属性轨道。</summary>
        public PropertyTrack<TTarget, float, FloatAccumulator> AddFloatTrack(IValueWriter<TTarget, float> writer, string? name = null) => AddPropertyTrack<float, FloatAccumulator>(writer, name);
        /// <summary>添加角度属性轨道。</summary>
        public PropertyTrack<TTarget, Angle, AngleAccumulator> AddAngleTrack(IValueWriter<TTarget, Angle> writer, string? name = null) => AddPropertyTrack<Angle, AngleAccumulator>(writer, name);
        /// <summary>添加二维向量属性轨道。</summary>
        public PropertyTrack<TTarget, Vector2, Vector2Accumulator> AddVector2Track(IValueWriter<TTarget, Vector2> writer, string? name = null)
            => AddPropertyTrack<Vector2, Vector2Accumulator>(writer, name);
        /// <summary>添加三维向量属性轨道。</summary>
        public PropertyTrack<TTarget, Vector3, Vector3Accumulator> AddVector3Track(IValueWriter<TTarget, Vector3> writer, string? name = null)
            => AddPropertyTrack<Vector3, Vector3Accumulator>(writer, name);
        /// <summary>添加四元数旋转属性轨道。</summary>
        public PropertyTrack<TTarget, Quaternion, QuaternionAccumulator> AddQuaternionTrack(IValueWriter<TTarget, Quaternion> writer, string? name = null)
            => AddPropertyTrack<Quaternion, QuaternionAccumulator>(writer, name);
        /// <summary>添加颜色属性轨道。</summary>
        public PropertyTrack<TTarget, Color, ColorAccumulator> AddColorTrack(IValueWriter<TTarget, Color> writer, string? name = null) => AddPropertyTrack<Color, ColorAccumulator>(writer, name);
        /// <summary>添加离散值属性轨道。</summary>
        public PropertyTrack<TTarget, TValue, DiscreteAccumulator<TValue>> AddDiscreteTrack<TValue>(IValueWriter<TTarget, TValue> writer, string? name = null)
            => AddPropertyTrack<TValue, DiscreteAccumulator<TValue>>(writer, name);
    }

    /// <summary>混合同一属性的多个曲线片段。</summary>
    public sealed class PropertyTrack<TTarget, TValue, TAccumulator>(IValueWriter<TTarget, TValue> writer, string? name = null) : TimelineTrack(name ?? writer.PropertyId)
        where TAccumulator : struct, IValueAccumulator<TValue>
    {
        private readonly List<PropertyClip<TValue>> _clips = new();

        /// <summary>接收混合结果的属性写入器。</summary>
        public IValueWriter<TTarget, TValue> Writer { get; } = writer;
        /// <summary>按添加顺序参与混合的片段。</summary>
        public IReadOnlyList<PropertyClip<TValue>> Clips => _clips;

        /// <summary>追加片段并返回当前轨道。</summary>
        public PropertyTrack<TTarget, TValue, TAccumulator> AddClip(PropertyClip<TValue> clip)
        {
            _clips.Add(clip);
            return this;
        }

        /// <inheritdoc/>
        public override bool IsCompatibleWith(Type targetType) => typeof(TTarget).IsAssignableFrom(targetType);

        internal override float ComputeDuration()
        {
            float end = 0f;
            foreach (PropertyClip<TValue> clip in _clips)
                end = Math.Max(end, clip.EndTime);
            return end;
        }

        internal override ITimelineTrackRuntime CreateRuntime(object target, TimelineRuntime playback) => new Runtime(this, (TTarget)target);

        private sealed class Runtime(PropertyTrack<TTarget, TValue, TAccumulator> track, TTarget target) : ITimelinePropertyRuntime
        {
            private readonly TTarget _target = target;
            private readonly IValueWriter<TTarget, TValue> _writer = track.Writer;
            // 只写绑定无法还原；可读绑定即使读到类型默认值，也要记下已捕获的状态。
            private readonly IValueReader<TTarget, TValue>? _reader = track.Writer as IValueReader<TTarget, TValue>;
            private TValue _defaultValue = default!;
            private bool _hasDefault;
            // 每个目标独立复用累加器，所有命中片段混合后只写一次属性。
            private TAccumulator _accumulator = new();

            public void CaptureInitial()
            {
                if (_reader is null)
                    return;
                _defaultValue = _reader.Get(_target);
                _hasDefault = true;
            }

            public void Evaluate(float time)
            {
                if (track.Muted)
                    return;
                _accumulator.Reset();
                bool hit = false;
                foreach (PropertyClip<TValue> clip in track._clips)
                {
                    if (!clip.TryEvaluate(time, out TValue value, out float weight))
                        continue;
                    hit = true;
                    if (clip.BlendMode == ClipBlendMode.Additive)
                        _accumulator.AccumulateAdditive(value, weight);
                    else
                        _accumulator.AccumulateOverride(value, weight);
                }

                if (hit)
                    _writer.Set(_target, _accumulator.Resolve(_defaultValue));
                else
                    // 片段间的空档不应沿用上一帧的采样值。
                    RestoreInitial();
            }

            public void RestoreInitial()
            {
                if (_hasDefault)
                    _writer.Set(_target, _defaultValue);
            }
        }
    }
}
