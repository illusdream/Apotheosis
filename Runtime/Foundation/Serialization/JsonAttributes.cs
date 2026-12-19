#nullable enable

using System;

namespace Apotheosis.Runtime.Foundation.Serialization
{
    /// <summary>标记由源生成器生成零反射 JSON 读写代码的模型类型。</summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
    public sealed class JsonModelAttribute : Attribute
    {
        /// <summary>模型版本号（0 表示不输出也不校验 version 字段）。</summary>
        public int Version { get; set; }

        /// <summary>是否自动包含全部公开实例字段与可读写公开属性。</summary>
        public bool IncludeAllPublic { get; set; }
    }

    /// <summary>标记参与 JSON 序列化的字段或属性。</summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
    public sealed class JsonFieldAttribute : Attribute
    {
        /// <summary>使用可选的 JSON 字段名初始化特性。</summary>
        public JsonFieldAttribute(string? name = null) => Name = name;

        /// <summary>显式指定的 JSON 字段名（为空时使用成员名）。</summary>
        public string? Name { get; }

        /// <summary>可选的条件写出成员名（支持 bool 属性、字段或无参方法）。</summary>
        public string? WriteIf { get; set; }

        /// <summary>可选的自定义写出方法名。</summary>
        public string? CustomWrite { get; set; }

        /// <summary>可选的自定义读入方法名。</summary>
        public string? CustomRead { get; set; }
    }

    /// <summary>将字段或属性从 JSON 序列化中排除。</summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
    public sealed class JsonIgnoreAttribute : Attribute
    {
    }

    /// <summary>指定反序列化时使用的构造函数。</summary>
    [AttributeUsage(AttributeTargets.Constructor, Inherited = false, AllowMultiple = false)]
    public sealed class JsonConstructorAttribute : Attribute
    {
    }

    /// <summary>标记支持零反射多态分发的基类。</summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class JsonPolymorphicAttribute : Attribute
    {
        /// <summary>初始化普通多态特性。</summary>
        public JsonPolymorphicAttribute()
        {
        }

        /// <summary>使用单参数开放泛型派生模板初始化泛型多态特性。</summary>
        public JsonPolymorphicAttribute(Type genericDerived) => GenericDerived = genericDerived;

        /// <summary>可选的单参数开放泛型派生类型模板。</summary>
        public Type? GenericDerived { get; }

        /// <summary>JSON 对象中的类型判别属性名。</summary>
        public string TypeProperty { get; set; } = "$type";
    }

    /// <summary>标记多态基类的具体派生类型及其稳定类型标识。</summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class JsonDerivedAttribute : Attribute
    {
        /// <summary>使用指定类型标识初始化派生特性。</summary>
        public JsonDerivedAttribute(string typeId) => TypeId = typeId;

        /// <summary>写入判别字段的稳定类型标识。</summary>
        public new string TypeId { get; }
    }
}
