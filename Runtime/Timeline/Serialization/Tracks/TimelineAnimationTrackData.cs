#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Timeline;
using Apotheosis.Runtime.Utils;

namespace Apotheosis.Runtime.Timeline.Serialization
{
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
}
