#nullable enable

using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Blending
{
    /// <summary>片段混合模式。</summary>
    public enum ClipBlendMode : byte
    {
        /// <summary>按权重覆盖基础值。</summary>
        Override = 0,
        /// <summary>将加权增量叠加到基础值。</summary>
        Additive = 1,
    }

    /// <summary>无状态类型混合数学策略接口。</summary>
    public interface IValueBlender<TValue>
    {
        /// <summary>零值或中性基值。</summary>
        TValue Zero { get; }

        /// <summary>在起止值之间按进度 <paramref name="t"/> 执行插值。</summary>
        TValue Lerp(TValue from, TValue to, float t);

        /// <summary>将增量 <paramref name="delta"/> 叠加到基值上。</summary>
        TValue Add(TValue baseValue, TValue delta);

        /// <summary>计算从 <paramref name="from"/> 到 <paramref name="to"/> 的有符号差值。</summary>
        TValue Subtract(TValue from, TValue to);

        /// <summary>按比例缩放增量值。</summary>
        TValue Scale(TValue value, float scale);
    }

    /// <summary>面向每帧多通道混合的零 GC 结构体累加器接口。</summary>
    public interface IValueAccumulator<TValue>
    {
        /// <summary>重置本帧累加状态。</summary>
        void Reset();

        /// <summary>以覆盖模式累加通道值与权重。</summary>
        void AccumulateOverride(TValue value, float weight);

        /// <summary>以叠加模式累加增量值与权重。</summary>
        void AccumulateAdditive(TValue delta, float weight);

        /// <summary>结合默认态结算本帧最终混合结果。</summary>
        TValue Resolve(TValue defaultValue);
    }

    internal static class BlendMath
    {
        // 单位向量加权和长度平方低于此阈值视为反向抵消（避免 MathF.Sin(π) 浮点残余引发方向跳变）
        internal const float AngleCancelThresholdSq = 1e-10f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsValidPositiveWeight(float weight)
            => weight > 0f && weight < float.PositiveInfinity;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsFinite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsFinite(Vector4 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static byte ClampToByte(float value)
        {
            // 显式拦截 NaN 与负值，避免转换为 byte 时发生下溢回绕
            if (!(value > 0f))
                return 0;
            if (value >= 255f)
                return 255;
            return (byte)(value + 0.5f);
        }
    }
}
