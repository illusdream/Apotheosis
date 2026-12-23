#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Animation.Serialization
{
    /// <summary>持续窗口轨道的 JSON 配置数据。</summary>
    [JsonModel, JsonDerived("window")]
    public sealed partial class TimelineWindowTrackData : TimelineTrackData
    {
        /// <summary>多态窗口节点列表。</summary>
        [JsonField("windows")]
        public List<TimelineWindow> Windows { get; set; } = new();

        /// <inheritdoc/>
        public override void CompileInto<TTarget>(ObjectTrack<TTarget> slot, in TimelineCompileContext context)
        {
            ArgumentNullException.ThrowIfNull(slot);
            WindowTrack<TTarget> track = slot.AddWindowTrack(Name ?? string.Empty);
            track.Muted = Muted;
            if (Windows is null)
                return;

            for (int i = 0; i < Windows.Count; i++)
            {
                TimelineWindow? win = Windows[i];
                if (win is null)
                    throw new InvalidDataException($"Window track '{Name}' in slot '{context.SlotId}' contains a null window at index {i}.");
                if (win is not ITimelineWindow<TTarget> typedWindow)
                {
                    throw new InvalidDataException(
                        $"Window '{win.GetType().FullName}' in track '{Name}' on slot '{context.SlotId}' is incompatible with target type '{typeof(TTarget).FullName}'.");
                }

                track.Add(typedWindow);
            }
        }
    }
}
