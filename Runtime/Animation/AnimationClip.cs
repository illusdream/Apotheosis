#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Animation
{
    /// <summary>描述动画轨道的属性标识和值类型。</summary>
    [JsonPolymorphic(typeof(AnimationTrack<>), TypeProperty = "type")]
    public abstract partial class AnimationTrack(string propertyId)
    {
        /// <summary>片段内唯一的属性标识。</summary>
        [JsonField("property")]
        public string PropertyId { get; } = ValidatePropertyId(propertyId);

        /// <summary>轨道输出的值类型。</summary>
        public abstract Type ValueType { get; }

        internal abstract float ComputeDuration();
        internal abstract void EvaluateInto(float time, IAnimationSink sink);

        private static string ValidatePropertyId(string propertyId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            return propertyId;
        }
    }

    /// <summary>从关键帧曲线采样单个属性的动画值。</summary>
    [JsonModel]
    public sealed partial class AnimationTrack<TValue>(string propertyId, AnimationCurve<TValue> curve) : AnimationTrack(propertyId)
    {
        /// <inheritdoc/>
        public override Type ValueType => typeof(TValue);

        /// <summary>轨道的关键帧曲线。</summary>
        [JsonField("curve")]
        public AnimationCurve<TValue> Curve { get; } = curve ?? throw new ArgumentNullException(nameof(curve));

        /// <summary>求出指定时刻的属性值。</summary>
        public TValue Evaluate(float time) => Curve.Evaluate(time);

        internal override float ComputeDuration() => Curve.EndTime;
        internal override void EvaluateInto(float time, IAnimationSink sink) => sink.Write(PropertyId, Curve.Evaluate(time));
    }

    /// <summary>按属性标识组织动画轨道的片段。</summary>
    [JsonModel(Version = 1)]
    public sealed partial class AnimationClip(string name = "") : IAnimationInput
    {
        [JsonField("tracks")]
        private readonly List<AnimationTrack> _tracks = new();
        private float? _duration;

        /// <summary>片段名称。</summary>
        [JsonField("name")]
        public string Name { get; set; } = name;

        /// <summary>片段的时间包裹模式。</summary>
        [JsonField("wrap")]
        public WrapMode WrapMode { get; set; } = WrapMode.Clamp;

        /// <summary>片段时长，默认取所有轨道的最晚结束时间。</summary>
        [JsonField("duration")]
        public float Duration
        {
            get
            {
                if (_duration is float duration)
                    return duration;

                // 曲线的关键帧可随时编辑，自动时长按当前尾帧重算。
                float endTime = 0f;
                foreach (AnimationTrack track in _tracks)
                    endTime = Math.Max(endTime, track.ComputeDuration());
                return endTime;
            }
            set
            {
                if (value < 0f || !float.IsFinite(value))
                    throw new ArgumentOutOfRangeException(nameof(value), value, "Duration must be finite and non-negative.");
                _duration = value;
            }
        }

        /// <summary>按添加顺序排列的轨道。</summary>
        public IReadOnlyList<AnimationTrack> Tracks => _tracks;

        [JsonConstructor]
        private AnimationClip(string? name, float duration, WrapMode wrapMode, List<AnimationTrack>? tracks)
            : this(name ?? string.Empty)
        {
            if (!float.IsFinite(duration) || duration < 0f)
                throw new InvalidDataException($"Invalid animation clip duration: {duration}.");

            // 仅在显式指定正时长时覆盖自动计算，duration == 0 或缺省时保留 _duration = null 按曲线尾帧推导。
            if (duration > 0f)
                Duration = duration;
            WrapMode = wrapMode;

            if (tracks is null)
                return;

            for (int i = 0; i < tracks.Count; i++)
            {
                AnimationTrack? track = tracks[i];
                if (track is null)
                    throw new InvalidDataException($"Animation clip '{Name}' contains a null track at index {i}.");
                if (TryGetTrack(track.PropertyId, out _))
                    throw new InvalidDataException($"Animation clip '{Name}' contains duplicate track for property '{track.PropertyId}'.");
                _tracks.Add(track);
            }
        }

        /// <inheritdoc/>
        public void Evaluate(float time, IAnimationSink sink)
        {
            ArgumentNullException.ThrowIfNull(sink);
            for (int i = 0; i < _tracks.Count; i++)
                _tracks[i].EvaluateInto(time, sink);
        }

        /// <summary>为唯一的属性标识添加动画轨道。</summary>
        public AnimationClip Add<TValue>(string propertyId, AnimationCurve<TValue> curve)
        {
            AnimationTrack<TValue> track = new(propertyId, curve);
            if (TryGetTrack(propertyId, out _))
                throw new ArgumentException($"A track for property '{propertyId}' already exists.", nameof(propertyId));

            _tracks.Add(track);
            return this;
        }

        /// <summary>按属性绑定的标识和值类型添加动画轨道。</summary>
        public AnimationClip Add<TValue>(IPropertyBinding binding, AnimationCurve<TValue> curve)
        {
            ArgumentNullException.ThrowIfNull(binding);
            if (binding.ValueType != typeof(TValue))
                throw new ArgumentException("The binding value type must match the animation curve value type.", nameof(binding));

            return Add(binding.PropertyId, curve);
        }

        /// <summary>按属性标识查找轨道。</summary>
        public bool TryGetTrack(string propertyId, [NotNullWhen(true)] out AnimationTrack? track)
        {
            ArgumentNullException.ThrowIfNull(propertyId);
            for (int i = 0; i < _tracks.Count; i++)
            {
                if (string.Equals(_tracks[i].PropertyId, propertyId, StringComparison.Ordinal))
                {
                    track = _tracks[i];
                    return true;
                }
            }

            track = null;
            return false;
        }

        /// <summary>按属性标识和值类型查找轨道。</summary>
        public bool TryGetTrack<TValue>(string propertyId, [NotNullWhen(true)] out AnimationTrack<TValue>? track)
        {
            TryGetTrack(propertyId, out AnimationTrack? candidate);
            track = candidate as AnimationTrack<TValue>;
            return track is not null;
        }
    }
}
