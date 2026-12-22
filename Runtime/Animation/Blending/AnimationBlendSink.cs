#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Foundation.Mathematics;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Blending
{
    /// <summary>在多个 <see cref="IAnimationInput"/> 间执行零 GC 纯值自归一化混合的可复用接收端。</summary>
    public sealed class AnimationBlendSink : IAnimationSink
    {
        private readonly Dictionary<string, BlendSlot> _slots = new(StringComparer.Ordinal);
        private readonly List<BlendSlot> _touchedSlots = new();
        private float _activeWeight;
        private ClipBlendMode _activeBlendMode;

        /// <summary>按指定时间、权重与混合模式采样输入并累加至本轮混合槽。</summary>
        public void EvaluateInput(IAnimationInput input, float time, float weight, ClipBlendMode blendMode = ClipBlendMode.Override)
        {
            ArgumentNullException.ThrowIfNull(input);
            if (!BlendMath.IsValidPositiveWeight(weight))
                return;

            _activeWeight = weight;
            _activeBlendMode = blendMode;
            input.Evaluate(time, this);
        }

        /// <summary>将本轮触碰的所有属性槽按自归一化结算并写入目标接收端。</summary>
        public void FlushTo(IAnimationSink target)
        {
            ArgumentNullException.ThrowIfNull(target);
            for (int i = 0; i < _touchedSlots.Count; i++)
                _touchedSlots[i].FlushTo(target);
            _touchedSlots.Clear();
        }

        /// <summary>清空本轮已触碰状态，用于异常或取消路径的无残留清理。</summary>
        public void Clear()
        {
            if (_touchedSlots.Count == 0)
                return;

            for (int i = 0; i < _touchedSlots.Count; i++)
                _touchedSlots[i].Touched = false;
            _touchedSlots.Clear();
        }

        void IAnimationSink.Write<TValue>(string propertyId, TValue value)
        {
            if (!_slots.TryGetValue(propertyId, out BlendSlot? slot))
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
                slot = BlendSlot.Create<TValue>(propertyId);
                _slots.Add(propertyId, slot);
            }

            BlendSlot<TValue> typed = slot as BlendSlot<TValue>
                ?? throw new InvalidOperationException($"Property '{propertyId}' already has a different value type.");
            if (!typed.Touched)
                _touchedSlots.Add(typed);
            typed.Accumulate(value, _activeWeight, _activeBlendMode);
        }

        private abstract class BlendSlot(string propertyId)
        {
            protected readonly string PropertyId = propertyId;
            internal bool Touched;

            internal abstract void FlushTo(IAnimationSink target);

            internal static BlendSlot Create<TValue>(string propertyId)
            {
                if (typeof(TValue) == typeof(float))
                    return new BlendSlot<float, FloatAccumulator>(propertyId, default);
                if (typeof(TValue) == typeof(Angle))
                    return new BlendSlot<Angle, AngleAccumulator>(propertyId, default);
                if (typeof(TValue) == typeof(Vector2))
                    return new BlendSlot<Vector2, Vector2Accumulator>(propertyId, default);
                if (typeof(TValue) == typeof(Vector3))
                    return new BlendSlot<Vector3, Vector3Accumulator>(propertyId, default);
                if (typeof(TValue) == typeof(Vector4))
                    return new BlendSlot<Vector4, Vector4Accumulator>(propertyId, default);
                if (typeof(TValue) == typeof(Quaternion))
                    return new BlendSlot<Quaternion, QuaternionAccumulator>(propertyId, Quaternion.Identity);
                if (typeof(TValue) == typeof(Color))
                    return new BlendSlot<Color, ColorAccumulator>(propertyId, default);
                return new BlendSlot<TValue, DiscreteAccumulator<TValue>>(propertyId, default!);
            }
        }

        private abstract class BlendSlot<TValue>(string propertyId) : BlendSlot(propertyId)
        {
            internal abstract void Accumulate(TValue value, float weight, ClipBlendMode blendMode);
        }

        private sealed class BlendSlot<TValue, TAccumulator>(string propertyId, TValue neutralDefault) : BlendSlot<TValue>(propertyId)
            where TAccumulator : struct, INormalizedAccumulator<TValue>
        {
            private readonly TValue _neutralDefault = neutralDefault;
            private TAccumulator _accumulator = new();
            private bool _hasSample;

            internal override void Accumulate(TValue value, float weight, ClipBlendMode blendMode)
            {
                if (!Touched)
                {
                    _accumulator.Reset();
                    _hasSample = false;
                    Touched = true;
                }

                if (blendMode == ClipBlendMode.Additive)
                {
                    // 离散属性不支持叠加，静默忽略且不置 _hasSample，避免写入默认值覆盖下层。
                    if (typeof(TAccumulator) == typeof(DiscreteAccumulator<TValue>))
                        return;
                    _accumulator.AccumulateAdditive(value, weight);
                }
                else
                {
                    _accumulator.AccumulateOverride(value, weight);
                }
                _hasSample = true;
            }

            internal override void FlushTo(IAnimationSink target)
            {
                Touched = false;
                if (_hasSample)
                    target.Write(PropertyId, _accumulator.ResolveNormalized(_neutralDefault));
            }
        }
    }
}
