#nullable enable

using System;

namespace Apotheosis.Runtime.Animation.Hosting
{
    /// <summary>声明宿主类在运行时向时间轴自动绑定的目标槽位。</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = true)]
    public sealed class TimelineProvidesSlotAttribute(string targetType, string? slotId = null) : Attribute
    {
        /// <summary>目标类型键（对应 <see cref="TimelineTargets"/> 中的标准键）。</summary>
        public string TargetType { get; } = string.IsNullOrWhiteSpace(targetType) ? string.Empty : targetType;

        /// <summary>宿主提供的槽位标识；未指定时默认使用 <c>{targetType}_0</c>。</summary>
        public string SlotId { get; } = ResolveDefaultSlotId(targetType, slotId);

        private static string ResolveDefaultSlotId(string targetType, string? slotId)
        {
            if (!string.IsNullOrWhiteSpace(slotId))
                return slotId;
            if (string.IsNullOrWhiteSpace(targetType))
                return string.Empty;
            return TimelineTargets.GetSlotId(targetType, 0);
        }
    }
}
