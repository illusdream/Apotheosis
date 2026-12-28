#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Utils;

namespace Apotheosis.Runtime.Timeline
{
    /// <summary>在时间轴区间内按偏移、倍率和包络采样动画片段的配置对象。</summary>
    public sealed class TimelineAnimationClip
    {
        private AnimationClip _clip;

        /// <summary>构造指向指定动画片段的时间轴片段配置。</summary>
        public TimelineAnimationClip(AnimationClip clip)
        {
            _clip = clip ?? throw new ArgumentNullException(nameof(clip));
            Duration = clip.Duration;
        }

        /// <summary>关联的动画片段资产。</summary>
        public AnimationClip Clip
        {
            get => _clip;
            set => _clip = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>片段在时间轴上的起始时间。</summary>
        public float StartTime { get; set; }
        /// <summary>片段占用的时间轴持续时长。</summary>
        public float Duration { get; set; }
        /// <summary>片段起点对应的动画局部偏移时间。</summary>
        public float ClipIn { get; set; }
        /// <summary>动画片段相对时间轴的播放倍率。</summary>
        public float Speed { get; set; } = 1f;
        /// <summary>片段的基础混合权重。</summary>
        public float Weight { get; set; } = 1f;
        /// <summary>片段在轨道内部的覆盖或叠加混合方式。</summary>
        public ClipBlendMode BlendMode { get; set; } = ClipBlendMode.Override;
        /// <summary>动画局部时间超出片段时长时的包裹模式。</summary>
        public WrapMode WrapMode { get; set; } = WrapMode.Clamp;
        /// <summary>控制片段头尾淡入淡出的权重包络。</summary>
        public BlendEnvelope Envelope { get; set; } = BlendEnvelope.None;
        /// <summary>片段在时间轴上的结束时间，包含尾帧。</summary>
        public float EndTime => StartTime + Duration;

        /// <summary>尝试将时间轴时刻映射为动画片段的局部采样时间与有效权重。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TrySampleLocalTime(float timelineTime, out float localTime, out float effectiveWeight)
        {
            localTime = 0f;
            effectiveWeight = 0f;
            if (timelineTime < StartTime || timelineTime > EndTime)
                return false;

            // 浮点加减并非互逆，末帧反算的局部时间可能略大于时长。
            float segmentTime = timelineTime == EndTime ? Duration : timelineTime - StartTime;
            float weight = Weight * Envelope.Evaluate(segmentTime, Duration);
            if (!BlendMath.IsValidPositiveWeight(weight))
                return false;

            effectiveWeight = weight;
            float clipDuration = _clip.Duration;
            if (clipDuration <= 0f)
                return true;

            float raw = ClipIn + segmentTime * Speed;
            localTime = WrapMode switch
            {
                WrapMode.Loop => MathUtils.Repeat(raw, clipDuration),
                WrapMode.PingPong => MathUtils.PingPong(raw, clipDuration),
                _ => Math.Clamp(raw, 0f, clipDuration),
            };
            return true;
        }
    }

    /// <summary>按时间轴游标对一组动画片段进行直通或内部混合求值的动画输入。</summary>
    public sealed class TimelineAnimationInput : IAnimationInput
    {
        private readonly IReadOnlyList<TimelineAnimationClip> _clips;
        private AnimationBlendSink? _blendSink;

        /// <summary>构造由外部游标驱动的动画片段集合输入。</summary>
        public TimelineAnimationInput(IReadOnlyList<TimelineAnimationClip> clips)
        {
            _clips = clips ?? throw new ArgumentNullException(nameof(clips));
        }

        /// <summary>当前由时间轴轨道写入的采样游标。</summary>
        public float Cursor { get; set; }
        /// <summary>参与求值的动画片段列表。</summary>
        public IReadOnlyList<TimelineAnimationClip> Clips => _clips;

