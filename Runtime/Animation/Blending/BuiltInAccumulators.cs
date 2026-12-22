#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Mathematics;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Blending
{
    /// <summary>支持按自身覆盖权重纯自归一化结算的零 GC 结构体累加器接口。</summary>
    public interface INormalizedAccumulator<TValue> : IValueAccumulator<TValue>
    {
        /// <summary>存在覆盖样本时按自身覆盖权重纯自归一化，否则以 <paramref name="defaultValue"/> 为基值叠加增量。</summary>
        TValue ResolveNormalized(TValue defaultValue);
    }

    /// <summary>标量浮点数的零 GC 结构体累加器。</summary>
    public struct FloatAccumulator : INormalizedAccumulator<float>
    {
        private float _overrideSum;
        private float _overrideWeight;
        private float _additiveSum;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Reset()
        {
            _overrideSum = 0f;
            _overrideWeight = 0f;
            _additiveSum = 0f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateOverride(float value, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !float.IsFinite(value))
                return;

            _overrideSum += value * weight;
            _overrideWeight += weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateAdditive(float delta, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !float.IsFinite(delta))
                return;

            _additiveSum += delta * weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly float Resolve(float defaultValue)
        {
            float baseValue;
            if (_overrideWeight <= 0f)
                baseValue = defaultValue;
            else if (_overrideWeight < 1f)
                baseValue = _overrideSum + defaultValue * (1f - _overrideWeight);
            else
                baseValue = _overrideSum / _overrideWeight;

            return baseValue + _additiveSum;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly float ResolveNormalized(float defaultValue)
            => _overrideWeight > 0f ? _overrideSum / _overrideWeight + _additiveSum : defaultValue + _additiveSum;
    }

    /// <summary>基于单位向量加权累加的弧度角度零 GC 结构体累加器。</summary>
    public struct AngleAccumulator : INormalizedAccumulator<Angle>
    {
        private float _cosSum;
        private float _sinSum;
        private float _overrideWeight;
        private float _additiveRadians;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Reset()
        {
            _cosSum = 0f;
            _sinSum = 0f;
            _overrideWeight = 0f;
            _additiveRadians = 0f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateOverride(Angle value, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !float.IsFinite(value.Radians))
                return;

            (float sin, float cos) = MathF.SinCos(value.Radians);
            _cosSum += cos * weight;
            _sinSum += sin * weight;
            _overrideWeight += weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateAdditive(Angle delta, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !float.IsFinite(delta.Radians))
                return;

            _additiveRadians += delta.Radians * weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Angle Resolve(Angle defaultValue)
        {
            if (_overrideWeight <= 0f)
                return _additiveRadians == 0f ? defaultValue : Angle.FromRadians(defaultValue.Radians + _additiveRadians);

            float avgCos;
            float avgSin;
            if (_overrideWeight < 1f)
            {
                // 剩余权重 (1 - w) 以默认角单位向量平滑补回，确保跨零边界连续
                float rem = 1f - _overrideWeight;
                (float defSin, float defCos) = MathF.SinCos(defaultValue.Radians);
                avgCos = _cosSum + defCos * rem;
                avgSin = _sinSum + defSin * rem;
            }
            else
            {
                // 按总权重归一化后再判定反向抵消，使阈值与权重绝对大小无关
                float invWeight = 1f / _overrideWeight;
                avgCos = _cosSum * invWeight;
                avgSin = _sinSum * invWeight;
            }

            float baseRadians = (avgCos * avgCos + avgSin * avgSin) < BlendMath.AngleCancelThresholdSq
                ? defaultValue.Radians
                : MathF.Atan2(avgSin, avgCos);

            return Angle.FromRadians(baseRadians + _additiveRadians);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Angle ResolveNormalized(Angle defaultValue)
        {
            if (_overrideWeight <= 0f)
                return _additiveRadians == 0f ? defaultValue : Angle.FromRadians(defaultValue.Radians + _additiveRadians);

            float avgCos = _cosSum / _overrideWeight;
            float avgSin = _sinSum / _overrideWeight;
            float baseRadians = (avgCos * avgCos + avgSin * avgSin) < BlendMath.AngleCancelThresholdSq
                ? defaultValue.Radians
                : MathF.Atan2(avgSin, avgCos);

            return Angle.FromRadians(baseRadians + _additiveRadians);
        }
    }

    /// <summary>XNA <see cref="Vector2"/> 的零 GC 结构体累加器。</summary>
    public struct Vector2Accumulator : INormalizedAccumulator<Vector2>
    {
        private Vector2 _overrideSum;
        private float _overrideWeight;
        private Vector2 _additiveSum;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Reset()
        {
            _overrideSum = Vector2.Zero;
            _overrideWeight = 0f;
            _additiveSum = Vector2.Zero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateOverride(Vector2 value, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !BlendMath.IsFinite(value))
                return;

            _overrideSum.X += value.X * weight;
            _overrideSum.Y += value.Y * weight;
            _overrideWeight += weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateAdditive(Vector2 delta, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !BlendMath.IsFinite(delta))
                return;

            _additiveSum.X += delta.X * weight;
            _additiveSum.Y += delta.Y * weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Vector2 Resolve(Vector2 defaultValue)
        {
            Vector2 baseValue;
            if (_overrideWeight <= 0f)
            {
                baseValue = defaultValue;
            }
            else if (_overrideWeight < 1f)
            {
                float rem = 1f - _overrideWeight;
                baseValue = new Vector2(_overrideSum.X + defaultValue.X * rem, _overrideSum.Y + defaultValue.Y * rem);
            }
            else
            {
                float invWeight = 1f / _overrideWeight;
                baseValue = new Vector2(_overrideSum.X * invWeight, _overrideSum.Y * invWeight);
            }

            return new Vector2(baseValue.X + _additiveSum.X, baseValue.Y + _additiveSum.Y);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Vector2 ResolveNormalized(Vector2 defaultValue)
            => _overrideWeight > 0f ? _overrideSum / _overrideWeight + _additiveSum : defaultValue + _additiveSum;
    }

    /// <summary>XNA <see cref="Vector3"/> 的零 GC 结构体累加器。</summary>
    public struct Vector3Accumulator : INormalizedAccumulator<Vector3>
    {
        private Vector3 _overrideSum;
        private float _overrideWeight;
        private Vector3 _additiveSum;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Reset()
        {
            _overrideSum = Vector3.Zero;
            _overrideWeight = 0f;
            _additiveSum = Vector3.Zero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateOverride(Vector3 value, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !BlendMath.IsFinite(value))
                return;

            _overrideSum.X += value.X * weight;
            _overrideSum.Y += value.Y * weight;
            _overrideSum.Z += value.Z * weight;
            _overrideWeight += weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateAdditive(Vector3 delta, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !BlendMath.IsFinite(delta))
                return;

            _additiveSum.X += delta.X * weight;
            _additiveSum.Y += delta.Y * weight;
            _additiveSum.Z += delta.Z * weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Vector3 Resolve(Vector3 defaultValue)
        {
            Vector3 baseValue;
            if (_overrideWeight <= 0f)
            {
                baseValue = defaultValue;
            }
            else if (_overrideWeight < 1f)
            {
                float rem = 1f - _overrideWeight;
                baseValue = new Vector3(
                    _overrideSum.X + defaultValue.X * rem,
                    _overrideSum.Y + defaultValue.Y * rem,
                    _overrideSum.Z + defaultValue.Z * rem);
            }
            else
            {
                float invWeight = 1f / _overrideWeight;
                baseValue = new Vector3(_overrideSum.X * invWeight, _overrideSum.Y * invWeight, _overrideSum.Z * invWeight);
            }

            return new Vector3(baseValue.X + _additiveSum.X, baseValue.Y + _additiveSum.Y, baseValue.Z + _additiveSum.Z);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Vector3 ResolveNormalized(Vector3 defaultValue)
            => _overrideWeight > 0f ? _overrideSum / _overrideWeight + _additiveSum : defaultValue + _additiveSum;
    }

    /// <summary>XNA <see cref="Vector4"/> 的零 GC 结构体累加器。</summary>
    public struct Vector4Accumulator : INormalizedAccumulator<Vector4>
    {
        private Vector4 _overrideSum;
        private float _overrideWeight;
        private Vector4 _additiveSum;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Reset()
        {
            _overrideSum = Vector4.Zero;
            _overrideWeight = 0f;
            _additiveSum = Vector4.Zero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateOverride(Vector4 value, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !BlendMath.IsFinite(value))
                return;

            _overrideSum.X += value.X * weight;
            _overrideSum.Y += value.Y * weight;
            _overrideSum.Z += value.Z * weight;
            _overrideSum.W += value.W * weight;
            _overrideWeight += weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateAdditive(Vector4 delta, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !BlendMath.IsFinite(delta))
                return;

            _additiveSum.X += delta.X * weight;
            _additiveSum.Y += delta.Y * weight;
            _additiveSum.Z += delta.Z * weight;
            _additiveSum.W += delta.W * weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Vector4 Resolve(Vector4 defaultValue)
        {
            Vector4 baseValue;
            if (_overrideWeight <= 0f)
            {
                baseValue = defaultValue;
            }
            else if (_overrideWeight < 1f)
            {
                float rem = 1f - _overrideWeight;
                baseValue = new Vector4(
                    _overrideSum.X + defaultValue.X * rem,
                    _overrideSum.Y + defaultValue.Y * rem,
                    _overrideSum.Z + defaultValue.Z * rem,
                    _overrideSum.W + defaultValue.W * rem);
            }
            else
            {
                float invWeight = 1f / _overrideWeight;
                baseValue = new Vector4(_overrideSum.X * invWeight, _overrideSum.Y * invWeight, _overrideSum.Z * invWeight, _overrideSum.W * invWeight);
            }

            return new Vector4(baseValue.X + _additiveSum.X, baseValue.Y + _additiveSum.Y, baseValue.Z + _additiveSum.Z, baseValue.W + _additiveSum.W);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Vector4 ResolveNormalized(Vector4 defaultValue)
            => _overrideWeight > 0f ? _overrideSum / _overrideWeight + _additiveSum : defaultValue + _additiveSum;
    }

    /// <summary>四元数覆盖混合与局部旋转增量累加器。</summary>
    public struct QuaternionAccumulator : INormalizedAccumulator<Quaternion>
    {
        private Vector4 _overrideSum;
        private Quaternion _reference;
        private float _overrideWeight;
        private Vector3 _additiveSum;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Reset()
        {
            _overrideSum = Vector4.Zero;
            _reference = default;
            _overrideWeight = 0f;
            _additiveSum = Vector3.Zero;
        }

        public void AccumulateOverride(Quaternion value, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !MathUtils.IsFinite(value))
                return;

            // 以首个有效样本为半球基准，避免等价的 q 与 -q 互相抵消。
            Quaternion q = MathUtils.NormalizeSafe(value);
            if (_overrideWeight == 0f)
                _reference = q;
            else if (Quaternion.Dot(q, _reference) < 0f)
                q = -q;

            _overrideSum += new Vector4(q.X, q.Y, q.Z, q.W) * weight;
            _overrideWeight += weight;
        }

        public void AccumulateAdditive(Quaternion delta, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !MathUtils.IsFinite(delta))
                return;

            // 先在切空间求和，避免逐路相乘引入旋转顺序依赖。
            _additiveSum += MathUtils.ToRotationVector(delta) * weight;
        }

        public readonly Quaternion Resolve(Quaternion defaultValue)
        {
            Quaternion baseQ = MathUtils.NormalizeSafe(defaultValue);
            Quaternion result = baseQ;
            if (_overrideWeight > 0f)
            {
                Vector4 sum = _overrideSum;
                if (_overrideWeight < 1f)
                {
                    Quaternion aligned = Quaternion.Dot(baseQ, _reference) < 0f ? -baseQ : baseQ;
                    sum += new Vector4(aligned.X, aligned.Y, aligned.Z, aligned.W) * (1f - _overrideWeight);
                }

                if (sum.LengthSquared() >= BlendMath.AngleCancelThresholdSq)
                    result = MathUtils.NormalizeSafe(new Quaternion(sum.X, sum.Y, sum.Z, sum.W));
            }

            if (_additiveSum.LengthSquared() > 1e-12f)
                result = MathUtils.NormalizeSafe(result * MathUtils.FromRotationVector(_additiveSum));
            return result;
        }

        public readonly Quaternion ResolveNormalized(Quaternion defaultValue)
        {
            Quaternion baseQ = MathUtils.NormalizeSafe(defaultValue);
            Quaternion result = baseQ;
            if (_overrideWeight > 0f)
            {
                Vector4 sum = _overrideSum / _overrideWeight;
                if (sum.LengthSquared() >= BlendMath.AngleCancelThresholdSq)
                    result = MathUtils.NormalizeSafe(new Quaternion(sum.X, sum.Y, sum.Z, sum.W));
            }

            if (_additiveSum.LengthSquared() > 1e-12f)
                result = MathUtils.NormalizeSafe(result * MathUtils.FromRotationVector(_additiveSum));
            return result;
        }
    }

    /// <summary>XNA <see cref="Color"/> 的 RGBA 浮点加权与安全截断零 GC 结构体累加器。</summary>
    public struct ColorAccumulator : INormalizedAccumulator<Color>
    {
        private float _rSum, _gSum, _bSum, _aSum;
        private float _overrideWeight;
        private float _rAdd, _gAdd, _bAdd, _aAdd;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Reset()
        {
            _rSum = _gSum = _bSum = _aSum = 0f;
            _overrideWeight = 0f;
            _rAdd = _gAdd = _bAdd = _aAdd = 0f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateOverride(Color value, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight))
                return;

            _rSum += value.R * weight;
            _gSum += value.G * weight;
            _bSum += value.B * weight;
            _aSum += value.A * weight;
            _overrideWeight += weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateAdditive(Color delta, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight))
                return;

            _rAdd += delta.R * weight;
            _gAdd += delta.G * weight;
            _bAdd += delta.B * weight;
            _aAdd += delta.A * weight;
        }

        /// <summary>累加可为负值的有符号 RGBA 通道偏移（以 0..255 通道空间计）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateAdditiveDelta(Vector4 signedRgbaDelta, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight) || !BlendMath.IsFinite(signedRgbaDelta))
                return;

            _rAdd += signedRgbaDelta.X * weight;
            _gAdd += signedRgbaDelta.Y * weight;
            _bAdd += signedRgbaDelta.Z * weight;
            _aAdd += signedRgbaDelta.W * weight;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Color Resolve(Color defaultValue)
        {
            float r, g, b, a;
            if (_overrideWeight <= 0f)
            {
                r = defaultValue.R;
                g = defaultValue.G;
                b = defaultValue.B;
                a = defaultValue.A;
            }
            else if (_overrideWeight < 1f)
            {
                float rem = 1f - _overrideWeight;
                r = _rSum + defaultValue.R * rem;
                g = _gSum + defaultValue.G * rem;
                b = _bSum + defaultValue.B * rem;
                a = _aSum + defaultValue.A * rem;
            }
            else
            {
                float invWeight = 1f / _overrideWeight;
                r = _rSum * invWeight;
                g = _gSum * invWeight;
                b = _bSum * invWeight;
                a = _aSum * invWeight;
            }

            return new Color(
                BlendMath.ClampToByte(r + _rAdd),
                BlendMath.ClampToByte(g + _gAdd),
                BlendMath.ClampToByte(b + _bAdd),
                BlendMath.ClampToByte(a + _aAdd));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Color ResolveNormalized(Color defaultValue)
        {
            float r, g, b, a;
            if (_overrideWeight <= 0f)
            {
                r = defaultValue.R;
                g = defaultValue.G;
                b = defaultValue.B;
                a = defaultValue.A;
            }
            else
            {
                r = _rSum / _overrideWeight;
                g = _gSum / _overrideWeight;
                b = _bSum / _overrideWeight;
                a = _aSum / _overrideWeight;
            }

            return new Color(
                BlendMath.ClampToByte(r + _rAdd),
                BlendMath.ClampToByte(g + _gAdd),
                BlendMath.ClampToByte(b + _bAdd),
                BlendMath.ClampToByte(a + _aAdd));
        }
    }

    /// <summary>离散类型（bool、int、enum 等）最高有效权重胜出的零 GC 结构体累加器。</summary>
    public struct DiscreteAccumulator<T> : INormalizedAccumulator<T>
    {
        private T _bestValue;
        private float _bestWeight;
        private bool _hasValue;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Reset()
        {
            _bestValue = default!;
            _bestWeight = 0f;
            _hasValue = false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateOverride(T value, float weight)
        {
            if (!BlendMath.IsValidPositiveWeight(weight))
                return;

            // 同权重时后写入的高优先级层胜出
            if (!_hasValue || weight >= _bestWeight)
            {
                _bestValue = value;
                _bestWeight = weight;
                _hasValue = true;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AccumulateAdditive(T delta, float weight)
        {
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly T Resolve(T defaultValue) => _hasValue ? _bestValue : defaultValue;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly T ResolveNormalized(T defaultValue) => _hasValue ? _bestValue : defaultValue;
    }
}
