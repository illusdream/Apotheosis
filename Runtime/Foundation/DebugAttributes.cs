#nullable enable

using System;
using System.Diagnostics;

namespace Apotheosis.Runtime.Foundation
{
    /// <summary>声明字段或属性在 Debug 检查器中的展示语义。</summary>
    // Conditional("DEBUG") 让 Release 编译自动擦除所有标注点元数据，实现零发布开销。
    [Conditional("DEBUG")]
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public sealed class DebugFieldAttribute : Attribute
    {
        public string? Label { get; set; }
        public string? Format { get; set; }
        public bool UseRgbColor { get; set; }
        public bool IsHdrColor { get; set; }
        public bool Hidden { get; set; }
    }

    /// <summary>声明数值成员的双端有效区间，检查器将使用带输入钳位的滑条。</summary>
    [Conditional("DEBUG")]
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public sealed class DebugRangeAttribute : Attribute
    {
        public double Min { get; }
        public double Max { get; }

        /// <summary>区间是否有效（无 NaN 且 Max &gt; Min）。</summary>
        public bool IsValid => !double.IsNaN(Min) && !double.IsNaN(Max) && Max > Min;

        public DebugRangeAttribute(float min, float max) { Min = min; Max = max; }
        public DebugRangeAttribute(int min, int max) { Min = min; Max = max; }
    }

    /// <summary>声明数值成员的单边下限，检查器保持直接输入框并在写回时钳位。</summary>
    [Conditional("DEBUG")]
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public sealed class DebugMinAttribute : Attribute
    {
        public double Min { get; }

        public DebugMinAttribute(float min) { Min = min; }
        public DebugMinAttribute(int min) { Min = min; }
    }

    /// <summary>声明数值成员的单边上限，检查器保持直接输入框并在写回时钳位。</summary>
    [Conditional("DEBUG")]
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public sealed class DebugMaxAttribute : Attribute
    {
        public double Max { get; }

        public DebugMaxAttribute(float max) { Max = max; }
        public DebugMaxAttribute(int max) { Max = max; }
    }
}
