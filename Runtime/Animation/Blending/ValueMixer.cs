#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Mathematics;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Blending
{
    /// <summary>将强类型属性绑定与结构体累加器组合为每帧零分配属性混合器。</summary>
    public sealed class ValueMixer<TTarget, TValue, TAccumulator>
        where TAccumulator : struct, IValueAccumulator<TValue>
    {
        private TAccumulator _accumulator;

        /// <summary>接收混合结果的属性写入器。</summary>
        public IValueWriter<TTarget, TValue> Writer { get; }

        /// <summary>关联属性的稳定标识。</summary>
        public string PropertyId => Writer.PropertyId;

        /// <summary>底层累加器引用，便于调用特定类型的扩展累加接口。</summary>
        public ref TAccumulator Accumulator => ref _accumulator;

        /// <summary>构造属性混合器。</summary>
        public ValueMixer(IValueWriter<TTarget, TValue> writer)
        {
            Writer = writer ?? throw new ArgumentNullException(nameof(writer));
        }

        /// <summary>开启新一帧混合并清空累加状态。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void BeginFrame() => _accumulator.Reset();

        /// <summary>向本帧累加一路覆盖通道贡献。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void BlendOverride(TValue value, float weight) => _accumulator.AccumulateOverride(value, weight);

        /// <summary>向本帧累加一路叠加通道贡献。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void BlendAdditive(TValue delta, float weight) => _accumulator.AccumulateAdditive(delta, weight);

        /// <summary>仅结算混合结果，不写入目标对象。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TValue Resolve(TValue defaultValue) => _accumulator.Resolve(defaultValue);

        /// <summary>结算混合结果并直接写入目标对象属性。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TValue Apply(TTarget target, TValue defaultValue)
        {
            TValue resolved = _accumulator.Resolve(defaultValue);
            Writer.Set(target, resolved);
            return resolved;
        }
    }

    /// <summary>常见内置类型的 <see cref="ValueMixer{TTarget, TValue, TAccumulator}"/> 创建入口。</summary>
    public static class ValueMixer
    {
        /// <summary>创建自定义累加器类型的混合器。</summary>
        public static ValueMixer<TTarget, TValue, TAccumulator> Create<TTarget, TValue, TAccumulator>(IValueWriter<TTarget, TValue> writer)
            where TAccumulator : struct, IValueAccumulator<TValue> => new(writer);

        /// <summary>创建标量浮点属性混合器。</summary>
        public static ValueMixer<TTarget, float, FloatAccumulator> CreateFloat<TTarget>(IValueWriter<TTarget, float> writer) => new(writer);

        /// <summary>创建弧度角度属性混合器。</summary>
        public static ValueMixer<TTarget, Angle, AngleAccumulator> CreateAngle<TTarget>(IValueWriter<TTarget, Angle> writer) => new(writer);

        /// <summary>创建二维向量属性混合器。</summary>
        public static ValueMixer<TTarget, Vector2, Vector2Accumulator> CreateVector2<TTarget>(IValueWriter<TTarget, Vector2> writer) => new(writer);

        /// <summary>创建三维向量属性混合器。</summary>
        public static ValueMixer<TTarget, Vector3, Vector3Accumulator> CreateVector3<TTarget>(IValueWriter<TTarget, Vector3> writer) => new(writer);

        /// <summary>创建四维向量属性混合器。</summary>
        public static ValueMixer<TTarget, Vector4, Vector4Accumulator> CreateVector4<TTarget>(IValueWriter<TTarget, Vector4> writer) => new(writer);

        /// <summary>创建四元数旋转属性混合器。</summary>
        public static ValueMixer<TTarget, Quaternion, QuaternionAccumulator> CreateQuaternion<TTarget>(IValueWriter<TTarget, Quaternion> writer) => new(writer);

        /// <summary>创建颜色属性混合器。</summary>
        public static ValueMixer<TTarget, Color, ColorAccumulator> CreateColor<TTarget>(IValueWriter<TTarget, Color> writer) => new(writer);

        /// <summary>创建离散类型属性混合器。</summary>
        public static ValueMixer<TTarget, TValue, DiscreteAccumulator<TValue>> CreateDiscrete<TTarget, TValue>(IValueWriter<TTarget, TValue> writer) => new(writer);
    }
}
