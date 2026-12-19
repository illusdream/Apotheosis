#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Utils;

namespace Apotheosis.Runtime.Animation.Blending
{
    /// <summary>片段头尾缓入/缓出权重包络与交叉淡化计算工具。</summary>
    [JsonModel]
    public readonly partial struct BlendEnvelope : IEquatable<BlendEnvelope>
    {
        /// <summary>无缓入缓出的硬切换包络。</summary>
        public static BlendEnvelope None => default;

        /// <summary>片段头部缓入时长。</summary>
        [JsonField("easeIn")]
        public float EaseInDuration { get; }

        /// <summary>片段尾部缓出时长。</summary>
        [JsonField("easeOut")]
        public float EaseOutDuration { get; }

        /// <summary>缓入阶段使用的缓动曲线。</summary>
        [JsonField("easeInType")]
        public EaseType EaseInType { get; }

        /// <summary>缓出阶段使用的缓动曲线。</summary>
        [JsonField("easeOutType")]
        public EaseType EaseOutType { get; }

        /// <summary>构造片段权重包络。</summary>
        [JsonConstructor]
        public BlendEnvelope(float easeInDuration = 0f, float easeOutDuration = 0f, EaseType easeInType = EaseType.Linear, EaseType easeOutType = EaseType.Linear)
        {
            EaseInDuration = easeInDuration > 0f && float.IsFinite(easeInDuration) ? easeInDuration : 0f;
            EaseOutDuration = easeOutDuration > 0f && float.IsFinite(easeOutDuration) ? easeOutDuration : 0f;
            EaseInType = easeInType;
            EaseOutType = easeOutType;
        }

        /// <summary>计算片段局部时间 <paramref name="localTime"/> 在总时长 <paramref name="clipDuration"/> 内的权重（0..1）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Evaluate(float localTime, float clipDuration)
        {
            if (!(clipDuration > 0f) || float.IsInfinity(clipDuration) || !float.IsFinite(localTime))
                return 0f;

            if (localTime < 0f || localTime > clipDuration)
                return 0f;

            float easeIn = EaseInDuration > 0f && float.IsFinite(EaseInDuration) ? EaseInDuration : 0f;
            float easeOut = EaseOutDuration > 0f && float.IsFinite(EaseOutDuration) ? EaseOutDuration : 0f;

            // 缓入与缓出时长之和超过片段总时长时按比例缩放，防止重叠区产生权重突变或负值
            float totalEase = easeIn + easeOut;
            if (totalEase > clipDuration)
            {
                float scale = clipDuration / totalEase;
                easeIn *= scale;
                easeOut *= scale;
            }

            if (easeIn > 0f && localTime < easeIn)
                return MathUtils.EvaluateEase(EaseInType, localTime / easeIn);

            float outStart = clipDuration - easeOut;
            if (easeOut > 0f && localTime > outStart)
                return 1f - MathUtils.EvaluateEase(EaseOutType, (localTime - outStart) / easeOut);

            return 1f;
        }

        /// <summary>计算绝对时间 <paramref name="time"/> 在片段区间 [<paramref name="clipStart"/>, <paramref name="clipStart"/> + <paramref name="clipDuration"/>] 内的权重。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float EvaluateRange(float time, float clipStart, float clipDuration)
        {
            if (!float.IsFinite(time) || !float.IsFinite(clipStart))
                return 0f;
            return Evaluate(time - clipStart, clipDuration);
        }

        /// <summary>计算交叉淡化归一化进度（0..1）对应的新片段淡入权重。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvaluateCrossfade(float progress, EaseType ease = EaseType.Linear)
            => MathUtils.EvaluateEase(ease, progress);

        /// <summary>计算交叉淡化归一化进度对应的旧/新片段互补权重对。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static (float OutWeight, float InWeight) EvaluateCrossfadeWeights(float progress, EaseType ease = EaseType.Linear)
        {
            float inWeight = MathUtils.EvaluateEase(ease, progress);
            return (1f - inWeight, inWeight);
        }

        public bool Equals(BlendEnvelope other)
            => EaseInDuration.Equals(other.EaseInDuration)
               && EaseOutDuration.Equals(other.EaseOutDuration)
               && EaseInType == other.EaseInType
               && EaseOutType == other.EaseOutType;

        public override bool Equals(object? obj) => obj is BlendEnvelope other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(EaseInDuration, EaseOutDuration, EaseInType, EaseOutType);
        public static bool operator ==(BlendEnvelope left, BlendEnvelope right) => left.Equals(right);
        public static bool operator !=(BlendEnvelope left, BlendEnvelope right) => !left.Equals(right);
    }
}
