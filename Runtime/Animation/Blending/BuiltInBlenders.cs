#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Mathematics;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Blending
{
    /// <summary>标量浮点数的线性无状态混合策略。</summary>
    public sealed class FloatBlender : IValueBlender<float>
    {
        public static readonly FloatBlender Instance = new();

        public float Zero => 0f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Lerp(float from, float to, float t) => from + (to - from) * t;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Add(float baseValue, float delta) => baseValue + delta;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Subtract(float from, float to) => to - from;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Scale(float value, float scale) => value * scale;
    }

    /// <summary>弧度语义角度的最短弧无状态混合策略。</summary>
    public sealed class AngleBlender : IValueBlender<Angle>
    {
        public static readonly AngleBlender Instance = new();

        public Angle Zero => Angle.Zero;

        /// <summary>按最短弧在两个弧度角之间插值。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float LerpRadians(float fromRadians, float toRadians, float t)
            => Angle.WrapSignedRadians(fromRadians + Angle.ShortestDeltaRadians(fromRadians, toRadians) * t);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Angle Lerp(Angle from, Angle to, float t) => Angle.FromRadians(LerpRadians(from.Radians, to.Radians, t));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Angle Add(Angle baseValue, Angle delta) => Angle.FromRadians(baseValue.Radians + delta.Radians);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Angle Subtract(Angle from, Angle to) => Angle.ShortestDelta(from, to);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Angle Scale(Angle value, float scale) => Angle.FromRadians(value.Radians * scale);
    }

    /// <summary>XNA <see cref="Vector2"/> 线性无状态混合策略。</summary>
    public sealed class Vector2Blender : IValueBlender<Vector2>
    {
        public static readonly Vector2Blender Instance = new();

        public Vector2 Zero => Vector2.Zero;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector2 Lerp(Vector2 from, Vector2 to, float t) => new(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector2 Add(Vector2 baseValue, Vector2 delta) => baseValue + delta;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector2 Subtract(Vector2 from, Vector2 to) => to - from;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector2 Scale(Vector2 value, float scale) => value * scale;
    }

    /// <summary>XNA <see cref="Vector3"/> 线性无状态混合策略。</summary>
    public sealed class Vector3Blender : IValueBlender<Vector3>
    {
        public static readonly Vector3Blender Instance = new();

        public Vector3 Zero => Vector3.Zero;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 Lerp(Vector3 from, Vector3 to, float t)
            => new(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t, from.Z + (to.Z - from.Z) * t);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 Add(Vector3 baseValue, Vector3 delta) => baseValue + delta;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 Subtract(Vector3 from, Vector3 to) => to - from;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 Scale(Vector3 value, float scale) => value * scale;
    }

    /// <summary>XNA <see cref="Vector4"/> 线性无状态混合策略。</summary>
    public sealed class Vector4Blender : IValueBlender<Vector4>
    {
        public static readonly Vector4Blender Instance = new();

        public Vector4 Zero => Vector4.Zero;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector4 Lerp(Vector4 from, Vector4 to, float t)
            => new(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t, from.Z + (to.Z - from.Z) * t, from.W + (to.W - from.W) * t);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector4 Add(Vector4 baseValue, Vector4 delta) => baseValue + delta;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector4 Subtract(Vector4 from, Vector4 to) => to - from;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector4 Scale(Vector4 value, float scale) => value * scale;
    }

    /// <summary>四元数最短弧插值与局部旋转混合策略。</summary>
    public sealed class QuaternionBlender : IValueBlender<Quaternion>
    {
        public static readonly QuaternionBlender Instance = new();

        public Quaternion Zero => Quaternion.Identity;

        public Quaternion Lerp(Quaternion from, Quaternion to, float t)
        {
            from = MathUtils.NormalizeSafe(from);
            to = MathUtils.NormalizeSafe(to);
            float dot = Quaternion.Dot(from, to);
            if (dot < 0f)
            {
                to = -to;
                dot = -dot;
            }

            // 近平行时改用归一化线性插值，避免除以接近零的正弦。
            if (dot > 0.9999f)
                return MathUtils.NormalizeSafe(from + (to - from) * t);

            float theta = MathF.Acos(Math.Clamp(dot, -1f, 1f));
            float sinTheta = MathF.Sin(theta);
            float wa = MathF.Sin((1f - t) * theta) / sinTheta;
            float wb = MathF.Sin(t * theta) / sinTheta;
            return MathUtils.NormalizeSafe(from * wa + to * wb);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Quaternion Add(Quaternion baseValue, Quaternion delta) => MathUtils.NormalizeSafe(MathUtils.NormalizeSafe(baseValue) * MathUtils.NormalizeSafe(delta));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Quaternion Subtract(Quaternion from, Quaternion to) => MathUtils.ShortestDelta(from, to);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Quaternion Scale(Quaternion value, float scale)
            => !float.IsFinite(scale) || scale == 0f ? Quaternion.Identity : MathUtils.FromRotationVector(MathUtils.ToRotationVector(value) * scale);
    }

    /// <summary>XNA <see cref="Color"/> RGBA 浮点混合与安全截断策略。</summary>
    public sealed class ColorBlender : IValueBlender<Color>
    {
        public static readonly ColorBlender Instance = new();

        public Color Zero => new(0, 0, 0, 0);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Color Lerp(Color from, Color to, float t)
        {
            // 按浮点插值并钳位至 [0, 255]，避免 t 越界时字节回绕
            return new Color(
                BlendMath.ClampToByte(from.R + (to.R - from.R) * t),
                BlendMath.ClampToByte(from.G + (to.G - from.G) * t),
                BlendMath.ClampToByte(from.B + (to.B - from.B) * t),
                BlendMath.ClampToByte(from.A + (to.A - from.A) * t));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Color Add(Color baseValue, Color delta)
            => new(
                BlendMath.ClampToByte(baseValue.R + delta.R),
                BlendMath.ClampToByte(baseValue.G + delta.G),
                BlendMath.ClampToByte(baseValue.B + delta.B),
                BlendMath.ClampToByte(baseValue.A + delta.A));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Color Subtract(Color from, Color to)
            => new(
                BlendMath.ClampToByte(to.R - from.R),
                BlendMath.ClampToByte(to.G - from.G),
                BlendMath.ClampToByte(to.B - from.B),
                BlendMath.ClampToByte(to.A - from.A));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Color Scale(Color value, float scale)
            => new(
                BlendMath.ClampToByte(value.R * scale),
                BlendMath.ClampToByte(value.G * scale),
                BlendMath.ClampToByte(value.B * scale),
                BlendMath.ClampToByte(value.A * scale));
    }

    /// <summary>离散值（如 bool、int、enum）无小数插值策略。</summary>
    public sealed class DiscreteBlender<T> : IValueBlender<T>
    {
        public static readonly DiscreteBlender<T> Instance = new();

        public T Zero => default!;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Lerp(T from, T to, float t) => t < 0.5f ? from : to;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Add(T baseValue, T delta) => baseValue;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Subtract(T from, T to) => to;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Scale(T value, float scale) => value;
    }
}
