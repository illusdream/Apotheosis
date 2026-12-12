using System;

namespace Apotheosis.Runtime.Events
{
    /// <summary>
    /// 标记值类型结构体为可由事件注册表分配稳定 ID 的事件载荷。
    /// </summary>
    [AttributeUsage(AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
    public sealed class EventAttribute : Attribute
    {
    }
}
