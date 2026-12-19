#nullable enable

using System.Collections.Generic;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Animation.Serialization
{
    /// <summary>时间轴资产的 JSON 配置数据。</summary>
    [JsonModel(Version = 1)]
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

        /// <summary>对象槽位配置列表。</summary>
        [JsonField("slots")]
        public List<TimelineSlotData> Slots { get; set; } = new();
    }

    /// <summary>时间轴对象槽位的 JSON 配置数据。</summary>
    [JsonModel]
    public sealed partial class TimelineSlotData
    {
        /// <summary>槽位唯一标识。</summary>
        [JsonField("slotId")]
        public string SlotId { get; set; } = string.Empty;

        /// <summary>槽位目标类型名（用于文档描述与校验参考）。</summary>
        [JsonField("targetType")]
        public string TargetType { get; set; } = string.Empty;

        /// <summary>槽位下属轨道配置列表。</summary>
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

        /// <summary>是否静音该轨道。</summary>
        [JsonField("muted")]
        public bool Muted { get; set; }
    }

    /// <summary>属性曲线轨道的 JSON 配置数据。</summary>
    [JsonModel, JsonDerived("property")]
    public sealed partial class TimelinePropertyTrackData : TimelineTrackData
    {
        /// <summary>目标属性唯一标识。</summary>
        [JsonField("property")]
        public string PropertyId { get; set; } = string.Empty;

        /// <summary>按值类型多态分发的片段列表。</summary>
        [JsonField("clips")]
        public TimelinePropertyClipList? Clips { get; set; }
    }

    /// <summary>瞬时事件轨道的 JSON 配置数据。</summary>
    [JsonModel, JsonDerived("event")]
    public sealed partial class TimelineEventTrackData : TimelineTrackData
    {
        /// <summary>多态事件节点列表。</summary>
        [JsonField("events")]
        public List<TimelineEvent> Events { get; set; } = new();
    }

    /// <summary>持续窗口轨道的 JSON 配置数据。</summary>
    [JsonModel, JsonDerived("window")]
    public sealed partial class TimelineWindowTrackData : TimelineTrackData
    {
        /// <summary>多态窗口节点列表。</summary>
        [JsonField("windows")]
        public List<TimelineWindow> Windows { get; set; } = new();
    }

    /// <summary>按值编解码器类型标识多态分发的属性片段列表基类。</summary>
    [JsonPolymorphic(typeof(TimelinePropertyClipList<>), TypeProperty = "type")]
    public abstract partial class TimelinePropertyClipList
    {
    }

    /// <summary>强类型属性片段列表配置。</summary>
    [JsonModel]
    public sealed partial class TimelinePropertyClipList<TValue> : TimelinePropertyClipList
    {
        /// <summary>属性片段集合。</summary>
        [JsonField("items")]
        public List<PropertyClip<TValue>> Items { get; set; } = new();
    }
}
