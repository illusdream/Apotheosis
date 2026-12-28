#nullable enable
using System;

namespace Apotheosis.Runtime.Timeline
{
    /// <summary>时间轴输入集合基类。</summary>
    public abstract class TimelineInput { }

    /// <summary>时间轴输入绑定结果。</summary>
    public enum TimelineBindResult : byte
    {
        /// <summary>绑定或解绑成功。</summary>
        Ok = 0,
        /// <summary>时间轴中不存在指定标识的输入声明。</summary>
        NotFound = 1,
        /// <summary>传入实例的类型与输入声明的根类型不兼容。</summary>
        TypeMismatch = 2,
    }

    /// <summary>标记可被 <see cref="TimelineInputRegistry"/> 自动发现并注册的时间轴输入集合类。</summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class TimelineInputAttribute(string defaultId) : Attribute
    {
        /// <summary>推荐默认输入标识。</summary>
        public string DefaultId { get; } = defaultId;

        /// <summary>可选稳定类型标识，缺省时取声明类型的短名。</summary>
        public new string? TypeId { get; init; }

        /// <summary>时间轴自然完成且未全局还原时，是否仍自动复位本输入下属采样轨道。</summary>
        public bool ResetOnComplete { get; init; }
    }

    /// <summary>标记时间轴输入集合上对外暴露为叶目标的实例属性或提取方法。</summary>
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Method, Inherited = false)]
    public sealed class TimelineTargetAttribute(string key) : Attribute
    {
        /// <summary>成员在输入集合内的唯一键名。</summary>
        public string Key { get; } = key;
    }
}
