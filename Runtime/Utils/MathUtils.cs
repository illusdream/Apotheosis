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
        /// <summary>将输入值按长度 <paramref name="length"/> 循环折叠到区间 [0, <paramref name="length"/>)。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Repeat(float t, float length)
        {
            if (length <= 0f || !float.IsFinite(length) || !float.IsFinite(t))
                return 0f;

            float r = t % length;
            if (r < 0f)
            {
                r += length;
                // 极小负值加上 length 可能舍入到 length，收口到 0 以严格保证 [0, length)。
                return r >= length ? 0f : r;
            }

            // 消除负整圈取模产生的 -0.0。
            return r == 0f ? 0f : r;
        }

        /// <summary>将双精度输入值按长度 <paramref name="length"/> 循环折叠到区间 [0, <paramref name="length"/>)。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static double Repeat(double t, double length)
        {
            if (length <= 0d || !double.IsFinite(length) || !double.IsFinite(t))
                return 0d;

            double r = t % length;
            if (r < 0d)
            {
                r += length;
                return r >= length ? 0d : r;
            }

            return r == 0d ? 0d : r;
        }

        /// <summary>将输入值按长度 <paramref name="length"/> 往返折叠到区间 [0, <paramref name="length"/>]。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float PingPong(float t, float length)
        {
            if (length <= 0f || !float.IsFinite(length) || !float.IsFinite(t))
                return 0f;

            float period = 2f * length;
            float phase = MathF.Abs(t % period);
            return phase <= length ? phase : period - phase;
        }

        /// <summary>将双精度输入值按长度 <paramref name="length"/> 往返折叠到区间 [0, <paramref name="length"/>]。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static double PingPong(double t, double length)
        {
            if (length <= 0d || !double.IsFinite(length) || !double.IsFinite(t))
                return 0d;

            double period = 2d * length;
            double phase = Math.Abs(t % period);
            return phase <= length ? phase : period - phase;
        }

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

        /// <summary>提取非剪切变换矩阵的归一化局部各轴方向（消除缩放幅度，保留旋转与负缩放镜像手性）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ExtractNormalizedAxes(in Matrix matrix, out Vector3 right, out Vector3 up, out Vector3 forward)
        {
            // FNA 行向量矩阵前三行分别对应局部 X/Y/Z 轴在世界空间的方向；分别归一化以消除缩放幅度并保留负缩放镜像手性
            right = new Vector3(matrix.M11, matrix.M12, matrix.M13);
            up = new Vector3(matrix.M21, matrix.M22, matrix.M23);
            forward = new Vector3(matrix.M31, matrix.M32, matrix.M33);

            float lenX = right.LengthSquared();
            right = float.IsFinite(lenX) && lenX > 1e-12f ? right / MathF.Sqrt(lenX) : Vector3.UnitX;
            float lenY = up.LengthSquared();
            up = float.IsFinite(lenY) && lenY > 1e-12f ? up / MathF.Sqrt(lenY) : Vector3.UnitY;
            float lenZ = forward.LengthSquared();
            forward = float.IsFinite(lenZ) && lenZ > 1e-12f ? forward / MathF.Sqrt(lenZ) : Vector3.UnitZ;
        }

        /// <summary>将局部 3D 方向向量变换到世界空间（保留旋转与负缩放镜像手性，剥离缩放幅度）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 TransformLocalDirection(Vector3 localDirection, in Matrix worldMatrix)
        {
            ExtractNormalizedAxes(in worldMatrix, out Vector3 right, out Vector3 up, out Vector3 forward);
            return right * localDirection.X + up * localDirection.Y + forward * localDirection.Z;
        }

        /// <summary>基于矩阵 XY 平面投影轴向将局部 2D 方向向量变换到世界空间（保留旋转与负缩放镜像手性，剥离缩放幅度）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector2 TransformLocalDirection2D(Vector2 localDirection, in Matrix worldMatrix)
        {
            Vector2 axisX = new(worldMatrix.M11, worldMatrix.M12);
            Vector2 axisY = new(worldMatrix.M21, worldMatrix.M22);

            float lenX = axisX.LengthSquared();
            axisX = float.IsFinite(lenX) && lenX > 1e-12f ? axisX / MathF.Sqrt(lenX) : Vector2.UnitX;
            float lenY = axisY.LengthSquared();
            axisY = float.IsFinite(lenY) && lenY > 1e-12f ? axisY / MathF.Sqrt(lenY) : Vector2.UnitY;

            return axisX * localDirection.X + axisY * localDirection.Y;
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
