#nullable enable

using System;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Utils;

namespace Apotheosis.Runtime.Animation
{
    // 层与状态使用同一套独立于播放倍率的权重时钟。
    internal struct AnimationFade(float weight)
    {
        private float _from;
        private float _target;
        private float _duration;
        private double _elapsed;
        private EaseType _ease;

        internal float Weight { get; private set; } = weight;
        internal readonly bool IsFading => _duration > 0f;
        internal readonly bool IsFadingOut => IsFading && _target == 0f;

        internal void Start(float target, float duration, EaseType ease)
        {
            _from = Weight;
            _target = target > 0f ? Math.Min(target, 1f) : 0f;
            _elapsed = 0d;
            _ease = ease;
            _duration = duration > 0f && float.IsFinite(duration) && _from != _target ? duration : 0f;
            if (!IsFading)
                Weight = _target;
        }

        internal void Advance(double deltaTime)
        {
            if (!IsFading)
                return;

            _elapsed += deltaTime;
            if (_elapsed >= _duration)
            {
                Weight = _target;
                _duration = 0f;
                return;
            }

            float t = MathUtils.EvaluateEase(_ease, (float)(_elapsed / _duration));
            Weight = _from + (_target - _from) * t;
        }
    }

    /// <summary>管理动画的播放时钟、权重和自然完成通知。</summary>
    public sealed class AnimationState
    {
        private AnimationFade _fade;
        private double _cursor;
        private bool _started;
        private bool _manualExit;
        private bool _holdingEnd;
        private WrapMode _wrapMode;
        private bool _hasCustomDuration;
        private bool _hasCustomWrapMode;

        /// <summary>当前播放的动画输入。</summary>
        public IAnimationInput Input { get; private set; }
        /// <summary>当前播放状态。</summary>
        public AnimationPlayState State { get; private set; } = AnimationPlayState.Playing;
        /// <summary>所属层索引。</summary>
        public int LayerIndex { get; }
        /// <summary>当前采样时间。</summary>
        public float Time => (float)FoldCursor();
        /// <summary>播放时长，正无穷表示连续输入。</summary>
        public float Duration { get; private set; }
        /// <summary>播放倍率，负值表示倒放。</summary>
        public float Speed { get; set; } = 1f;
        /// <summary>时间包裹模式。</summary>
        public WrapMode WrapMode
        {
            get => _wrapMode;
            set
            {
                _wrapMode = value;
                _hasCustomWrapMode = true;
            }
        }
        /// <summary>当前混合权重。</summary>
        public float Weight
        {
            get => _fade.Weight;
            set => StartFade(value, 0f);
        }
        /// <summary>是否正在淡变。</summary>
        public bool IsFading => _fade.IsFading;
        /// <summary>是否正在淡出至零。</summary>
        public bool IsFadingOut => _fade.IsFadingOut;
        /// <summary>播放到端点后的淡出时长。</summary>
        public float BlendOutDuration { get; set; }
        /// <summary>尾帧淡出缓动方式。</summary>
        public EaseType BlendOutEase { get; set; } = EaseType.Linear;
        /// <summary>自然完成时触发的回调。</summary>
        public Action<AnimationState>? OnCompleted { get; set; }

        internal bool Retired { get; private set; }

        internal AnimationState(IAnimationInput input, int layerIndex)
        {
            Input = input;
            LayerIndex = layerIndex;
        }

        internal void ReplaceInput(IAnimationInput newInput)
        {
            ArgumentNullException.ThrowIfNull(newInput);
            Input = newInput;

            if (newInput is AnimationClip clip)
            {
                if (!_hasCustomDuration)
                    Duration = clip.Duration;
                if (!_hasCustomWrapMode)
                    _wrapMode = clip.WrapMode;
            }

            // Clamp 模式若热重载缩短了时长则钳制游标；若热重载改成长时长或循环则恢复已到达端点的活跃态。
            if (_started && _wrapMode == WrapMode.Clamp && !float.IsPositiveInfinity(Duration))
                _cursor = Math.Clamp(_cursor, 0d, Duration);

            if (!Retired && !_holdingEnd && State == AnimationPlayState.Completed)
            {
                bool canContinue = _wrapMode != WrapMode.Clamp
                    || float.IsPositiveInfinity(Duration)
                    || (_started && ((Speed > 0f && _cursor < Duration) || (Speed < 0f && _cursor > 0d)));
                if (canContinue)
                    State = AnimationPlayState.Playing;
            }
        }

