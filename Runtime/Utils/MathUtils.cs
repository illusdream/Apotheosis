#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Utils
{
    /// <summary>通用缓动曲线类型。</summary>
    [SkipEnumDoc]
    public enum EaseType : byte
    {
        Linear = 0,
        InQuad = 1,
        OutQuad = 2,
        InOutQuad = 3,
        InCubic = 4,
        OutCubic = 5,
        InOutCubic = 6,
        SmoothStep = 7,
        /// <summary>钟形曲线（<c>sin(π·t)</c>，起点与终点归零、中点为 1，适合淡入淡出）。</summary>
        Bell = 8,
    }

    /// <summary>通用无状态数学与缓动曲线工具。</summary>
    public static class MathUtils
    {
        /// <summary>判断四元数的所有分量是否有限。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsFinite(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

        /// <summary>归一化四元数，无效或接近零时返回单位旋转。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion NormalizeSafe(Quaternion q)
        {
            float lenSq = q.LengthSquared();
            if (!IsFinite(q) || lenSq < 1e-12f)
                return Quaternion.Identity;

            return q * (1f / MathF.Sqrt(lenSq));
        }

        /// <summary>计算从起点到终点的局部最短弧旋转。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion ShortestDelta(Quaternion from, Quaternion to)
        {
            from = NormalizeSafe(from);
            to = NormalizeSafe(to);
            Quaternion delta = NormalizeSafe(Quaternion.Conjugate(from) * to);
            return delta.W < 0f ? -delta : delta;
        }

        /// <summary>将四元数转为最短弧旋转向量（弧度）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 ToRotationVector(Quaternion q)
        {
            q = NormalizeSafe(q);
            if (q.W < 0f)
                q = -q;

            // 小角度下用一阶展开，避免除以接近零的半角正弦。
            float sinHalfSq = q.X * q.X + q.Y * q.Y + q.Z * q.Z;
            if (sinHalfSq <= 1e-12f)
                return new Vector3(2f * q.X, 2f * q.Y, 2f * q.Z);

            float sinHalf = MathF.Sqrt(sinHalfSq);
            float angle = 2f * MathF.Atan2(sinHalf, q.W);
            return new Vector3(q.X, q.Y, q.Z) * (angle / sinHalf);
        }

        /// <summary>将旋转向量（弧度）转为单位四元数。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion FromRotationVector(Vector3 rotationVector)
        {
            if (!float.IsFinite(rotationVector.X) || !float.IsFinite(rotationVector.Y) || !float.IsFinite(rotationVector.Z))
                return Quaternion.Identity;

            float angleSq = rotationVector.LengthSquared();
            if (angleSq == 0f)
                return Quaternion.Identity;
            if (angleSq <= 1e-12f)
                return NormalizeSafe(new Quaternion(rotationVector * 0.5f, 1f));

            float angle = MathF.Sqrt(angleSq);
            float half = 0.5f * angle;
            float s = MathF.Sin(half) / angle;
            return new Quaternion(rotationVector * s, MathF.Cos(half));
        }

        /// <summary>按指定缓动曲线计算归一化进度 <paramref name="t"/>（0..1）对应的插值系数。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvaluateEase(EaseType ease, float t)
        {
            // 显式拦截 NaN 并钳位至 [0, 1]（Math.Clamp 会透传 NaN）
            if (!(t > 0f))
                t = 0f;
            else if (t >= 1f)
                t = 1f;
            switch (ease)
            {
                case EaseType.InQuad:
                    return t * t;

                case EaseType.OutQuad:
                {
                    float inv = 1f - t;
                    return 1f - inv * inv;
                }

                case EaseType.InOutQuad:
                {
                    if (t < 0.5f)
                        return 2f * t * t;
                    float u = -2f * t + 2f;
                    return 1f - u * u * 0.5f;
                }

                case EaseType.InCubic:
                    return t * t * t;

                case EaseType.OutCubic:
                {
                    float inv = 1f - t;
                    return 1f - inv * inv * inv;
                }

                case EaseType.InOutCubic:
                {
                    if (t < 0.5f)
                        return 4f * t * t * t;
                    float u = -2f * t + 2f;
                    return 1f - u * u * u * 0.5f;
                }

                case EaseType.SmoothStep:
                    return t * t * (3f - 2f * t);

                case EaseType.Bell:
                    // 端点精确归零，避免 MathF.Sin(MathF.PI) 浮点残余产生微小负值
                    return t <= 0f || t >= 1f ? 0f : MathF.Sin(t * MathF.PI);

                default:
                    return t;
            }
        }
    }
}
