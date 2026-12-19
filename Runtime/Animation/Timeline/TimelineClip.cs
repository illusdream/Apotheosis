#nullable enable
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Animation.Curves;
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
}
