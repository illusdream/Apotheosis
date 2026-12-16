#nullable enable

using System;
using System.Runtime.CompilerServices;

namespace Apotheosis.Runtime.Foundation.Mathematics
{
    /// <summary>弧度语义角度值类型，提供最短弧差值、区间折叠与角度/弧度互转。</summary>
    public readonly struct Angle : IEquatable<Angle>
    {
        /// <summary>角度转弧度常量（π / 180）。</summary>
        public const float DegToRad = MathF.PI / 180f;

        /// <summary>弧度转角度常量（180 / π）。</summary>
        public const float RadToDeg = 180f / MathF.PI;

        /// <summary>完整一圈的弧度值（2π）。</summary>
        public const float TwoPi = MathF.PI * 2f;

        /// <summary>零角度。</summary>
        public static Angle Zero => default;

        /// <summary>内部存储的弧度值。</summary>
        public float Radians { get; }

        /// <summary>对应的角度值（度）。</summary>
        public float Degrees => Radians * RadToDeg;

        /// <summary>使用弧度构造角度值。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Angle(float radians) => Radians = radians;

        /// <summary>从弧度构造角度值。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Angle FromRadians(float radians) => new(radians);

        /// <summary>从角度（度）构造角度值。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Angle FromDegrees(float degrees) => new(degrees * DegToRad);

        /// <summary>将角度（度）转换为弧度。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ToRadians(float degrees) => degrees * DegToRad;

        /// <summary>将弧度转换为角度（度）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ToDegrees(float radians) => radians * RadToDeg;

        /// <summary>将弧度规范化至 (-π, π] 区间。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float WrapSignedRadians(float radians)
        {
            if (!float.IsFinite(radians))
                return 0f;

            float wrapped = (radians + MathF.PI) % TwoPi;
            if (wrapped <= 0f)
                wrapped += TwoPi;
            return wrapped - MathF.PI;
        }

        /// <summary>将弧度规范化至 [0, 2π) 区间。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float WrapPositiveRadians(float radians)
        {
            if (!float.IsFinite(radians))
                return 0f;

            float wrapped = radians % TwoPi;
            if (wrapped < 0f)
                wrapped += TwoPi;
            // 防止极小负值加上 2π 后因浮点舍入恰好等于 2π
            return wrapped >= TwoPi ? 0f : wrapped;
        }

        /// <summary>计算从 <paramref name="fromRadians"/> 到 <paramref name="toRadians"/> 的最短有符号弧度差，范围 (-π, π]。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ShortestDeltaRadians(float fromRadians, float toRadians)
        {
            if (!float.IsFinite(fromRadians) || !float.IsFinite(toRadians))
                return 0f;
            return WrapSignedRadians(toRadians - fromRadians);
        }

        /// <summary>计算两个角度之间的最短有符号角差。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Angle ShortestDelta(Angle from, Angle to) => new(ShortestDeltaRadians(from.Radians, to.Radians));

        /// <summary>返回规范化到 (-π, π] 的角度。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Angle WrapSigned() => new(WrapSignedRadians(Radians));

        /// <summary>返回规范化到 [0, 2π) 的角度。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Angle WrapPositive() => new(WrapPositiveRadians(Radians));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Angle operator +(Angle a, Angle b) => new(a.Radians + b.Radians);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Angle operator -(Angle a, Angle b) => new(a.Radians - b.Radians);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Angle operator -(Angle a) => new(-a.Radians);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Angle operator *(Angle a, float scale) => new(a.Radians * scale);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Angle operator *(float scale, Angle a) => new(a.Radians * scale);

        public static bool operator ==(Angle left, Angle right) => left.Equals(right);
        public static bool operator !=(Angle left, Angle right) => !left.Equals(right);

        public bool Equals(Angle other) => Radians.Equals(other.Radians);
        public override bool Equals(object? obj) => obj is Angle other && Equals(other);
        public override int GetHashCode() => Radians.GetHashCode();
        public override string ToString() => $"{Degrees:F2}° ({Radians:F4} rad)";
    }
}