        /// <inheritdoc/>
        public void Evaluate(float time, IAnimationSink sink)
        {
            _ = time;
            ArgumentNullException.ThrowIfNull(sink);

            TimelineAnimationClip? firstClip = null;
            float firstLocalTime = 0f;
            float firstWeight = 0f;
            int secondIndex = -1;
            float secondLocalTime = 0f;
            float secondWeight = 0f;

            for (int i = 0; i < _clips.Count; i++)
            {
                if (!_clips[i].TrySampleLocalTime(Cursor, out float localTime, out float weight))
                    continue;

                if (firstClip is null)
                {
                    firstClip = _clips[i];
                    firstLocalTime = localTime;
                    firstWeight = weight;
                }
                else
                {
                    secondIndex = i;
                    secondLocalTime = localTime;
                    secondWeight = weight;
                    break;
                }
            }

            if (firstClip is null)
                return;

            // 仅单片段 Override 走零开销直通；单片段 Additive 与多片段重叠统一走 AnimationBlendSink。
            if (secondIndex < 0 && firstClip.BlendMode == ClipBlendMode.Override)
            {
                firstClip.Clip.Evaluate(firstLocalTime, sink);
                return;
            }

            AnimationBlendSink blender = _blendSink ??= new AnimationBlendSink();
            try
            {
                blender.EvaluateInput(firstClip.Clip, firstLocalTime, firstWeight, firstClip.BlendMode);
                if (secondIndex >= 0)
                {
                    TimelineAnimationClip secondClip = _clips[secondIndex];
                    blender.EvaluateInput(secondClip.Clip, secondLocalTime, secondWeight, secondClip.BlendMode);
                    for (int i = secondIndex + 1; i < _clips.Count; i++)
                    {
                        TimelineAnimationClip next = _clips[i];
                        if (next.TrySampleLocalTime(Cursor, out float nextLocalTime, out float nextWeight))
                            blender.EvaluateInput(next.Clip, nextLocalTime, nextWeight, next.BlendMode);
                    }
                }
                blender.FlushTo(sink);
            }
            finally
            {
                blender.Clear();
            }
        }

        internal bool HasActiveClipAt(float cursor)
        {
            for (int i = 0; i < _clips.Count; i++)
            {
                if (_clips[i].TrySampleLocalTime(cursor, out _, out _))
                    return true;
            }
            return false;
        }
    }

    /// <summary>在 <see cref="AnimationRuntime"/> 指定混合层上按时间轴调度动画片段的轨道。</summary>
    public sealed class TimelineAnimationTrack(string name = "Animation") : TimelineTrack<AnimationRuntime>(name)
    {
        private readonly List<TimelineAnimationClip> _clips = new();

        /// <summary>目标动画混合层索引。</summary>
        public int LayerIndex { get; set; } = 1;
        /// <summary>轨道所在动画层的混合方式。</summary>
        public ClipBlendMode BlendMode { get; set; } = ClipBlendMode.Override;
        /// <summary>轨道层的属性遮罩，为空时不限制属性。</summary>
        public AnimationMask? Mask { get; set; }
        /// <summary>轨道进入片段时的淡入时长。</summary>
        public float FadeIn { get; set; }
        /// <summary>轨道离开片段时的淡出时长。</summary>
        public float FadeOut { get; set; }
        /// <summary>淡入淡出使用的缓动曲线。</summary>
        public EaseType Ease { get; set; } = EaseType.Linear;
        /// <summary>轨道进入片段时的过渡方式。</summary>
        public TransitionMode Transition { get; set; } = TransitionMode.CrossFade;
        /// <summary>按添加顺序排列的动画片段。</summary>
        public IReadOnlyList<TimelineAnimationClip> Clips => _clips;

        /// <summary>追加动画片段并返回当前轨道。</summary>
        public TimelineAnimationTrack AddClip(TimelineAnimationClip clip)
        {
            ArgumentNullException.ThrowIfNull(clip);
            _clips.Add(clip);
            return this;
        }

        internal override float ComputeDuration()
        {
            float end = 0f;
            for (int i = 0; i < _clips.Count; i++)
                end = Math.Max(end, _clips[i].EndTime);
            return end;
        }

        internal override ITimelineTrackRuntime CreateRuntime(TimelineTargetGetter<AnimationRuntime> getTarget, TimelineRuntime owner) => new Runtime(this, getTarget);

