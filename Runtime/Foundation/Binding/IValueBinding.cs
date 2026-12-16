#nullable enable

using System;

namespace Apotheosis.Runtime.Foundation.Binding
{
    /// <summary>描述属性绑定的标识、目标类型和值类型。</summary>
    public interface IPropertyBinding
    {
        /// <summary>稳定的属性唯一标识。</summary>
        string PropertyId { get; }

        /// <summary>绑定目标对象的类型。</summary>
        Type TargetType { get; }

        /// <summary>绑定属性的值类型。</summary>
        Type ValueType { get; }
    }

    /// <summary>读取强类型属性值。</summary>
    public interface IValueReader<in TTarget, out TValue> : IPropertyBinding
    {
        /// <summary>读取目标对象的当前属性值。</summary>
        TValue Get(TTarget target);
    }

    /// <summary>写入强类型属性值。</summary>
    public interface IValueWriter<in TTarget, in TValue> : IPropertyBinding
    {
        /// <summary>向目标对象写入新的属性值。</summary>
        void Set(TTarget target, TValue value);
    }
}
