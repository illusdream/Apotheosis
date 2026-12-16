#nullable enable

using System;

namespace Apotheosis.Runtime.Foundation.Binding
{
    /// <summary>为实例属性或字段生成强类型绑定。</summary>
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, Inherited = false)]
    public sealed class BindableAttribute : Attribute
    {
        /// <summary>稳定属性标识，默认使用成员名。</summary>
        public string? Id { get; set; }

        /// <summary>以成员名作为属性标识。</summary>
        public BindableAttribute()
        {
        }

        /// <summary>指定稳定属性标识。</summary>
        public BindableAttribute(string id) => Id = id;
    }
}
