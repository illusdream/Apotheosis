#nullable enable

using System;
using System.Runtime.CompilerServices;

namespace Apotheosis.Runtime.Foundation.Binding
{
    /// <summary>基于委托的只读属性绑定。</summary>
    public sealed class ValueReader<TTarget, TValue> : IValueReader<TTarget, TValue>
    {
        private readonly Func<TTarget, TValue> _getter;

        public string PropertyId { get; }
        public Type TargetType => typeof(TTarget);
        public Type ValueType => typeof(TValue);

        public ValueReader(string propertyId, Func<TTarget, TValue> getter)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            PropertyId = propertyId;
            _getter = getter ?? throw new ArgumentNullException(nameof(getter));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TValue Get(TTarget target) => _getter(target);

        /// <inheritdoc/>
        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<TTarget, TValue>(this, null);
        }
    }

    /// <summary>基于委托的只写属性绑定。</summary>
    public sealed class ValueWriter<TTarget, TValue> : IValueWriter<TTarget, TValue>
    {
        private readonly Action<TTarget, TValue> _setter;

        public string PropertyId { get; }
        public Type TargetType => typeof(TTarget);
        public Type ValueType => typeof(TValue);

        public ValueWriter(string propertyId, Action<TTarget, TValue> setter)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            PropertyId = propertyId;
            _setter = setter ?? throw new ArgumentNullException(nameof(setter));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(TTarget target, TValue value) => _setter(target, value);

        /// <inheritdoc/>
        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<TTarget, TValue>(null, this);
        }
    }

    /// <summary>基于委托的读写属性绑定。</summary>
    public sealed class ValueBinding<TTarget, TValue> : IValueReader<TTarget, TValue>, IValueWriter<TTarget, TValue>
    {
        private readonly Func<TTarget, TValue> _getter;
        private readonly Action<TTarget, TValue> _setter;

        public string PropertyId { get; }
        public Type TargetType => typeof(TTarget);
        public Type ValueType => typeof(TValue);

        /// <summary>构造强类型委托属性绑定。</summary>
        public ValueBinding(string propertyId, Func<TTarget, TValue> getter, Action<TTarget, TValue> setter)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            PropertyId = propertyId;
            _getter = getter ?? throw new ArgumentNullException(nameof(getter));
            _setter = setter ?? throw new ArgumentNullException(nameof(setter));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TValue Get(TTarget target) => _getter(target);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(TTarget target, TValue value) => _setter(target, value);

        /// <inheritdoc/>
        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<TTarget, TValue>(this, this);
        }
    }

    /// <summary>手动创建无反射属性绑定的静态入口。</summary>
    public static class ValueBinding
    {
        /// <summary>创建读写属性绑定。</summary>
        public static ValueBinding<TTarget, TValue> Create<TTarget, TValue>(string propertyId, Func<TTarget, TValue> getter, Action<TTarget, TValue> setter)
            => new(propertyId, getter, setter);

        /// <summary>创建只读属性绑定。</summary>
        public static ValueReader<TTarget, TValue> CreateReader<TTarget, TValue>(string propertyId, Func<TTarget, TValue> getter) => new(propertyId, getter);

        /// <summary>创建只写属性绑定。</summary>
        public static ValueWriter<TTarget, TValue> CreateWriter<TTarget, TValue>(string propertyId, Action<TTarget, TValue> setter) => new(propertyId, setter);
    }
}