        private sealed class Runtime(TimelineAnimationTrack track, TimelineTargetGetter<AnimationRuntime> getTarget) : ITimelineSampledRuntime
        {
            private readonly TimelineAnimationInput _input = new(track._clips);
            private AnimationRuntime? _boundTarget;
            private AnimationState? _state;
            private bool _active;
            private AnimationLayer? _savedLayer;
            private ClipBlendMode _savedBlendMode;
            private AnimationMask? _savedMask;

            public AnimationRuntime? CurrentAnimationTarget
            {
                get
                {
                    if (_boundTarget is not null)
                        return _boundTarget;
                    return getTarget(out AnimationRuntime? current) ? current : null;
                }
            }

            public void Evaluate(float time)
            {
                AnimationRuntime? current = getTarget(out AnimationRuntime? resolved) ? resolved : null;
                if (!ReferenceEquals(current, _boundTarget))
                {
                    // 叶引用被替换或失效时，先在旧动画运行时上释放层状态，再切换至新目标。
                    _active = false;
                    ReleaseState(stop: true);
                    _boundTarget = current;
                }

                if (_boundTarget is null)
                    return;

                if (track.Muted || !_input.HasActiveClipAt(time))
                {
                    _active = false;
                    if (_state is null)
                        return;
                    if (_state.State == AnimationPlayState.Stopped)
                        ReleaseState(stop: false);
                    else if (_state.IsFadingOut)
                        return;
                    else if (track.FadeOut > 0f)
                    {
                        // 淡出期间保留句柄，防止重复发起 FadeOut 并确保途中强停/换绑可立即终止。
                        _state.FadeOut(track.FadeOut, track.Ease);
                        if (_state.State == AnimationPlayState.Stopped)
                            ReleaseState(stop: false);
                    }
                    else
                        ReleaseState(stop: true);
                    return;
                }

                _input.Cursor = time;
                if (_active)
                    return;

                // 仅在进入有效片段边沿触发一次 Play，区间内不再与外部或同层其他轨道抢占。
                AnimationLayer layer = _boundTarget.Mixer.GetLayer(track.LayerIndex);
                if (_savedLayer is not null && !ReferenceEquals(_savedLayer, layer))
                    ReleaseState(stop: true);
                if (_savedLayer is null)
                {
                    _savedLayer = layer;
                    _savedBlendMode = layer.BlendMode;
                    _savedMask = layer.Mask;
                }

                layer.BlendMode = track.BlendMode;
                layer.Mask = track.Mask;
                _state = layer.Play(_input, fadeIn: track.FadeIn, duration: float.PositiveInfinity, wrapMode: WrapMode.Clamp,
                    fadeOut: 0f, ease: track.Ease, transition: track.Transition);
                _active = true;
            }

            public void Reset()
            {
                _active = false;
                ReleaseState(stop: true);
                _boundTarget = null;
            }

            private void ReleaseState(bool stop)
            {
                if (_state is not null)
                {
                    if (stop)
                        _state.Stop();
                    _state = null;
                }

                if (_savedLayer is null)
                    return;

                bool hasOtherActiveState = false;
                IReadOnlyList<AnimationState> states = _savedLayer.States;
                for (int i = 0; i < states.Count; i++)
                {
                    AnimationState other = states[i];
                    if (!other.Retired && other.State != AnimationPlayState.Stopped)
                    {
                        hasOtherActiveState = true;
                        break;
                    }
                }

                if (!hasOtherActiveState)
                {
                    _savedLayer.BlendMode = _savedBlendMode;
                    _savedLayer.Mask = _savedMask;
                }
                _savedLayer = null;
                _savedMask = null;
            }
        }
    }

    /// <summary>向 <see cref="AnimationRuntime"/> 对象槽位注册动画片段轨道的扩展方法。</summary>
    public static class TimelineAnimationTrackExtensions
    {
        /// <summary>向 <see cref="AnimationRuntime"/> 对象槽位添加动画片段轨道。</summary>
        public static TimelineAnimationTrack AddAnimationTrack(this ObjectTrack<AnimationRuntime> slot, string name = "Animation")
        {
            ArgumentNullException.ThrowIfNull(slot);
            return slot.AddTrack(new TimelineAnimationTrack(name));
        }
    }
}
