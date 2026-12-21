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

        /// <summary>将本轨道配置编译并注册到强类型对象槽位。</summary>
        public abstract void CompileInto<TTarget>(ObjectTrack<TTarget> slot, in TimelineCompileContext context) where TTarget : class;
    }
}
