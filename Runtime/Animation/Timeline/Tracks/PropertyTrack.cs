#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Animation.Timeline
{
    /// <summary>在指定时间区间内采样属性曲线的片段。</summary>
    [JsonModel]
    public sealed partial class PropertyClip<TValue>
    {
        /// <summary>片段在时间轴上的起点。</summary>
        [JsonField("start")]
        public float StartTime { get; set; }
        /// <summary>片段占用的时间轴时长。</summary>
        [JsonField("duration")]
        public float Duration { get; set; }
        /// <summary>片段起点对应的曲线时间。</summary>
        [JsonField("clipIn")]
        public float ClipIn { get; set; }
        /// <summary>曲线相对片段的播放倍率。</summary>
        [JsonField("speed")]
        public float Speed { get; set; } = 1f;
        /// <summary>片段的基础混合权重。</summary>
        [JsonField("weight")]
        public float Weight { get; set; } = 1f;
        /// <summary>片段的覆盖或叠加方式。</summary>
        [JsonField("blend")]
        public ClipBlendMode BlendMode { get; set; } = ClipBlendMode.Override;
        /// <summary>控制片段淡入淡出的权重包络。</summary>
        [JsonField("envelope")]
        public BlendEnvelope Envelope { get; set; } = BlendEnvelope.None;
        /// <summary>提供属性采样值的曲线。</summary>
        [JsonField("curve")]
        public AnimationCurve<TValue> Curve { get; set; } = new();
        /// <summary>片段在时间轴上的结束时间，包含尾帧。</summary>
        public float EndTime => StartTime + Duration;

        /// <summary>尝试采样当前时间的属性值和有效权重。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryEvaluate(float timelineTime, out TValue value, out float effectiveWeight)
        {
            value = default!;
            effectiveWeight = 0f;
            if (timelineTime < StartTime || timelineTime > EndTime)
                return false;

            // 浮点加减并非互逆，末帧反算的局部时间可能略大于时长。
            float localTime = timelineTime == EndTime ? Duration : timelineTime - StartTime;
            // 包络跟随片段时间，变速与偏移只影响曲线采样位置。
            float weight = Weight * Envelope.Evaluate(localTime, Duration);
            if (!BlendMath.IsValidPositiveWeight(weight))
                return false;
            effectiveWeight = weight;
            value = Curve.Evaluate(ClipIn + localTime * Speed);
            return true;
        }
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
