#nullable enable

using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Foundation.Mathematics;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Curves
{
    /// <summary>无状态曲线片段求值策略，负责 Ease 与 Hermite 段落计算。</summary>
    public interface ICurveSegmentEvaluator<T>
    {
        /// <summary>按已缓动的进度 <paramref name="easedT"/> 在起止值间求值。</summary>
        T EvaluateEase(T from, T to, float easedT);

        /// <summary>按三次 Hermite 样条在段落时长 <paramref name="dt"/> 与归一化进度 <paramref name="u"/> 处求值。</summary>
        T EvaluateHermite(T v0, T outTangent0, T v1, T inTangent1, float dt, float u);
    }

    /// <summary>标量浮点数曲线段落求值器。</summary>
    public sealed class FloatCurveEvaluator : ICurveSegmentEvaluator<float>
    {
        public static readonly FloatCurveEvaluator Instance = new();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float EvaluateEase(float from, float to, float easedT) => FloatBlender.Instance.Lerp(from, to, easedT);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float EvaluateHermite(float v0, float outTangent0, float v1, float inTangent1, float dt, float u)
        {
            float u2 = u * u;
            float u3 = u2 * u;
            float h00 = 2f * u3 - 3f * u2 + 1f;
            float h10 = u3 - 2f * u2 + u;
            float h01 = -2f * u3 + 3f * u2;
            float h11 = u3 - u2;
            return h00 * v0 + h10 * (outTangent0 * dt) + h01 * v1 + h11 * (inTangent1 * dt);
        }
    }

    /// <summary>弧度角度最短弧曲线段落求值器。</summary>
    public sealed class AngleCurveEvaluator : ICurveSegmentEvaluator<Angle>
    {
        public static readonly AngleCurveEvaluator Instance = new();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Angle EvaluateEase(Angle from, Angle to, float easedT) => AngleBlender.Instance.Lerp(from, to, easedT);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Angle EvaluateHermite(Angle v0, Angle outTangent0, Angle v1, Angle inTangent1, float dt, float u)
        {
            // 先沿最短弧展开终点角度，避免 350° ↔ 10° 跨零边界发生大圈回绕
            float start = v0.Radians;
            float target = start + Angle.ShortestDeltaRadians(start, v1.Radians);
            float rad = FloatCurveEvaluator.Instance.EvaluateHermite(start, outTangent0.Radians, target, inTangent1.Radians, dt, u);
            return Angle.FromRadians(Angle.WrapSignedRadians(rad));
        }
    }

    /// <summary>XNA <see cref="Vector2"/> 曲线段落求值器。</summary>
    public sealed class Vector2CurveEvaluator : ICurveSegmentEvaluator<Vector2>
    {
        public static readonly Vector2CurveEvaluator Instance = new();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector2 EvaluateEase(Vector2 from, Vector2 to, float easedT) => Vector2Blender.Instance.Lerp(from, to, easedT);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector2 EvaluateHermite(Vector2 v0, Vector2 outTangent0, Vector2 v1, Vector2 inTangent1, float dt, float u)
        {
            float u2 = u * u;
            float u3 = u2 * u;
            float h00 = 2f * u3 - 3f * u2 + 1f;
            float h10 = (u3 - 2f * u2 + u) * dt;
            float h01 = -2f * u3 + 3f * u2;
            float h11 = (u3 - u2) * dt;
            return new Vector2(
                h00 * v0.X + h10 * outTangent0.X + h01 * v1.X + h11 * inTangent1.X,
                h00 * v0.Y + h10 * outTangent0.Y + h01 * v1.Y + h11 * inTangent1.Y);
        }
    }

    /// <summary>XNA <see cref="Vector3"/> 曲线段落求值器。</summary>
    public sealed class Vector3CurveEvaluator : ICurveSegmentEvaluator<Vector3>
    {
        public static readonly Vector3CurveEvaluator Instance = new();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 EvaluateEase(Vector3 from, Vector3 to, float easedT) => Vector3Blender.Instance.Lerp(from, to, easedT);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 EvaluateHermite(Vector3 v0, Vector3 outTangent0, Vector3 v1, Vector3 inTangent1, float dt, float u)
        {
            float u2 = u * u;
            float u3 = u2 * u;
            float h00 = 2f * u3 - 3f * u2 + 1f;
            float h10 = (u3 - 2f * u2 + u) * dt;
            float h01 = -2f * u3 + 3f * u2;
            float h11 = (u3 - u2) * dt;
            return new Vector3(
                h00 * v0.X + h10 * outTangent0.X + h01 * v1.X + h11 * inTangent1.X,
                h00 * v0.Y + h10 * outTangent0.Y + h01 * v1.Y + h11 * inTangent1.Y,
                h00 * v0.Z + h10 * outTangent0.Z + h01 * v1.Z + h11 * inTangent1.Z);
        }
    }

    /// <summary>XNA <see cref="Vector4"/> 曲线段落求值器。</summary>
    public sealed class Vector4CurveEvaluator : ICurveSegmentEvaluator<Vector4>
    {
        public static readonly Vector4CurveEvaluator Instance = new();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector4 EvaluateEase(Vector4 from, Vector4 to, float easedT) => Vector4Blender.Instance.Lerp(from, to, easedT);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector4 EvaluateHermite(Vector4 v0, Vector4 outTangent0, Vector4 v1, Vector4 inTangent1, float dt, float u)
        {
            float u2 = u * u;
            float u3 = u2 * u;
            float h00 = 2f * u3 - 3f * u2 + 1f;
            float h10 = (u3 - 2f * u2 + u) * dt;
            float h01 = -2f * u3 + 3f * u2;
            float h11 = (u3 - u2) * dt;
            return new Vector4(
                h00 * v0.X + h10 * outTangent0.X + h01 * v1.X + h11 * inTangent1.X,
                h00 * v0.Y + h10 * outTangent0.Y + h01 * v1.Y + h11 * inTangent1.Y,
                h00 * v0.Z + h10 * outTangent0.Z + h01 * v1.Z + h11 * inTangent1.Z,
                h00 * v0.W + h10 * outTangent0.W + h01 * v1.W + h11 * inTangent1.W);
        }
    }

    /// <summary>四元数旋转曲线段落求值器。</summary>
    public sealed class QuaternionCurveEvaluator : ICurveSegmentEvaluator<Quaternion>
    {
        public static readonly QuaternionCurveEvaluator Instance = new();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Quaternion EvaluateEase(Quaternion from, Quaternion to, float easedT) => QuaternionBlender.Instance.Lerp(from, to, easedT);

        public Quaternion EvaluateHermite(Quaternion v0, Quaternion outTangent0, Quaternion v1, Quaternion inTangent1, float dt, float u)
        {
            v0 = MathUtils.NormalizeSafe(v0);
            v1 = MathUtils.NormalizeSafe(v1);
            if (Quaternion.Dot(v0, v1) < 0f)
            {
                v1 = -v1;
                inTangent1 = -inTangent1;
            }

            float u2 = u * u;
            float u3 = u2 * u;
            float h00 = 2f * u3 - 3f * u2 + 1f;
            float h10 = (u3 - 2f * u2 + u) * dt;
            float h01 = -2f * u3 + 3f * u2;
            float h11 = (u3 - u2) * dt;
            return MathUtils.NormalizeSafe(v0 * h00 + outTangent0 * h10 + v1 * h01 + inTangent1 * h11);
        }
    }

    /// <summary>XNA <see cref="Color"/> 曲线段落求值器（安全截断至 [0, 255]）。</summary>
    public sealed class ColorCurveEvaluator : ICurveSegmentEvaluator<Color>
    {
        public static readonly ColorCurveEvaluator Instance = new();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Color EvaluateEase(Color from, Color to, float easedT) => ColorBlender.Instance.Lerp(from, to, easedT);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Color EvaluateHermite(Color v0, Color outTangent0, Color v1, Color inTangent1, float dt, float u)
        {
            float u2 = u * u;
            float u3 = u2 * u;
            float h00 = 2f * u3 - 3f * u2 + 1f;
            float h10 = (u3 - 2f * u2 + u) * dt;
            float h01 = -2f * u3 + 3f * u2;
            float h11 = (u3 - u2) * dt;
            return new Color(
                BlendMath.ClampToByte(h00 * v0.R + h10 * outTangent0.R + h01 * v1.R + h11 * inTangent1.R),
                BlendMath.ClampToByte(h00 * v0.G + h10 * outTangent0.G + h01 * v1.G + h11 * inTangent1.G),
                BlendMath.ClampToByte(h00 * v0.B + h10 * outTangent0.B + h01 * v1.B + h11 * inTangent1.B),
                BlendMath.ClampToByte(h00 * v0.A + h10 * outTangent0.A + h01 * v1.A + h11 * inTangent1.A));
        }
    }

    /// <summary>离散类型曲线段落求值器。</summary>
    public sealed class DiscreteCurveEvaluator<T> : ICurveSegmentEvaluator<T>
    {
        public static readonly DiscreteCurveEvaluator<T> Instance = new();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T EvaluateEase(T from, T to, float easedT) => DiscreteBlender<T>.Instance.Lerp(from, to, easedT);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T EvaluateHermite(T v0, T outTangent0, T v1, T inTangent1, float dt, float u) => u < 0.5f ? v0 : v1;
    }

    /// <summary>按值类型静态解析默认曲线求值器的缓存入口（热路径零分配）。</summary>
    public static class DefaultCurveEvaluator<T>
    {
        public static readonly ICurveSegmentEvaluator<T> Instance = Resolve();

        private static ICurveSegmentEvaluator<T> Resolve()
        {
            if (typeof(T) == typeof(float))
                return (ICurveSegmentEvaluator<T>)(object)FloatCurveEvaluator.Instance;
            if (typeof(T) == typeof(Angle))
                return (ICurveSegmentEvaluator<T>)(object)AngleCurveEvaluator.Instance;
            if (typeof(T) == typeof(Vector2))
                return (ICurveSegmentEvaluator<T>)(object)Vector2CurveEvaluator.Instance;
            if (typeof(T) == typeof(Vector3))
                return (ICurveSegmentEvaluator<T>)(object)Vector3CurveEvaluator.Instance;
            if (typeof(T) == typeof(Vector4))
                return (ICurveSegmentEvaluator<T>)(object)Vector4CurveEvaluator.Instance;
            if (typeof(T) == typeof(Quaternion))
                return (ICurveSegmentEvaluator<T>)(object)QuaternionCurveEvaluator.Instance;
            if (typeof(T) == typeof(Color))
                return (ICurveSegmentEvaluator<T>)(object)ColorCurveEvaluator.Instance;

            return DiscreteCurveEvaluator<T>.Instance;
        }
    }
}