        internal void Play(float duration, WrapMode wrapMode, float fadeIn, float fadeOut, EaseType ease, bool hasCustomDuration = true, bool hasCustomWrapMode = true)
        {
            // 切回仍在播放的输入时保留连续相位，已到端点的输入则重新起播。
            if (State == AnimationPlayState.Completed || _holdingEnd)
            {
                _started = false;
                _cursor = 0d;
            }
            State = AnimationPlayState.Playing;
            Duration = duration;
            _wrapMode = wrapMode;
            _hasCustomDuration = hasCustomDuration;
            _hasCustomWrapMode = hasCustomWrapMode;
            BlendOutDuration = fadeOut;
            BlendOutEase = ease;
            StartFade(1f, fadeIn, ease);
        }

        /// <summary>暂停播放时钟，保留权重淡变。</summary>
        public void Pause()
        {
            if (State == AnimationPlayState.Playing)
                State = AnimationPlayState.Paused;
        }

        /// <summary>从暂停位置继续播放。</summary>
        public void Resume()
        {
            if (State == AnimationPlayState.Paused)
                State = AnimationPlayState.Playing;
        }

        /// <summary>从当前权重淡变至目标权重。</summary>
        public void StartFade(float targetWeight, float duration, EaseType ease = EaseType.Linear)
        {
            if (Retired)
                return;

            _manualExit = false;
            _holdingEnd = false;
            _fade.Start(targetWeight, duration, ease);
        }

        /// <summary>淡出并停止播放。</summary>
        public void FadeOut(float duration, EaseType ease = EaseType.Linear)
        {
            if (Retired)
                return;

            _manualExit = true;
            _fade.Start(0f, duration, ease);
            if (!IsFading)
                Stop();
        }

        /// <summary>立即停止播放并退出混合。</summary>
        public void Stop()
        {
            State = AnimationPlayState.Stopped;
            Retired = true;
            _fade = default;
        }

        // 返回本帧是否自然完成，通知由调用方在步进结束后统一派发。
        internal bool Advance(float deltaTime, bool layerExiting)
        {
            if (Retired)
                return false;

            double remaining = deltaTime;
            if (State == AnimationPlayState.Playing && !_holdingEnd && AdvanceClock(deltaTime, out double overshoot) && !_manualExit && !layerExiting)
            {
                if (!(BlendOutDuration > 0f))
                {
                    State = AnimationPlayState.Completed;
                    _fade.Advance(deltaTime);
                    return true;
                }

                // 大步跨过端点时，先算到达端点的权重，余下时间才推进尾帧淡出。
                remaining = overshoot;
                _fade.Advance(deltaTime - remaining);
                _holdingEnd = true;
                _fade.Start(0f, BlendOutDuration, BlendOutEase);
            }

            _fade.Advance(remaining);
            if (IsFading)
                return false;
            if (_manualExit)
                Stop();
            else if (_holdingEnd && !layerExiting)
            {
                State = AnimationPlayState.Completed;
                Retired = true;
                return true;
            }
            return false;
        }

        private bool AdvanceClock(float deltaTime, out double overshoot)
        {
            overshoot = deltaTime;
            if (Duration == 0f)
                return true;

            double step = (double)deltaTime * Speed;
            if (step == 0d)
                return false;
            if (!_started)
            {
                // 首次推进前可设置负倍率，此后改变方向不重置游标。
                _cursor = FoldCursor();
                _started = true;
            }

            _cursor += step;
            if (WrapMode != WrapMode.Clamp || float.IsPositiveInfinity(Duration))
                return false;
            if (step > 0d ? _cursor < Duration : _cursor > 0d)
                return false;

            double end = step < 0d ? 0d : Duration;
            overshoot = Math.Clamp((_cursor - end) / Speed, 0d, deltaTime);
            _cursor = end;
            return true;
        }

        private double FoldCursor()
        {
            if (float.IsPositiveInfinity(Duration))
                return _cursor;
            if (!_started)
                return Speed < 0f ? Duration : 0d;
            if (Duration == 0f)
                return 0d;

            // 在双精度域内折叠连续游标，保留跨圈余量和往返方向。
            if (WrapMode == WrapMode.Loop)
            {
                double remainder = _cursor % Duration;
                return remainder < 0d ? remainder + Duration : remainder;
            }
            if (WrapMode == WrapMode.PingPong)
            {
                double period = 2d * Duration;
                double phase = Math.Abs(_cursor % period);
                return phase <= Duration ? phase : period - phase;
            }
            return Math.Clamp(_cursor, 0d, Duration);
        }
    }
}
