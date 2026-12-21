#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Mathematics;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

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
                if (evt is not TimelineEvent<TTarget> typedEvent)
                {
                    throw new InvalidDataException(
                        $"Event '{evt.GetType().FullName}' in track '{Name}' on slot '{context.SlotId}' is incompatible with target type '{typeof(TTarget).FullName}'.");
                }

                track.Add(typedEvent);
            }
        }
    }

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
                if (win is not TimelineWindow<TTarget> typedWindow)
                {
                    throw new InvalidDataException(
                        $"Window '{win.GetType().FullName}' in track '{Name}' on slot '{context.SlotId}' is incompatible with target type '{typeof(TTarget).FullName}'.");
                }

                track.Add(typedWindow);
            }
        }
    }

    /// <summary>动画片段轨道的 JSON 配置数据。</summary>
    [JsonModel, JsonDerived("animation")]
    public sealed partial class TimelineAnimationTrackData : TimelineTrackData
    {
        /// <summary>目标动画混合层索引。</summary>
        [JsonField("layer")]
        public int LayerIndex { get; set; } = 1;

        /// <summary>轨道所在动画层的混合方式。</summary>
        [JsonField("blend")]
        public ClipBlendMode BlendMode { get; set; } = ClipBlendMode.Override;

        /// <summary>轨道层的属性遮罩白名单，为 <see langword="null"/> 或空列表时不限制属性。</summary>
        [JsonField("mask")]
        public List<string>? MaskProperties { get; set; }

        /// <summary>轨道进入片段时的淡入时长。</summary>
        [JsonField("fadeIn")]
        public float FadeIn { get; set; }

        /// <summary>轨道离开片段时的淡出时长。</summary>
        [JsonField("fadeOut")]
        public float FadeOut { get; set; }

        /// <summary>淡入淡出使用的缓动曲线。</summary>
        [JsonField("ease")]
        public EaseType Ease { get; set; } = EaseType.Linear;

        /// <summary>轨道进入片段时的过渡方式。</summary>
        [JsonField("transition")]
        public TransitionMode Transition { get; set; } = TransitionMode.CrossFade;

        /// <summary>动画片段配置列表。</summary>
        [JsonField("clips")]
        public List<TimelineAnimationClipData> Clips { get; set; } = new();

        /// <inheritdoc/>
        public override void CompileInto<TTarget>(ObjectTrack<TTarget> slot, in TimelineCompileContext context)
        {
            ArgumentNullException.ThrowIfNull(slot);
            if (slot is not ObjectTrack<AnimationRuntime> animSlot)
            {
                throw new InvalidDataException(
                    $"Animation track '{Name}' in slot '{context.SlotId}' requires target type '{typeof(AnimationRuntime).FullName}', got '{typeof(TTarget).FullName}'.");
            }
            if (!float.IsFinite(FadeIn) || FadeIn < 0f)
                throw new InvalidDataException($"Animation track '{Name}' in slot '{context.SlotId}' has invalid FadeIn: {FadeIn}.");
            if (!float.IsFinite(FadeOut) || FadeOut < 0f)
                throw new InvalidDataException($"Animation track '{Name}' in slot '{context.SlotId}' has invalid FadeOut: {FadeOut}.");
            if (Clips is null)
                throw new InvalidDataException($"Animation track '{Name}' in slot '{context.SlotId}' has null Clips collection.");

            AnimationMask? mask = null;
            if (MaskProperties is { Count: > 0 })
            {
                mask = new AnimationMask(AnimationMaskMode.Include);
                for (int i = 0; i < MaskProperties.Count; i++)
                {
                    string? propertyId = MaskProperties[i];
                    if (string.IsNullOrWhiteSpace(propertyId))
                        throw new InvalidDataException($"Animation track '{Name}' in slot '{context.SlotId}' contains an empty mask property at index {i}.");
                    mask.Add(propertyId);
                }
            }

            string trackName = string.IsNullOrEmpty(Name) ? "Animation" : Name;
            TimelineAnimationTrack track = new(trackName)
            {
                Muted = Muted,
                LayerIndex = LayerIndex,
                BlendMode = BlendMode,
                Mask = mask,
                FadeIn = FadeIn,
                FadeOut = FadeOut,
                Ease = Ease,
                Transition = Transition,
            };

            for (int i = 0; i < Clips.Count; i++)
            {
                TimelineAnimationClipData? clipData = Clips[i];
                if (clipData is null)
                    throw new InvalidDataException($"Animation track '{Name}' in slot '{context.SlotId}' contains a null clip at index {i}.");
                if (string.IsNullOrWhiteSpace(clipData.ClipPath))
                    throw new InvalidDataException($"Animation track '{Name}' in slot '{context.SlotId}' contains an empty ClipPath at index {i}.");
                if (!context.TryResolveAsset<AnimationClip>(clipData.ClipPath, out AnimationClip? clip))
                    throw new InvalidDataException($"Failed to resolve animation clip '{clipData.ClipPath}' in track '{Name}' on slot '{context.SlotId}'.");
                if (!float.IsFinite(clipData.StartTime))
                    throw new InvalidDataException($"Animation clip '{clipData.ClipPath}' in track '{Name}' on slot '{context.SlotId}' has invalid StartTime: {clipData.StartTime}.");
                if (!float.IsFinite(clipData.Duration) || clipData.Duration < 0f)
                    throw new InvalidDataException($"Animation clip '{clipData.ClipPath}' in track '{Name}' on slot '{context.SlotId}' has invalid Duration: {clipData.Duration}.");
                if (!float.IsFinite(clipData.ClipIn))
                    throw new InvalidDataException($"Animation clip '{clipData.ClipPath}' in track '{Name}' on slot '{context.SlotId}' has invalid ClipIn: {clipData.ClipIn}.");
                if (!float.IsFinite(clipData.Speed))
                    throw new InvalidDataException($"Animation clip '{clipData.ClipPath}' in track '{Name}' on slot '{context.SlotId}' has invalid Speed: {clipData.Speed}.");
                if (!float.IsFinite(clipData.Weight) || clipData.Weight < 0f)
                    throw new InvalidDataException($"Animation clip '{clipData.ClipPath}' in track '{Name}' on slot '{context.SlotId}' has invalid Weight: {clipData.Weight}.");

                track.AddClip(new TimelineAnimationClip(clip)
                {
                    StartTime = clipData.StartTime,
                    Duration = clipData.Duration == 0f ? clip.Duration : clipData.Duration,
                    ClipIn = clipData.ClipIn,
                    Speed = clipData.Speed,
                    Weight = clipData.Weight,
                    BlendMode = clipData.BlendMode,
                    WrapMode = clipData.WrapMode,
                    Envelope = clipData.Envelope,
                });
            }

            animSlot.AddTrack(track);
        }
    }

    /// <summary>动画片段轨道中单个片段的 JSON 配置数据。</summary>
    [JsonModel]
    public sealed partial class TimelineAnimationClipData
    {
        /// <summary>引用的动画片段资产路径。</summary>
        [JsonField("clip")]
        public string ClipPath { get; set; } = string.Empty;

        /// <summary>片段在时间轴上的起始时间。</summary>
        [JsonField("start")]
        public float StartTime { get; set; }

        /// <summary>片段占用的时间轴持续时长，为 0 时自动取动画片段时长。</summary>
        [JsonField("duration")]
        public float Duration { get; set; }

        /// <summary>片段起点对应的动画局部偏移时间。</summary>
        [JsonField("clipIn")]
        public float ClipIn { get; set; }

        /// <summary>动画片段相对时间轴的播放倍率。</summary>
        [JsonField("speed")]
        public float Speed { get; set; } = 1f;

        /// <summary>片段的基础混合权重。</summary>
        [JsonField("weight")]
        public float Weight { get; set; } = 1f;

        /// <summary>片段在轨道内部的混合方式。</summary>
        [JsonField("blend")]
        public ClipBlendMode BlendMode { get; set; } = ClipBlendMode.Override;

        /// <summary>动画片段的时间包裹模式。</summary>
        [JsonField("wrap")]
        public WrapMode WrapMode { get; set; } = WrapMode.Clamp;

        /// <summary>控制片段头尾淡入淡出的权重包络。</summary>
        [JsonField("envelope")]
        public BlendEnvelope Envelope { get; set; } = BlendEnvelope.None;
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
