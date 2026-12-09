#nullable enable

using System;

namespace Apotheosis.Runtime.Foundation
{
    /// <summary>允许含义自明的枚举省略成员文档注释。</summary>
    [AttributeUsage(AttributeTargets.Enum, Inherited = false, AllowMultiple = false)]
    public sealed class SkipEnumDocAttribute : Attribute
    {
    }
}
