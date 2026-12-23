#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Animation.Serialization
{
    /// <summary>瞬时事件轨道的 JSON 配置数据。</summary>
    [JsonModel, JsonDerived("event")]
    public sealed partial class TimelineEventTrackData : TimelineTrackData
    {
        /// <summary>多态事件节点列表。</summary>
        [JsonField("events")]
        public List<TimelineEvent> Events { get; set; } = new();

        /// <inheritdoc/>
        public override void CompileInto<TTarget>(ObjectTrack<TTarget> slot, in TimelineCompileContext context)
        {
            ArgumentNullException.ThrowIfNull(slot);
            EventTrack<TTarget> track = slot.AddEventTrack(Name ?? string.Empty);
            track.Muted = Muted;
            if (Events is null)
                return;

            for (int i = 0; i < Events.Count; i++)
            {
                TimelineEvent? evt = Events[i];
                if (evt is null)
                    throw new InvalidDataException($"Event track '{Name}' in slot '{context.SlotId}' contains a null event at index {i}.");
                if (evt is not ITimelineEvent<TTarget> typedEvent)
                {
                    throw new InvalidDataException(
                        $"Event '{evt.GetType().FullName}' in track '{Name}' on slot '{context.SlotId}' is incompatible with target type '{typeof(TTarget).FullName}'.");
                }

                track.Add(typedEvent);
            }
        }
    }
}
