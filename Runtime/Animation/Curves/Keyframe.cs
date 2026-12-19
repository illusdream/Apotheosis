#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Curves
{
    /// <summary>相邻关键帧之间的插值模式。</summary>
    public enum CurveInterpolation : byte
    {
        /// <summary>阶跃保持前一个关键帧的值，直至到达下一个关键帧时刻。</summary>
        Step = 0,
        /// <summary>按 <see cref="EaseType"/> 缓动曲线结合对应类型 Blender 插值。</summary>
        Ease = 1,
        /// <summary>三次 Hermite 样条插值（使用切线斜率）。</summary>
        Hermite = 2,
    }

    /// <summary>曲线首尾时间范围外的折叠包裹模式。</summary>
    public enum WrapMode : byte
    {
        /// <summary>钳位在首帧或尾帧的值。</summary>
        Clamp = 0,
        /// <summary>按曲线总时长周期循环。</summary>
        Loop = 1,
        /// <summary>按曲线总时长往返镜像播放。</summary>
        PingPong = 2,
    }

    /// <summary>泛型动画曲线关键帧数据。</summary>
    [JsonModel]
    public readonly partial struct Keyframe<T> : IEquatable<Keyframe<T>>
    {
        /// <summary>关键帧所在时间戳（有限浮点数）。</summary>
        [JsonField("t")]
        public float Time { get; }

        /// <summary>关键帧取值。</summary>
        [JsonField("v")]
        public T Value { get; }

        /// <summary>从此关键帧过渡到下一关键帧的插值模式。</summary>
        [JsonField("mode")]
        public CurveInterpolation Interpolation { get; }

        /// <summary><see cref="CurveInterpolation.Ease"/> 模式下的缓动曲线类型。</summary>
        [JsonField("ease", WriteIf = nameof(IsEase))]
        public EaseType Ease { get; }

        /// <summary><see cref="CurveInterpolation.Hermite"/> 模式下的入切线斜率。</summary>
        [JsonField("in", WriteIf = nameof(ShouldWriteInTangent), CustomRead = nameof(ReadTangent))]
        public T InTangent { get; }

        /// <summary><see cref="CurveInterpolation.Hermite"/> 模式下的出切线斜率。</summary>
        [JsonField("out", WriteIf = nameof(IsHermite), CustomRead = nameof(ReadTangent))]
        public T OutTangent { get; }

        private bool IsEase => Interpolation == CurveInterpolation.Ease;
        private bool IsHermite => Interpolation == CurveInterpolation.Hermite;
        // 混合插值段（如 Hermite -> Ease）尾帧仍需读取入切线，非默认值时一并写出。
        private bool ShouldWriteInTangent => Interpolation == CurveInterpolation.Hermite || !EqualityComparer<T>.Default.Equals(InTangent, default!);

        /// <summary>构造关键帧。</summary>
        [JsonConstructor]
        public Keyframe(float time, T value, CurveInterpolation interpolation = CurveInterpolation.Ease, EaseType ease = EaseType.Linear, T inTangent = default!, T outTangent = default!)
        {
            if (!float.IsFinite(time))
                throw new ArgumentOutOfRangeException(nameof(time), time, "Keyframe time must be finite.");

            Time = time;
            Value = value;
            Interpolation = interpolation;
            Ease = ease;
            InTangent = inTangent;
            OutTangent = outTangent;
        }

        /// <summary>创建阶跃模式关键帧。</summary>
        public static Keyframe<T> Step(float time, T value) => new(time, value, CurveInterpolation.Step);

        /// <summary>创建缓动模式关键帧。</summary>
        public static Keyframe<T> Eased(float time, T value, EaseType ease = EaseType.Linear) => new(time, value, CurveInterpolation.Ease, ease);

        /// <summary>创建三次 Hermite 样条关键帧。</summary>
        public static Keyframe<T> Hermite(float time, T value, T inTangent, T outTangent)
            => new(time, value, CurveInterpolation.Hermite, EaseType.Linear, inTangent, outTangent);

        public bool Equals(Keyframe<T> other)
        {
            EqualityComparer<T> cmp = EqualityComparer<T>.Default;
            return Time.Equals(other.Time)
                   && Interpolation == other.Interpolation
                   && Ease == other.Ease
                   && cmp.Equals(Value, other.Value)
                   && cmp.Equals(InTangent, other.InTangent)
                   && cmp.Equals(OutTangent, other.OutTangent);
        }

        public override bool Equals(object? obj) => obj is Keyframe<T> other && Equals(other);

        public override int GetHashCode()
            => HashCode.Combine(Time, Value, Interpolation, Ease, InTangent, OutTangent);

        public static bool operator ==(Keyframe<T> left, Keyframe<T> right) => left.Equals(right);
        public static bool operator !=(Keyframe<T> left, Keyframe<T> right) => !left.Equals(right);

        private static T ReadTangent(ref Utf8JsonReader reader, IValueCodec<T> codec)
        {
            // 四元数导数切线可能为零或非单位长度，必须绕过归一化读取。
            if (typeof(T) == typeof(Quaternion))
            {
                Quaternion raw = JsonPrimitives.ReadQuaternionRaw(ref reader);
                return Unsafe.As<Quaternion, T>(ref raw);
            }
            return codec.Read(ref reader);
        }
    }
}
