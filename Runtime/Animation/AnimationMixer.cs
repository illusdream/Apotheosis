#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Foundation.Mathematics;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation
{
    /// <summary>管理同一层的输入切换和整体权重。</summary>
    public sealed class AnimationLayer
    {
        private readonly AnimationMixer _mixer;
        private readonly List<AnimationState> _states = new();
        private AnimationFade _fade = new(1f);
        private bool _exiting;

        /// <summary>层索引。</summary>
        public int Index { get; }
        /// <summary>本层对下层的混合方式。</summary>
        public ClipBlendMode BlendMode { get; set; }
        /// <summary>本层的属性遮罩，默认为全部放行。</summary>
        public AnimationMask? Mask { get; set; }
        /// <summary>整层混合权重。</summary>
        public float Weight
        {
            get => _fade.Weight;
            set => StartFade(value, 0f);
        }
        /// <summary>本层的播放状态。</summary>
        public IReadOnlyList<AnimationState> States => _states;

        internal AnimationLayer(AnimationMixer mixer, int index, ClipBlendMode blendMode)
        {
            _mixer = mixer;
            Index = index;
            BlendMode = blendMode;
        }

        /// <summary>按片段的时长和包裹模式播放。</summary>
        public AnimationState Play(AnimationClip clip, float fadeIn = 0f, float fadeOut = 0f, EaseType ease = EaseType.Linear, TransitionMode transition = TransitionMode.CrossFade)
        {
            ArgumentNullException.ThrowIfNull(clip);
            return PlayCore(clip, fadeIn, clip.Duration, clip.WrapMode, fadeOut, ease, transition, hasCustomDuration: false, hasCustomWrapMode: false);
        }

        /// <summary>按指定方式和时长切换输入。</summary>
        public AnimationState Play(IAnimationInput input, float fadeIn = 0f, float duration = float.PositiveInfinity, WrapMode wrapMode = WrapMode.Clamp,
            float fadeOut = 0f, EaseType ease = EaseType.Linear, TransitionMode transition = TransitionMode.CrossFade)
            => PlayCore(input, fadeIn, duration, wrapMode, fadeOut, ease, transition, hasCustomDuration: true, hasCustomWrapMode: true);

        private AnimationState PlayCore(IAnimationInput input, float fadeIn, float duration, WrapMode wrapMode, float fadeOut, EaseType ease, TransitionMode transition,
            bool hasCustomDuration, bool hasCustomWrapMode)
        {
            ArgumentNullException.ThrowIfNull(input);
            if (!(duration >= 0f))
                throw new ArgumentOutOfRangeException(nameof(duration));

            // 惯性由混合器在所有层折叠后处理，层内直接切换到新输入。
            if (transition == TransitionMode.Inertialize && fadeIn > 0f)
            {
                _mixer.RequestInertialize(fadeIn, Mask);
                fadeIn = 0f;
            }
            else if (fadeIn <= 0f)
            {
                _mixer.ClearInertia(Mask);
            }

            // 已清空的层直接恢复，避免新状态的淡入权重被重复相乘。
            if (_exiting)
                StartFade(1f, _states.Count == 0 ? 0f : fadeIn, ease);

            AnimationState? match = null;
            if (fadeIn > 0f)
            {
                for (int i = _states.Count - 1; i >= 0; i--)
                {
                    AnimationState state = _states[i];
                    // 单属性输入可由不同包装实例指向同一个源。
                    if (!state.Retired && (ReferenceEquals(state.Input, input) || input is IPropertyInput property && property.Matches(state.Input)))
                        match = state;
                    else
                        state.FadeOut(fadeIn, ease);
                    if (state.Retired)
                        _states.RemoveAt(i);
                }
            }
            else
            {
                StopStates();
            }

            if (match is null)
            {
                match = new AnimationState(input, Index);
                _states.Add(match);
            }
            match.Play(duration, wrapMode, fadeIn, fadeOut, ease, hasCustomDuration, hasCustomWrapMode);
            return match;
        }

        /// <summary>播放单个属性的动画源。</summary>
        public AnimationState Play<TValue>(string propertyId, IAnimationSource<TValue> source, float fadeIn = 0f, float duration = float.PositiveInfinity, WrapMode wrapMode = WrapMode.Clamp,
            float fadeOut = 0f, EaseType ease = EaseType.Linear, TransitionMode transition = TransitionMode.CrossFade)
        {
            if (transition == TransitionMode.CrossFade && fadeIn > 0f)
            {
                foreach (AnimationState state in _states)
                {
                    if (!state.Retired && state.Input is PropertyInput<TValue> input && ReferenceEquals(input.Source, source) && string.Equals(input.PropertyId, propertyId, StringComparison.Ordinal))
                        return Play(input, fadeIn, duration, wrapMode, fadeOut, ease, transition);
                }
            }
            return Play(new PropertyInput<TValue>(propertyId, source), fadeIn, duration, wrapMode, fadeOut, ease, transition);
        }

        /// <summary>按曲线的尾帧时间和后包裹模式播放。</summary>
        public AnimationState Play<TValue>(string propertyId, AnimationCurve<TValue> curve, float fadeIn = 0f, float fadeOut = 0f, EaseType ease = EaseType.Linear,
            TransitionMode transition = TransitionMode.CrossFade)
        {
            ArgumentNullException.ThrowIfNull(curve);
            return Play(propertyId, curve, fadeIn, curve.EndTime, curve.PostWrapMode, fadeOut, ease, transition);
        }

        /// <summary>淡变整层权重。</summary>
        public void StartFade(float targetWeight, float duration, EaseType ease = EaseType.Linear)
        {
            _exiting = false;
            _fade.Start(targetWeight, duration, ease);
        }

        /// <summary>淡出整层并停止本层播放。</summary>
        public void FadeOut(float duration, EaseType ease = EaseType.Linear)
        {
            _exiting = true;
            _fade.Start(0f, duration, ease);
            if (!_fade.IsFading)
                StopStates();
        }

        /// <summary>立即停止本层播放并取消淡变。</summary>
        public void Stop()
        {
            StopStates();
            StartFade(_exiting ? 1f : Weight, 0f);
        }

        private void StopStates()
        {
            foreach (AnimationState state in _states)
                state.Stop();
            _states.Clear();
        }

        internal void Advance(float deltaTime, List<AnimationState> completed)
        {
            _fade.Advance(deltaTime);
            // 原地压缩，保持完成通知和后续采样的播放顺序。
            int kept = 0;
            for (int i = 0; i < _states.Count; i++)
            {
                AnimationState state = _states[i];
                if (state.Advance(deltaTime, _exiting) && state.OnCompleted is not null)
                    completed.Add(state);
                if (!state.Retired)
                {
                    if (kept != i)
                        _states[kept] = state;
                    kept++;
                }
            }
            if (kept < _states.Count)
                _states.RemoveRange(kept, _states.Count - kept);
            if (_exiting && !_fade.IsFading)
                StopStates();
        }
    }

    /// <summary>按层混合动画输入，按属性标识提供采样结果。</summary>
    public sealed class AnimationMixer : IAnimationSink
    {
        private readonly List<AnimationLayer> _layers = new();
        private readonly List<AnimationState> _completed = new();
        private readonly Dictionary<string, AnimationSlot> _slots = new(StringComparer.Ordinal);
        private readonly List<AnimationSlot> _touchedSlots = new();
        private bool _updating;
        private uint _stopVersion;
        private bool _evaluating;
        private float _activeStateWeight;
        private float _activeLayerWeight;
        private ClipBlendMode _activeBlendMode;
        private AnimationMask? _activeMask;
        private float _pendingDelta;

        /// <summary>按索引升序排列的动画层。</summary>
        public IReadOnlyList<AnimationLayer> Layers => _layers;
        /// <summary>按列表顺序执行的后处理器。</summary>
        public List<AnimationModifier> Modifiers { get; } = new();
        /// <summary>正交于各图层遮罩的全局属性遮罩，两者同时允许时属性才生效。</summary>
        public AnimationMask? GlobalMask { get; set; }

        /// <summary>获取指定层，不存在时按默认混合方式创建。</summary>
        public AnimationLayer GetLayer(int index, ClipBlendMode defaultBlendMode = ClipBlendMode.Override)
        {
            int i = 0;
            while (i < _layers.Count && _layers[i].Index < index)
                i++;
            if (i < _layers.Count && _layers[i].Index == index)
                return _layers[i];

            AnimationLayer layer = new(this, index, defaultBlendMode);
            _layers.Insert(i, layer);
            return layer;
        }

        /// <summary>在指定层播放动画片段。</summary>
        public AnimationState Play(AnimationClip clip, float fadeIn = 0f, int layer = 0, float fadeOut = 0f, EaseType ease = EaseType.Linear, TransitionMode transition = TransitionMode.CrossFade)
            => GetLayer(layer).Play(clip, fadeIn, fadeOut, ease, transition);

        /// <summary>在指定层播放动画输入。</summary>
        public AnimationState Play(IAnimationInput input, float fadeIn = 0f, int layer = 0, float duration = float.PositiveInfinity, WrapMode wrapMode = WrapMode.Clamp,
            float fadeOut = 0f, EaseType ease = EaseType.Linear, TransitionMode transition = TransitionMode.CrossFade)
            => GetLayer(layer).Play(input, fadeIn, duration, wrapMode, fadeOut, ease, transition);

        /// <summary>在指定层播放单个属性的动画源。</summary>
        public AnimationState Play<TValue>(string propertyId, IAnimationSource<TValue> source, float fadeIn = 0f, int layer = 0, float duration = float.PositiveInfinity,
            WrapMode wrapMode = WrapMode.Clamp, float fadeOut = 0f, EaseType ease = EaseType.Linear, TransitionMode transition = TransitionMode.CrossFade)
            => GetLayer(layer).Play(propertyId, source, fadeIn, duration, wrapMode, fadeOut, ease, transition);

        /// <summary>在指定层播放关键帧曲线。</summary>
        public AnimationState Play<TValue>(string propertyId, AnimationCurve<TValue> curve, float fadeIn = 0f, int layer = 0, float fadeOut = 0f, EaseType ease = EaseType.Linear,
            TransitionMode transition = TransitionMode.CrossFade) => GetLayer(layer).Play(propertyId, curve, fadeIn, fadeOut, ease, transition);

        /// <summary>原地替换所有匹配活跃状态的动画输入并返回替换数量。</summary>
        public int ReplaceInput(IAnimationInput oldInput, IAnimationInput newInput)
        {
            ArgumentNullException.ThrowIfNull(oldInput);
            ArgumentNullException.ThrowIfNull(newInput);

            int replaced = 0;
            for (int i = 0; i < _layers.Count; i++)
            {
                IReadOnlyList<AnimationState> states = _layers[i].States;
                for (int j = 0; j < states.Count; j++)
                {
                    AnimationState state = states[j];
                    if (!state.Retired && ReferenceEquals(state.Input, oldInput))
                    {
                        state.ReplaceInput(newInput);
                        replaced++;
                    }
                }
            }

            return replaced;
        }

        /// <summary>请求在下一次求值时对最终输出做惯性过渡。</summary>
        public void RequestInertialize(float duration) => RequestInertialize(duration, null);

        internal void RequestInertialize(float duration, AnimationMask? mask)
        {
            if (!(duration > 0f) || !float.IsFinite(duration))
                return;

            foreach ((string propertyId, AnimationSlot slot) in _slots)
            {
                if (IsGloballyAllowed(propertyId) && (mask is null || mask.Allows(propertyId)))
                    slot.PendingInertialDuration = MathF.Max(slot.PendingInertialDuration, duration);
            }
        }

        internal void ClearInertia(AnimationMask? mask)
        {
            foreach ((string propertyId, AnimationSlot slot) in _slots)
            {
                if (mask is null || mask.Allows(propertyId))
                    slot.ClearInertia();
            }
        }

        /// <summary>淡出指定层。</summary>
        public void FadeOut(float duration, int layer = 0, EaseType ease = EaseType.Linear)
        {
            foreach (AnimationLayer current in _layers)
            {
                if (current.Index == layer)
                {
                    current.FadeOut(duration, ease);
                    break;
                }
            }
        }

        /// <summary>淡出全部层。</summary>
        public void FadeOutAll(float duration, EaseType ease = EaseType.Linear)
        {
            foreach (AnimationLayer layer in _layers)
                layer.FadeOut(duration, ease);
        }

        /// <summary>停止全部层并取消尚未派发的完成通知。</summary>
        public void Stop()
        {
            _stopVersion++;
            _pendingDelta = 0f;
            foreach (AnimationLayer layer in _layers)
                layer.Stop();
            foreach (AnimationSlot slot in _slots.Values)
            {
                slot.ClearDrive();
                slot.ResetInertia();
            }
        }

        /// <summary>推进播放和权重淡变，派发自然完成通知。</summary>
        public void Update(float deltaTime = 1f / 60f)
        {
            if (_updating)
                return;
            if (!(deltaTime >= 0f) || !float.IsFinite(deltaTime))
                throw new ArgumentOutOfRangeException(nameof(deltaTime));

            _updating = true;
            _pendingDelta += deltaTime;
            try
            {
                foreach (AnimationLayer layer in _layers)
                    layer.Advance(deltaTime, _completed);

                // 完成回调中新挂载的后处理器从下一帧开始淡变。
                foreach (AnimationModifier modifier in Modifiers)
                {
                    if (modifier is not null)
                        modifier.AdvanceFade(deltaTime);
                }

                // 已淡出的状态不再归层管理，Stop 仍须取消其待派发回调。
                uint stopVersion = _stopVersion;
                for (int i = 0; i < _completed.Count && stopVersion == _stopVersion; i++)
                {
                    AnimationState state = _completed[i];
                    if (state.State == AnimationPlayState.Completed)
                        state.OnCompleted?.Invoke(state);
                }
            }
            finally
            {
                _completed.Clear();
                _updating = false;
            }
        }

        /// <summary>设置属性的混合基值，按需创建槽位。</summary>
        public void SetBaseValue<TValue>(string propertyId, TValue value)
        {
            AnimationSlot<TValue> slot = GetOrCreateSlot<TValue>(propertyId);
            slot.BaseValue = value;
            slot.ResetFrame();
            slot.ResetInertia(seedHistory: true);
        }

        /// <summary>为属性注册指定累加器和初始基值。</summary>
        public void RegisterSlot<TValue, TAccumulator>(string propertyId, TValue baseValue = default!) where TAccumulator : struct, IValueAccumulator<TValue>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            AnimationSlot<TValue, TAccumulator> slot = new(baseValue);
            slot.ResetInertia(seedHistory: true);
            _slots.Add(propertyId, slot);
        }

        /// <summary>尝试读取指定标识和值类型的混合结果。</summary>
        public bool TryGetValue<TValue>(string propertyId, out TValue value)
        {
            if (_slots.TryGetValue(propertyId, out AnimationSlot? slot) && slot is AnimationSlot<TValue> typed)
            {
                value = typed.Current;
                return true;
            }

            value = default!;
            return false;
        }

        /// <summary>读取指定属性的混合结果。</summary>
        public TValue GetValue<TValue>(string propertyId) => _slots[propertyId].As<TValue>(propertyId).Current;

        /// <summary>返回指定属性槽在本帧是否被动画、惯性或修饰器驱动。</summary>
        public bool IsSlotDriven(string propertyId) => _slots.TryGetValue(propertyId, out AnimationSlot? slot) && slot.ShouldApply;

        /// <summary>从各属性基值开始，按层混合并执行后处理。</summary>
        public void Evaluate()
        {
            if (_evaluating)
                return;

            _evaluating = true;
            try
            {
                foreach (AnimationSlot slot in _slots.Values)
                    slot.ResetFrame();

                foreach (AnimationLayer layer in _layers)
                {
                    IReadOnlyList<AnimationState> states = layer.States;
                    if (layer.Weight <= 0f || states.Count == 0)
                        continue;

                    _activeLayerWeight = layer.Weight;
                    _activeBlendMode = layer.BlendMode;
                    _activeMask = layer.Mask;
                    for (int i = 0; i < states.Count; i++)
                    {
                        AnimationState state = states[i];
                        if (state.Retired || state.Weight <= 0f)
                            continue;

                        _activeStateWeight = state.Weight;
                        state.Input.Evaluate(state.Time, this);
                    }

                    // 只结算本层写过的属性，其余属性沿用下层结果。
                    foreach (AnimationSlot slot in _touchedSlots)
                        slot.EndLayer(_activeLayerWeight, _activeBlendMode);
                    _touchedSlots.Clear();
                }

                // 整层退出时也要处理本帧无人写入的槽；被全局遮罩屏蔽的槽清空待触发时长并将惯性历史重置为基值，避免解除遮罩后从陈旧姿态起跳。
                foreach ((string propertyId, AnimationSlot slot) in _slots)
                {
                    if (!IsGloballyAllowed(propertyId))
                    {
                        slot.PendingInertialDuration = 0f;
                        slot.ResetInertia(seedHistory: true);
                    }
                    else
                    {
                        slot.ResolveInertia(_pendingDelta);
                    }
                }

                // 所有槽记录完惯性历史后再修正当前值，避免把后处理偏移计入速度。
                AnimationModifierContext context = new(this, _pendingDelta);
                foreach (AnimationModifier modifier in Modifiers)
                {
                    if (modifier is { Enabled: true, Weight: > 0f })
                        modifier.Apply(in context);
                }
            }
            finally
            {
                _pendingDelta = 0f;
                _activeMask = null;
                _touchedSlots.Clear();
                _evaluating = false;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IsGloballyAllowed(string propertyId) => GlobalMask is null || GlobalMask.Allows(propertyId);

        internal void SetCurrent<TValue>(string propertyId, TValue value)
        {
            if (!IsGloballyAllowed(propertyId))
                return;

            GetOrCreateSlot<TValue>(propertyId).SetCurrent(value);
        }

        internal void BlendOverrideCurrent<TValue>(string propertyId, TValue value, float weight)
        {
            if (!IsGloballyAllowed(propertyId) || !(weight > 0f) || !float.IsFinite(weight))
                return;

            GetOrCreateSlot<TValue>(propertyId).BlendOverride(value, weight);
        }

        internal void BlendAdditiveCurrent<TValue>(string propertyId, TValue delta, float weight)
        {
            if (!IsGloballyAllowed(propertyId) || !(weight > 0f) || !float.IsFinite(weight))
                return;

            GetOrCreateSlot<TValue>(propertyId).BlendAdditive(delta, weight);
        }

        void IAnimationSink.Write<TValue>(string propertyId, TValue value)
        {
            if (!_evaluating)
                throw new InvalidOperationException("Animation samples can only be written during evaluation.");

            if (!IsGloballyAllowed(propertyId) || (_activeMask is not null && !_activeMask.Allows(propertyId)))
                return;

            AnimationSlot<TValue> slot = GetOrCreateSlot<TValue>(propertyId);
            if (!slot.Touched)
            {
                slot.BeginLayer();
                _touchedSlots.Add(slot);
            }
            slot.Accumulate(value, _activeStateWeight, _activeLayerWeight, _activeBlendMode);
        }

        internal AnimationSlot<TValue> GetOrCreateSlot<TValue>(string propertyId)
        {
            if (!_slots.TryGetValue(propertyId, out AnimationSlot? slot))
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
                slot = AnimationSlot.Create<TValue>();
                _slots.Add(propertyId, slot);
            }
            return slot.As<TValue>(propertyId);
        }

        internal AnimationSlot<TValue> GetOrCreateSlot<TValue, TAccumulator>(string propertyId) where TAccumulator : struct, IValueAccumulator<TValue>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            if (_slots.TryGetValue(propertyId, out AnimationSlot? existing))
                return existing as AnimationSlot<TValue, TAccumulator> ?? throw new InvalidOperationException($"Property '{propertyId}' already has a different value type or accumulator.");

            AnimationSlot<TValue, TAccumulator> slot = new(default!);
            _slots.Add(propertyId, slot);
            return slot;
        }
    }

    // 字典只保存槽引用，写入时恢复强类型，属性值不经过 object。
    internal abstract class AnimationSlot
    {
        internal float PendingInertialDuration;
        internal bool Touched { get; private protected set; }
        // Touched 只覆盖当前层，ShouldApply 保留整帧的写回意图。
        internal bool ShouldApply { get; private protected set; }

        // 停止或更换目标后，旧帧不能再触发写回或发起惯性过渡。
        internal void ClearDrive()
        {
            ShouldApply = false;
            PendingInertialDuration = 0f;
        }

        internal abstract void ResetFrame();
        internal abstract void ResetInertia(bool seedHistory = false);
        internal abstract void ClearInertia();
        internal abstract void ResolveInertia(float dt);
        internal abstract void BeginLayer();
        internal abstract void EndLayer(float layerWeight, ClipBlendMode blendMode);

        internal AnimationSlot<TValue> As<TValue>(string propertyId)
            => this as AnimationSlot<TValue> ?? throw new InvalidOperationException($"Property '{propertyId}' already has a different value type.");

        internal static AnimationSlot Create<TValue>()
        {
            if (typeof(TValue) == typeof(float))
                return new AnimationSlot<float, FloatAccumulator>(default);
            if (typeof(TValue) == typeof(Angle))
                return new AnimationSlot<Angle, AngleAccumulator>(default);
            if (typeof(TValue) == typeof(Vector2))
                return new AnimationSlot<Vector2, Vector2Accumulator>(default);
            if (typeof(TValue) == typeof(Vector3))
                return new AnimationSlot<Vector3, Vector3Accumulator>(default);
            if (typeof(TValue) == typeof(Vector4))
                return new AnimationSlot<Vector4, Vector4Accumulator>(default);
            if (typeof(TValue) == typeof(Quaternion))
                return new AnimationSlot<Quaternion, QuaternionAccumulator>(Quaternion.Identity);
            if (typeof(TValue) == typeof(Color))
                return new AnimationSlot<Color, ColorAccumulator>(default);
            return new AnimationSlot<TValue, DiscreteAccumulator<TValue>>(default!);
        }
    }

    internal abstract class AnimationSlot<TValue>(TValue baseValue) : AnimationSlot
    {
        private readonly InertialHistory<TValue>? _history = InertialHistory<TValue>.Create();

        internal TValue BaseValue { get; set; } = baseValue;
        internal TValue Current { get; set; } = baseValue;

        internal override void ResetInertia(bool seedHistory) => _history?.Reset(BaseValue, seedHistory);

        internal override void ClearInertia()
        {
            PendingInertialDuration = 0f;
            _history?.ClearDecay();
        }

        internal override void ResolveInertia(float dt)
        {
            if (_history is not null)
            {
                if (_history.Resolve(Current, dt, PendingInertialDuration, out TValue result))
                    ShouldApply = true;
                Current = result;
            }
            PendingInertialDuration = 0f;
        }

        internal override void ResetFrame()
        {
            Current = BaseValue;
            Touched = false;
            ShouldApply = false;
        }

        internal void SetCurrent(TValue value)
        {
            Current = value;
            ShouldApply = true;
        }

        internal abstract void Accumulate(TValue value, float stateWeight, float layerWeight, ClipBlendMode blendMode);
        internal abstract void BlendOverride(TValue value, float weight);
        internal abstract void BlendAdditive(TValue delta, float weight);
    }

    internal sealed class AnimationSlot<TValue, TAccumulator>(TValue baseValue) : AnimationSlot<TValue>(baseValue) where TAccumulator : struct, IValueAccumulator<TValue>
    {
        private TAccumulator _accumulator = new();

        internal override void BeginLayer()
        {
            _accumulator.Reset();
            Touched = true;
            ShouldApply = true;
        }

        internal override void Accumulate(TValue value, float stateWeight, float layerWeight, ClipBlendMode blendMode)
        {
            if (blendMode == ClipBlendMode.Additive)
                _accumulator.AccumulateAdditive(value, stateWeight * layerWeight);
            else
                _accumulator.AccumulateOverride(value, stateWeight);
        }

        internal override void EndLayer(float layerWeight, ClipBlendMode blendMode)
        {
            TValue layerResult = _accumulator.Resolve(Current);
            // 层内先归一化，再插值整层，避免多个重叠状态突破层权重。
            if (blendMode == ClipBlendMode.Override && layerWeight < 1f)
                BlendOverride(layerResult, layerWeight);
            else
                Current = layerResult;
            Touched = false;
        }

        internal override void BlendOverride(TValue value, float weight)
        {
            ShouldApply = true;
            if (weight >= 1f)
            {
                Current = value;
                return;
            }

            _accumulator.Reset();
            _accumulator.AccumulateOverride(Current, 1f - weight);
            _accumulator.AccumulateOverride(value, weight);
            Current = _accumulator.Resolve(Current);
        }

        internal override void BlendAdditive(TValue delta, float weight)
        {
            ShouldApply = true;
            _accumulator.Reset();
            _accumulator.AccumulateAdditive(delta, weight);
            Current = _accumulator.Resolve(Current);
        }
    }
}
