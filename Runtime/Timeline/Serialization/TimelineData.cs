#nullable enable

using System.Collections.Generic;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Timeline.Serialization
{
    /// <summary>时间轴资产的 JSON 配置数据。</summary>
    [JsonModel]
    public sealed partial class TimelineData
    {
        /// <summary>时间轴名称。</summary>
        [JsonField("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>时间轴显式总时长。</summary>
        [JsonField("duration")]
        public float Duration { get; set; }

        /// <summary>时间轴包裹模式。</summary>
        [JsonField("wrap")]
        public WrapMode WrapMode { get; set; } = WrapMode.Clamp;

        /// <summary>顶层全局轨道配置列表。</summary>
        [JsonField("tracks")]
        public List<TimelineTrackData> Tracks { get; set; } = new();

        /// <summary>时间轴输入集合配置列表。</summary>
        [JsonField("inputs")]
        public List<TimelineInputData> Inputs { get; set; } = new();
    }

    /// <summary>时间轴输入集合的 JSON 配置数据。</summary>
    [JsonModel]
    public sealed partial class TimelineInputData
    {
        /// <summary>输入在当前时间轴内的唯一标识。</summary>
        [JsonField("id")]
        public string Id { get; set; } = string.Empty;

        /// <summary>输入集合类型标识（对应 <see cref="TimelineInputRegistry"/> 中的注册键）。</summary>
        [JsonField("type")]
        public string Type { get; set; } = string.Empty;

        /// <summary>该输入下属轨道配置列表。</summary>
        [JsonField("tracks")]
        public List<TimelineTrackData> Tracks { get; set; } = new();
    }

    /// <summary>时间轴轨道的多态配置基类。</summary>
    [JsonPolymorphic(TypeProperty = "kind")]
    public abstract partial class TimelineTrackData
    {
        /// <summary>轨道名称。</summary>
        [JsonField("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>输入内的目标成员键，顶层全局轨道可为 <see langword="null"/>。</summary>
        [JsonField("target", WriteIf = nameof(ShouldWriteTarget))]
        public string? Target { get; set; }

        /// <summary>是否静音该轨道。</summary>
        [JsonField("muted")]
        public bool Muted { get; set; }

        /// <summary>将本轨道配置编译并注册到强类型对象槽位。</summary>
        public abstract void CompileInto<TTarget>(ObjectTrack<TTarget> slot, in TimelineCompileContext context);

        /// <summary>仅当显式指定目标成员键时写出 <c>target</c> 字段。</summary>
        protected bool ShouldWriteTarget() => Target is not null;
    }
}
