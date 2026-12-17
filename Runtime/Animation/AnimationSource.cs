#nullable enable

using System;

namespace Apotheosis.Runtime.Animation
{
    /// <summary>接收按属性标识区分的动画采样值。</summary>
    public interface IAnimationSink
    {
        /// <summary>提交一个属性的采样值。</summary>
        void Write<TValue>(string propertyId, TValue value);
    }

    /// <summary>按时间提供一个或多个属性的动画输入。</summary>
    public interface IAnimationInput
    {
        /// <summary>向接收端提交指定时刻的采样值。</summary>
        void Evaluate(float time, IAnimationSink sink);
    }

    internal interface IPropertyInput
    {
        bool Matches(IAnimationInput input);
    }

    /// <summary>将单值动画源映射到指定属性。</summary>
    public sealed class PropertyInput<TValue>(string propertyId, IAnimationSource<TValue> source) : IAnimationInput, IPropertyInput
    {
        /// <summary>采样值对应的属性标识。</summary>
        public string PropertyId { get; } = ValidatePropertyId(propertyId);

        /// <summary>提供采样值的动画源。</summary>
        public IAnimationSource<TValue> Source { get; } = source ?? throw new ArgumentNullException(nameof(source));

        /// <inheritdoc/>
        public void Evaluate(float time, IAnimationSink sink) => sink.Write(PropertyId, Source.Evaluate(time));

        bool IPropertyInput.Matches(IAnimationInput input) => input is PropertyInput<TValue> other && PropertyId == other.PropertyId && ReferenceEquals(Source, other.Source);

        private static string ValidatePropertyId(string propertyId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            return propertyId;
        }
    }

    /// <summary>按时间提供动画值。</summary>
    public interface IAnimationSource<TValue>
    {
        /// <summary>求出指定时刻的值。</summary>
        TValue Evaluate(float time);
    }

    /// <summary>提供常量或由外部更新的实时值。</summary>
    public sealed class ValueSource<TValue>(TValue value = default!) : IAnimationSource<TValue>
    {
        /// <summary>当前输入值。</summary>
        public TValue Value { get; set; } = value;

        /// <inheritdoc/>
        public TValue Evaluate(float time) => Value;
    }
}
