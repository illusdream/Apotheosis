#nullable enable

using System;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Foundation.Mathematics;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation
{
    /// <summary>将单个分量的偏差单调衰减至零。</summary>
    internal struct InertialScalar
    {
        private float _x0;
        private float _v0;
        private float _duration;
        private float _elapsed;

        public readonly bool IsActive => _duration > 0f;

        public void Start(float x0, float v0, float duration)
        {
            if (!(duration > 0f) || !float.IsFinite(duration) || !float.IsFinite(x0) || MathF.Abs(x0) <= 1e-6f)
            {
                Reset();
                return;
            }

            // 舍弃背离目标的速度，朝向目标过快时缩短时长，避免残差穿零。
            if (!float.IsFinite(v0) || x0 * v0 > 0f)
                v0 = 0f;
            if (v0 != 0f)
                duration = MathF.Min(duration, -3f * x0 / v0);

            _x0 = x0;
            _v0 = v0;
            _duration = duration;
            _elapsed = 0f;
        }

        public void Advance(float deltaTime)
        {
            _elapsed += deltaTime;
            if (_elapsed >= _duration)
                Reset();
        }

        public readonly float Evaluate()
        {
            if (!IsActive)
                return 0f;

            float s = _elapsed / _duration;
            float u = 1f - s;
            return u * u * (_x0 + s * (2f * _x0 + _duration * _v0));
        }

        public void Reset() => _duration = 0f;
    }

    // 以实际输出估算速度，再次切换时自然包含上一段尚未消失的残差。
    internal struct InertialChannel
    {
        private InertialScalar _decay;
        private float _velocity;

        public readonly bool IsActive => _decay.IsActive;

        public float Apply(float current, float last, float dt, float duration, bool angular = false)
        {
            if (duration > 0f)
            {
                float oldAtNow = last + _velocity * dt;
                float offset = angular ? Angle.ShortestDeltaRadians(current, oldAtNow) : oldAtNow - current;
                _decay.Start(offset, _velocity, duration);
            }
            else if (_decay.IsActive && dt > 0f)
            {
                _decay.Advance(dt);
            }

            return current + _decay.Evaluate();
        }

        public void Record(float delta, float dt) => _velocity = delta / dt;
    }

    // 历史只随连续值槽创建一次，独立于槽注册时选用的累加器。
    internal abstract class InertialHistory<TValue>
    {
        public static InertialHistory<TValue>? Create()
        {
            if (typeof(TValue) == typeof(float))
                return new InertialHistory<float, FloatDecay>() as InertialHistory<TValue>;
            if (typeof(TValue) == typeof(Angle))
                return new InertialHistory<Angle, AngleDecay>() as InertialHistory<TValue>;
            if (typeof(TValue) == typeof(Vector2))
                return new InertialHistory<Vector2, Vector2Decay>() as InertialHistory<TValue>;
            if (typeof(TValue) == typeof(Vector3))
                return new InertialHistory<Vector3, Vector3Decay>() as InertialHistory<TValue>;
            if (typeof(TValue) == typeof(Vector4))
                return new InertialHistory<Vector4, Vector4Decay>() as InertialHistory<TValue>;
            if (typeof(TValue) == typeof(Quaternion))
                return new InertialHistory<Quaternion, QuaternionDecay>() as InertialHistory<TValue>;
            if (typeof(TValue) == typeof(Color))
                return new InertialHistory<Color, ColorDecay>() as InertialHistory<TValue>;
            return null;
        }

        public abstract void Reset(TValue baseValue, bool seedHistory);
        public abstract void ClearDecay();
        public abstract bool Resolve(TValue current, float dt, float duration, out TValue result);
    }

    internal sealed class InertialHistory<TValue, TDecay> : InertialHistory<TValue> where TDecay : struct, IInertialDecay<TValue>
    {
        private TDecay _decay;
        private TValue _lastOutput = default!;
        private bool _hasHistory;

        public override void Reset(TValue baseValue, bool seedHistory)
        {
            _decay = default;
            _lastOutput = baseValue;
            _hasHistory |= seedHistory;
        }

        public override void ClearDecay() => _decay = default;

        public override bool Resolve(TValue current, float dt, float duration, out TValue result)
        {
            if (_hasHistory)
            {
                current = _decay.Apply(current, _lastOutput, dt, duration);
                // 同帧重复求值时保留上次实测速度，不推进衰减时钟。
                if (dt > 0f)
                    _decay.Record(current, _lastOutput, dt);
            }
            _lastOutput = current;
            _hasHistory = true;
            result = current;
            // 无图层采样时，归零帧由写回通道还原基值并立即释放。
            return _decay.IsActive;
        }
    }

    internal interface IInertialDecay<TValue>
    {
        bool IsActive { get; }
        TValue Apply(TValue current, TValue last, float dt, float duration);
        void Record(TValue current, TValue last, float dt);
    }

    internal struct FloatDecay : IInertialDecay<float>
    {
        private InertialChannel _value;

        public readonly bool IsActive => _value.IsActive;
        public float Apply(float current, float last, float dt, float duration) => _value.Apply(current, last, dt, duration);
        public void Record(float current, float last, float dt) => _value.Record(current - last, dt);
    }

    internal struct AngleDecay : IInertialDecay<Angle>
    {
        private InertialChannel _angle;

        public readonly bool IsActive => _angle.IsActive;
        public Angle Apply(Angle current, Angle last, float dt, float duration) => Angle.FromRadians(_angle.Apply(current.Radians, last.Radians, dt, duration, angular: true));
        public void Record(Angle current, Angle last, float dt) => _angle.Record(Angle.ShortestDeltaRadians(last.Radians, current.Radians), dt);
    }

    internal struct Vector2Decay : IInertialDecay<Vector2>
    {
        private InertialChannel _x, _y;

        public readonly bool IsActive => _x.IsActive || _y.IsActive;
        public Vector2 Apply(Vector2 current, Vector2 last, float dt, float duration) => new(_x.Apply(current.X, last.X, dt, duration), _y.Apply(current.Y, last.Y, dt, duration));

        public void Record(Vector2 current, Vector2 last, float dt)
        {
            _x.Record(current.X - last.X, dt);
            _y.Record(current.Y - last.Y, dt);
        }
    }

    internal struct Vector3Decay : IInertialDecay<Vector3>
    {
        private InertialChannel _x, _y, _z;

        public readonly bool IsActive => _x.IsActive || _y.IsActive || _z.IsActive;
        public Vector3 Apply(Vector3 current, Vector3 last, float dt, float duration)
            => new(_x.Apply(current.X, last.X, dt, duration), _y.Apply(current.Y, last.Y, dt, duration), _z.Apply(current.Z, last.Z, dt, duration));

        public void Record(Vector3 current, Vector3 last, float dt)
        {
            _x.Record(current.X - last.X, dt);
            _y.Record(current.Y - last.Y, dt);
            _z.Record(current.Z - last.Z, dt);
        }
    }

    internal struct Vector4Decay : IInertialDecay<Vector4>
    {
        private InertialChannel _x, _y, _z, _w;

        public readonly bool IsActive => _x.IsActive || _y.IsActive || _z.IsActive || _w.IsActive;

        public Vector4 Apply(Vector4 current, Vector4 last, float dt, float duration)
        {
            if (!BlendMath.IsFinite(current) || !BlendMath.IsFinite(last))
            {
                this = default;
                return current;
            }

            return new Vector4(
                _x.Apply(current.X, last.X, dt, duration),
                _y.Apply(current.Y, last.Y, dt, duration),
                _z.Apply(current.Z, last.Z, dt, duration),
                _w.Apply(current.W, last.W, dt, duration));
        }

        public void Record(Vector4 current, Vector4 last, float dt)
        {
            if (!BlendMath.IsFinite(current) || !BlendMath.IsFinite(last))
                return;

            _x.Record(current.X - last.X, dt);
            _y.Record(current.Y - last.Y, dt);
            _z.Record(current.Z - last.Z, dt);
            _w.Record(current.W - last.W, dt);
        }
    }

    internal struct QuaternionDecay : IInertialDecay<Quaternion>
    {
        private InertialScalar _x, _y, _z;
        private Vector3 _velocity;

        public readonly bool IsActive => _x.IsActive || _y.IsActive || _z.IsActive;

        public Quaternion Apply(Quaternion current, Quaternion last, float dt, float duration)
        {
            current = MathUtils.NormalizeSafe(current);
            last = MathUtils.NormalizeSafe(last);
            if (duration > 0f)
            {
                // 按局部角速度外推旧姿态，再在新姿态的切空间衰减偏差。
                Quaternion oldAtNow = MathUtils.NormalizeSafe(last * MathUtils.FromRotationVector(_velocity * dt));
                Vector3 offset = MathUtils.ToRotationVector(MathUtils.ShortestDelta(current, oldAtNow));
                Vector3 rDot = RotationVectorDerivative(offset, _velocity);
                _x.Start(offset.X, rDot.X, duration);
                _y.Start(offset.Y, rDot.Y, duration);
                _z.Start(offset.Z, rDot.Z, duration);
            }
            else if (IsActive && dt > 0f)
            {
                _x.Advance(dt);
                _y.Advance(dt);
                _z.Advance(dt);
            }

            if (!IsActive)
                return current;

            Vector3 residual = new(_x.Evaluate(), _y.Evaluate(), _z.Evaluate());
            return MathUtils.NormalizeSafe(current * MathUtils.FromRotationVector(residual));
        }

        private static Vector3 RotationVectorDerivative(Vector3 offset, Vector3 velocity)
        {
            // 局部增量右乘，用 SO(3) 右雅可比的逆将角速度转为旋转向量导数。
            float thetaSq = offset.LengthSquared();
            float coefficient;
            if (thetaSq < 0.01f)
            {
                // 小角度时展开系数，避免 1 - (θ/2) cot(θ/2) 相消。
                coefficient = 1f / 12f + thetaSq / 720f;
            }
            else
            {
                float half = 0.5f * MathF.Sqrt(thetaSq);
                coefficient = (1f - half / MathF.Tan(half)) / thetaSq;
            }

            Vector3 cross = Vector3.Cross(offset, velocity);
            return velocity + cross * 0.5f + Vector3.Cross(offset, cross) * coefficient;
        }

        public void Record(Quaternion current, Quaternion last, float dt)
        {
            Vector3 delta = MathUtils.ToRotationVector(MathUtils.ShortestDelta(last, current));
            _velocity = delta / dt;
        }
    }

    internal struct ColorDecay : IInertialDecay<Color>
    {
        private InertialChannel _r, _g, _b, _a;

        public readonly bool IsActive => _r.IsActive || _g.IsActive || _b.IsActive || _a.IsActive;
        public Color Apply(Color current, Color last, float dt, float duration)
            => new(BlendMath.ClampToByte(_r.Apply(current.R, last.R, dt, duration)), BlendMath.ClampToByte(_g.Apply(current.G, last.G, dt, duration)),
                BlendMath.ClampToByte(_b.Apply(current.B, last.B, dt, duration)), BlendMath.ClampToByte(_a.Apply(current.A, last.A, dt, duration)));

        public void Record(Color current, Color last, float dt)
        {
            _r.Record(current.R - last.R, dt);
            _g.Record(current.G - last.G, dt);
            _b.Record(current.B - last.B, dt);
            _a.Record(current.A - last.A, dt);
        }
    }
}
