#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Mathematics;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Serialization
{
    /// <summary>将反序列化后的 <see cref="TimelineData"/> 零反射编译为强类型 <see cref="TimelineAsset"/>。</summary>
    public sealed class TimelineCompiler
    {
        private readonly Dictionary<string, ISlotBinder> _binders = new(StringComparer.Ordinal);

        /// <summary>注册指定槽位的目标类型与可选动态属性绑定覆盖。</summary>
        public TimelineCompiler BindSlot<TTarget>(string slotId, IReadOnlyList<IPropertyBinding>? customBindings = null) where TTarget : class
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(slotId);
            if (_binders.ContainsKey(slotId))
                throw new ArgumentException($"Slot '{slotId}' is already bound.", nameof(slotId));

            Dictionary<string, IPropertyBinding>? customMap = null;
            if (customBindings is not null)
            {
                customMap = new Dictionary<string, IPropertyBinding>(customBindings.Count, StringComparer.Ordinal);
                for (int i = 0; i < customBindings.Count; i++)
                {
                    IPropertyBinding entry = customBindings[i]
                        ?? throw new ArgumentException($"Custom binding at index {i} for slot '{slotId}' cannot be null.", nameof(customBindings));
                    if (!entry.TargetType.IsAssignableFrom(typeof(TTarget)))
                    {
                        throw new ArgumentException(
                            $"Custom binding '{entry.PropertyId}' targets '{entry.TargetType.FullName}', incompatible with '{typeof(TTarget).FullName}'.",
                            nameof(customBindings));
                    }
                    customMap[entry.PropertyId] = entry;
                }
            }

            _binders.Add(slotId, new SlotBinder<TTarget>(customMap));
            return this;
        }

        /// <summary>校验槽位与轨道契约并编译生成时间轴蓝图；返回的 <see cref="TimelineAsset"/> 直接引用 <paramref name="data"/> 中的曲线与节点实例。</summary>
        public TimelineAsset Compile(TimelineData data)
        {
            ArgumentNullException.ThrowIfNull(data);
            if (!float.IsFinite(data.Duration) || data.Duration < 0f)
                throw new InvalidDataException($"Invalid timeline duration: {data.Duration}.");
            if (data.Slots is null)
                throw new InvalidDataException($"Timeline '{data.Name}' has null Slots collection.");

            TimelineAsset asset = new(data.Name ?? string.Empty);
            HashSet<string> seenSlotIds = new(StringComparer.Ordinal);

            for (int i = 0; i < data.Slots.Count; i++)
            {
                TimelineSlotData? slotData = data.Slots[i];
                if (slotData is null)
                    throw new InvalidDataException($"Timeline '{data.Name}' contains a null slot at index {i}.");
                if (string.IsNullOrWhiteSpace(slotData.SlotId))
                    throw new InvalidDataException($"Timeline '{data.Name}' contains an empty SlotId at index {i}.");
                if (!seenSlotIds.Add(slotData.SlotId))
                    throw new InvalidDataException($"Timeline '{data.Name}' contains duplicate SlotId '{slotData.SlotId}'.");
                if (!_binders.TryGetValue(slotData.SlotId, out ISlotBinder? binder))
                    throw new InvalidDataException($"Timeline '{data.Name}' references unbound slot '{slotData.SlotId}'.");

                binder.BuildSlot(asset, slotData);
            }

            asset.WrapMode = data.WrapMode;
            asset.Duration = data.Duration;
            return asset;
        }

        private interface ISlotBinder
        {
            void BuildSlot(TimelineAsset asset, TimelineSlotData slotData);
        }

        private sealed class SlotBinder<TTarget>(Dictionary<string, IPropertyBinding>? customBindings) : ISlotBinder where TTarget : class
        {
            public void BuildSlot(TimelineAsset asset, TimelineSlotData slotData)
            {
                if (slotData.Tracks is null)
                    throw new InvalidDataException($"Slot '{slotData.SlotId}' has null Tracks collection.");

                ObjectTrack<TTarget> objectTrack = asset.AddObjectTrack<TTarget>(slotData.SlotId);
                for (int i = 0; i < slotData.Tracks.Count; i++)
                {
                    TimelineTrackData? trackData = slotData.Tracks[i];
                    if (trackData is null)
                        throw new InvalidDataException($"Slot '{slotData.SlotId}' contains a null track at index {i}.");

                    switch (trackData)
                    {
                        case TimelinePropertyTrackData propData:
                            BuildPropertyTrack(objectTrack, slotData.SlotId, propData);
                            break;
                        case TimelineEventTrackData eventData:
                            BuildEventTrack(objectTrack, slotData.SlotId, eventData);
                            break;
                        case TimelineWindowTrackData windowData:
                            BuildWindowTrack(objectTrack, slotData.SlotId, windowData);
                            break;
                        default:
                            throw new InvalidDataException($"Unsupported track data type '{trackData.GetType().FullName}' in slot '{slotData.SlotId}'.");
                    }
                }
            }

            private void BuildPropertyTrack(ObjectTrack<TTarget> objectTrack, string slotId, TimelinePropertyTrackData propData)
            {
                if (string.IsNullOrWhiteSpace(propData.PropertyId))
                    throw new InvalidDataException($"Property track '{propData.Name}' in slot '{slotId}' has an empty PropertyId.");

                IPropertyBinding? binding = null;
                if (customBindings is null || !customBindings.TryGetValue(propData.PropertyId, out binding))
                    PropertyBindingRegistry.TryGetBinding(typeof(TTarget), propData.PropertyId, out binding);

                if (binding is null)
                    throw new InvalidDataException($"No binding found for property '{propData.PropertyId}' on slot '{slotId}' ({typeof(TTarget).FullName}).");

                // 经 IPropertyBindingVisitor 双分派取回强类型写入器，全程零反射。
                PropertyTrackBuildVisitor visitor = new(objectTrack, slotId, propData);
                binding.Accept(visitor);
            }

            private static void BuildEventTrack(ObjectTrack<TTarget> objectTrack, string slotId, TimelineEventTrackData eventData)
            {
                EventTrack<TTarget> track = objectTrack.AddEventTrack(eventData.Name ?? string.Empty);
                track.Muted = eventData.Muted;
                if (eventData.Events is null)
                    return;

                for (int i = 0; i < eventData.Events.Count; i++)
                {
                    TimelineEvent? evt = eventData.Events[i];
                    if (evt is null)
                        throw new InvalidDataException($"Event track '{eventData.Name}' in slot '{slotId}' contains a null event at index {i}.");
                    if (evt is not TimelineEvent<TTarget> typedEvent)
                    {
                        throw new InvalidDataException(
                            $"Event '{evt.GetType().FullName}' in track '{eventData.Name}' on slot '{slotId}' is incompatible with target type '{typeof(TTarget).FullName}'.");
                    }

                    track.Add(typedEvent);
                }
            }

            private static void BuildWindowTrack(ObjectTrack<TTarget> objectTrack, string slotId, TimelineWindowTrackData windowData)
            {
                WindowTrack<TTarget> track = objectTrack.AddWindowTrack(windowData.Name ?? string.Empty);
                track.Muted = windowData.Muted;
                if (windowData.Windows is null)
                    return;

                for (int i = 0; i < windowData.Windows.Count; i++)
                {
                    TimelineWindow? win = windowData.Windows[i];
                    if (win is null)
                        throw new InvalidDataException($"Window track '{windowData.Name}' in slot '{slotId}' contains a null window at index {i}.");
                    if (win is not TimelineWindow<TTarget> typedWindow)
                    {
                        throw new InvalidDataException(
                            $"Window '{win.GetType().FullName}' in track '{windowData.Name}' on slot '{slotId}' is incompatible with target type '{typeof(TTarget).FullName}'.");
                    }

                    track.Add(typedWindow);
                }
            }

            private sealed class PropertyTrackBuildVisitor(ObjectTrack<TTarget> objectTrack, string slotId, TimelinePropertyTrackData propData) : IPropertyBindingVisitor
            {
                public void Visit<TBindingTarget, TValue>(IValueReader<TBindingTarget, TValue>? reader, IValueWriter<TBindingTarget, TValue>? writer)
                {
                    if (writer is null)
                        throw new InvalidDataException($"Property binding '{propData.PropertyId}' on slot '{slotId}' is read-only.");
                    if (writer is not IValueWriter<TTarget, TValue> targetWriter)
                    {
                        throw new InvalidDataException(
                            $"Property binding '{propData.PropertyId}' writer type '{writer.TargetType.FullName}' is incompatible with slot '{slotId}' ({typeof(TTarget).FullName}).");
                    }
                    if (propData.Clips is not TimelinePropertyClipList<TValue> clipList)
                    {
                        string actualType = propData.Clips is null ? "null" : propData.Clips.GetType().FullName ?? propData.Clips.GetType().Name;
                        throw new InvalidDataException(
                            $"Property track '{propData.PropertyId}' on slot '{slotId}' expects '{typeof(TValue).FullName}' clips, got '{actualType}'.");
                    }
                    if (clipList.Items is null)
                        throw new InvalidDataException($"Property track '{propData.PropertyId}' on slot '{slotId}' has null clip Items collection.");

                    string? trackName = string.IsNullOrEmpty(propData.Name) ? propData.PropertyId : propData.Name;
                    List<PropertyClip<TValue>> items = clipList.Items;

                    if (typeof(TValue) == typeof(float))
                    {
                        PopulateTrack(objectTrack.AddFloatTrack((IValueWriter<TTarget, float>)(object)targetWriter, trackName),
                            (List<PropertyClip<float>>)(object)items, propData.Muted, slotId, propData.PropertyId);
                    }
                    else if (typeof(TValue) == typeof(Angle))
                    {
                        PopulateTrack(objectTrack.AddAngleTrack((IValueWriter<TTarget, Angle>)(object)targetWriter, trackName),
                            (List<PropertyClip<Angle>>)(object)items, propData.Muted, slotId, propData.PropertyId);
                    }
                    else if (typeof(TValue) == typeof(Vector2))
                    {
                        PopulateTrack(objectTrack.AddVector2Track((IValueWriter<TTarget, Vector2>)(object)targetWriter, trackName),
                            (List<PropertyClip<Vector2>>)(object)items, propData.Muted, slotId, propData.PropertyId);
                    }
                    else if (typeof(TValue) == typeof(Vector3))
                    {
                        PopulateTrack(objectTrack.AddVector3Track((IValueWriter<TTarget, Vector3>)(object)targetWriter, trackName),
                            (List<PropertyClip<Vector3>>)(object)items, propData.Muted, slotId, propData.PropertyId);
                    }
                    else if (typeof(TValue) == typeof(Quaternion))
                    {
                        PopulateTrack(objectTrack.AddQuaternionTrack((IValueWriter<TTarget, Quaternion>)(object)targetWriter, trackName),
                            (List<PropertyClip<Quaternion>>)(object)items, propData.Muted, slotId, propData.PropertyId);
                    }
                    else if (typeof(TValue) == typeof(Color))
                    {
                        PopulateTrack(objectTrack.AddColorTrack((IValueWriter<TTarget, Color>)(object)targetWriter, trackName),
                            (List<PropertyClip<Color>>)(object)items, propData.Muted, slotId, propData.PropertyId);
                    }
                    else
                    {
                        PopulateTrack(objectTrack.AddDiscreteTrack(targetWriter, trackName), items, propData.Muted, slotId, propData.PropertyId);
                    }
                }

                private static void PopulateTrack<TValue, TAccumulator>(PropertyTrack<TTarget, TValue, TAccumulator> track,
                    List<PropertyClip<TValue>> items, bool muted, string slotId, string propertyId)
                    where TAccumulator : struct, IValueAccumulator<TValue>
                {
                    track.Muted = muted;
                    for (int i = 0; i < items.Count; i++)
                    {
                        PropertyClip<TValue>? clip = items[i];
                        if (clip is null)
                            throw new InvalidDataException($"Property track '{propertyId}' on slot '{slotId}' contains a null clip at index {i}.");
                        track.AddClip(clip);
                    }
                }
            }
        }
    }
}
