#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Mathematics;
using Apotheosis.Runtime.Foundation.Serialization;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Serialization
{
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

        /// <inheritdoc/>
        public override void CompileInto<TTarget>(ObjectTrack<TTarget> slot, in TimelineCompileContext context)
        {
            ArgumentNullException.ThrowIfNull(slot);
            if (string.IsNullOrWhiteSpace(PropertyId))
                throw new InvalidDataException($"Property track '{Name}' in slot '{context.SlotId}' has an empty PropertyId.");

            if (!context.TryResolveBinding<TTarget>(PropertyId, out IPropertyBinding? binding))
                throw new InvalidDataException($"No binding found for property '{PropertyId}' on slot '{context.SlotId}' ({typeof(TTarget).FullName}).");

            // 经 IPropertyBindingVisitor 双分派取回强类型写入器，全程零反射。
            PropertyTrackBuildVisitor<TTarget> visitor = new(slot, context.SlotId, this);
            binding.Accept(visitor);
        }

        private sealed class PropertyTrackBuildVisitor<TTarget>(ObjectTrack<TTarget> objectTrack, string slotId, TimelinePropertyTrackData propData) : IPropertyBindingVisitor where TTarget : class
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
                else if (typeof(TValue) == typeof(Vector4))
                {
                    PopulateTrack(objectTrack.AddVector4Track((IValueWriter<TTarget, Vector4>)(object)targetWriter, trackName),
                        (List<PropertyClip<Vector4>>)(object)items, propData.Muted, slotId, propData.PropertyId);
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
