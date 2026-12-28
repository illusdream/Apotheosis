#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Foundation.Serialization.Hosting;
using Apotheosis.Runtime.Timeline;
using Apotheosis.Runtime.Timeline.Serialization;
using Apotheosis.Runtime.Utils;

namespace Apotheosis.DebugTool.LiveLink
{
    /// <summary>管理 Live Link 实时 <c>.anim</c> 与 <c>.timeline</c> 预览会话的生命周期与帧同步。</summary>
    public sealed class LiveLinkPreviewController
    {
        /// <summary>默认单动画预览混合层索引。</summary>
        public const int DefaultPreviewLayer = 100;

        /// <summary>空闲预览模式标识。</summary>
        public const string ModeNone = "none";

        /// <summary>单动画片段预览模式标识。</summary>
        public const string ModeAnim = "anim";

        /// <summary>时间轴预览模式标识。</summary>
        public const string ModeTimeline = "timeline";

        private const int MaxLoopRangeCrossingsPerTick = 1024;

        private AnimationRuntime? _animRuntime;
        private AnimationLayer? _savedAnimLayer;
        private ClipBlendMode _savedAnimBlendMode;
        private AnimationMask? _savedAnimMask;
        private float _savedAnimLayerWeight;
        private AnimationState? _animState;
        private TimelineAnimationInput? _animInput;
        private float _animDuration;
        private WrapMode _animWrapMode;
        private double _animRawTime;

        private TimelineRuntime? _timelineRuntime;
        private readonly HashSet<string> _timelineTargetIds = new(StringComparer.Ordinal);
        private float _timelineDuration;
        private double _timelineLoopTime;

        private float _speed = 1f;
        private bool _hasLoopRange;
        private float _loopStart;
        private float _loopEnd;

        /// <summary>当前是否存在活跃预览会话。</summary>
        public bool IsPreviewing => ActiveMode != ModeNone;

        /// <summary>当前预览模式（<c>none</c>、<c>anim</c> 或 <c>timeline</c>）。</summary>
        public string ActiveMode { get; private set; } = ModeNone;

        /// <summary>当前预览关联的目标标识或时间轴名称。</summary>
        public string? ActiveTargetId { get; private set; }

        /// <summary>当前预览播放头时间（秒）。</summary>
        public float CurrentTime { get; private set; }

        /// <summary>当前预览是否处于自动播放状态。</summary>
        public bool IsPlaying { get; private set; }

        /// <summary>当前预览播放倍率。</summary>
        public float Speed => _speed;

        /// <summary>当前是否启用自定义区间循环。</summary>
        public bool HasLoopRange => _hasLoopRange;

        /// <summary>自定义区间循环起始时间（秒）。</summary>
        public float LoopStart => _loopStart;

        /// <summary>自定义区间循环结束时间（秒）。</summary>
        public float LoopEnd => _loopEnd;

        /// <summary>最近一次预览异常摘要。</summary>
        public string? LastError { get; private set; }

        /// <summary>判断当前活跃的动画或时间轴预览是否正在驱动指定目标标识。</summary>
        public bool IsDrivingTarget(string targetId)
        {
            if (string.IsNullOrWhiteSpace(targetId))
                return false;
            if (ActiveMode == ModeAnim)
                return string.Equals(ActiveTargetId, targetId, StringComparison.Ordinal);
            return ActiveMode == ModeTimeline && _timelineRuntime is not null && _timelineTargetIds.Contains(targetId);
        }

        /// <summary>在指定动画运行时的高优先级预览层上启动实时 <c>.anim</c> 预览。</summary>
        public void StartAnimPreview(string targetId, AnimationRuntime runtime, string animJson, float time, bool playing,
            int layerIndex = DefaultPreviewLayer, float speed = 1f, float? loopStart = null, float? loopEnd = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
            ArgumentNullException.ThrowIfNull(runtime);
            ArgumentException.ThrowIfNullOrWhiteSpace(animJson);
            if (!float.IsFinite(time))
                throw new InvalidDataException($"Invalid preview time: {time}.");

            ValidateSpeed(speed);
            bool hasLoopRange = ValidateLoopRange(loopStart, loopEnd, out float validLoopStart, out float validLoopEnd);

            // 先完成反序列化校验，再停止旧预览，避免损坏载荷中断已有会话。
            AnimationClip clip = JsonSerialization.FromJson<AnimationClip>(animJson);

            StopPreview();
            LastError = null;

            try
            {
                float duration = clip.Duration;
                WrapMode wrapMode = clip.WrapMode;
                bool isPlaying = duration > 0f && playing;
                // 零时长单帧静态 Pose 需给予正长度采样窗口，避免 BlendEnvelope 因时长 <= 0 返回零权重。
                float sampleWindowDuration = duration > 0f ? duration : 1f;

                _animDuration = duration;
                _animWrapMode = wrapMode;
                _speed = speed;
                _hasLoopRange = hasLoopRange;
                _loopStart = validLoopStart;
                _loopEnd = validLoopEnd;
                IsPlaying = isPlaying;

                ResolveAnimPreviewTimes(time, out float sampleTime, out float displayTime, out double rawTime);

                TimelineAnimationClip previewClip = new(clip)
                {
                    StartTime = 0f,
                    Duration = sampleWindowDuration,
                    WrapMode = wrapMode,
                };
                TimelineAnimationInput input = new([previewClip])
                {
                    Cursor = sampleTime,
                };

                AnimationLayer layer = runtime.Mixer.GetLayer(layerIndex);
                _savedAnimLayer = layer;
                _savedAnimBlendMode = layer.BlendMode;
                _savedAnimMask = layer.Mask;
                _savedAnimLayerWeight = layer.Weight;

                layer.BlendMode = ClipBlendMode.Override;
                layer.Mask = null;
                layer.Weight = 1f;

                _animRuntime = runtime;
                _animInput = input;
                _animRawTime = rawTime;
                _animState = layer.Play(input, fadeIn: 0f, duration: float.PositiveInfinity, wrapMode: WrapMode.Clamp, fadeOut: 0f, ease: EaseType.Linear, transition: TransitionMode.CrossFade);

                ActiveMode = ModeAnim;
                ActiveTargetId = targetId;
                CurrentTime = displayTime;

                // 立即求值写回，确保暂停拖帧与无头环境也能即时反映目标属性变化。
                runtime.Evaluate();
            }
            catch (Exception ex)
            {
                SafeStopPreview();
                LastError = $"Anim preview failed: {ex.Message}";
                throw;
            }
        }

        /// <summary>编译并启动实时 <c>.timeline</c> 预览，支持内联未落盘 <c>.anim</c> 与多目标同步驱动。</summary>
        public void StartTimelinePreview(string timelineJson, Dictionary<string, string>? slotTargetMap, Dictionary<string, string>? inlineAnimJsons,
            float time, bool playing, Func<string, LiveLinkTargetResolution?> targetResolver, float speed = 1f, float? loopStart = null, float? loopEnd = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(timelineJson);
            ArgumentNullException.ThrowIfNull(targetResolver);
            if (!float.IsFinite(time))
                throw new InvalidDataException($"Invalid preview time: {time}.");

            ValidateSpeed(speed);
            bool hasLoopRange = ValidateLoopRange(loopStart, loopEnd, out float validLoopStart, out float validLoopEnd);

            TimelineData data = JsonSerialization.FromJson<TimelineData>(timelineJson);
            TimelineCompiler compiler = new();
            Dictionary<string, AnimationClip> inlineClipCache = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string>? normalizedInlineLookup = BuildNormalizedInlineLookup(inlineAnimJsons);

            compiler.SetAssetResolver<AnimationClip>(path => ResolvePreviewClip(path, normalizedInlineLookup, inlineClipCache));
            TimelineAsset asset = compiler.Compile(data);

            List<(string InputId, TimelineInput Input)> resolvedInputs = new(asset.Inputs.Count);
            HashSet<string> boundTargetIds = new(StringComparer.Ordinal);
            for (int i = 0; i < asset.Inputs.Count; i++)
            {
                TimelineInputBindingInfo inputInfo = asset.Inputs[i];
                string? mappedTargetId = null;
                bool hasExplicitMap = slotTargetMap is not null
                    && slotTargetMap.TryGetValue(inputInfo.Id, out mappedTargetId)
                    && !string.IsNullOrWhiteSpace(mappedTargetId);

                if (hasExplicitMap)
                {
                    string resolvedTargetId = mappedTargetId!;
                    LiveLinkTargetResolution? resolved = targetResolver(resolvedTargetId);
                    if (resolved is null)
                        throw new InvalidDataException($"Cannot resolve target '{resolvedTargetId}' for timeline input '{inputInfo.Id}'.");
                    if (resolved.Target is not TimelineInput timelineInput)
                        throw new InvalidDataException($"Target '{resolvedTargetId}' for timeline input '{inputInfo.Id}' is not a TimelineInput.");
                    if (!inputInfo.Descriptor.RootType.IsInstanceOfType(timelineInput))
                    {
                        throw new InvalidDataException(
                            $"Target '{resolvedTargetId}' ({timelineInput.GetType().Name}) is incompatible with timeline input '{inputInfo.Id}' ({inputInfo.Descriptor.TypeId}).");
                    }

                    resolvedInputs.Add((inputInfo.Id, timelineInput));
                    boundTargetIds.Add(resolvedTargetId);
                    continue;
                }

                // 隐式发现：先按 input.Id 尝试，未命中或类型不兼容时继续回退 DefaultId；仍不兼容则留空跳过，避免手持不兼容武器中断预览。
                if (TryResolveCompatibleInput(targetResolver, inputInfo.Id, inputInfo.Descriptor.RootType, out TimelineInput? implicitInput))
                {
                    resolvedInputs.Add((inputInfo.Id, implicitInput));
                    boundTargetIds.Add(inputInfo.Id);
                }
                else if (!string.Equals(inputInfo.Id, inputInfo.Descriptor.DefaultId, StringComparison.Ordinal)
                    && TryResolveCompatibleInput(targetResolver, inputInfo.Descriptor.DefaultId, inputInfo.Descriptor.RootType, out implicitInput))
                {
                    resolvedInputs.Add((inputInfo.Id, implicitInput));
                    boundTargetIds.Add(inputInfo.Descriptor.DefaultId);
                }
            }

            // 必须在绑定并捕获新时间轴初值之前停掉旧预览，确保初值快照干净。
            StopPreview();
            LastError = null;

            try
            {
                TimelineRuntime runtime = new(asset);
                _timelineRuntime = runtime;

                for (int i = 0; i < resolvedInputs.Count; i++)
                {
                    (string inputId, TimelineInput input) = resolvedInputs[i];
                    if (!runtime.TryBindInput(inputId, input))
                        throw new InvalidDataException($"Failed to bind timeline input '{inputId}'.");
                }

                _timelineTargetIds.Clear();
                foreach (string targetId in boundTargetIds)
                    _timelineTargetIds.Add(targetId);

                _timelineDuration = asset.Duration;
                _speed = speed;
                _hasLoopRange = hasLoopRange;
                _loopStart = validLoopStart;
                _loopEnd = validLoopEnd;

                ActiveMode = ModeTimeline;
                ActiveTargetId = !string.IsNullOrWhiteSpace(data.Name) ? data.Name : string.Join(", ", boundTargetIds);
                IsPlaying = (hasLoopRange || _timelineDuration > 0f) && playing;

                ApplyTimelineState(runtime, time);
            }
            catch (Exception ex)
            {
                SafeStopPreview();
                LastError = $"Timeline preview failed: {ex.Message}";
                throw;
            }
        }

        /// <summary>热更新当前预览播放头时间、可选播放状态、播放倍率与自定义区间循环，无需重发载荷。</summary>
        public void SetPreviewTime(float time, bool? playing = null, float? speed = null, bool? loopRangeEnabled = null, float loopStart = 0f, float loopEnd = 0f)
        {
            if (!IsPreviewing)
                throw new InvalidOperationException("No active LiveLink preview session.");
            if (!float.IsFinite(time))
                throw new InvalidDataException($"Invalid preview time: {time}.");

            if (speed.HasValue)
                ValidateSpeed(speed.Value);

            float validLoopStart = 0f;
            float validLoopEnd = 0f;
            if (loopRangeEnabled == true)
                ValidateLoopRange(loopStart, loopEnd, out validLoopStart, out validLoopEnd);

            try
            {
                if (speed.HasValue)
                    _speed = speed.Value;

                if (loopRangeEnabled.HasValue)
                {
                    if (loopRangeEnabled.Value)
                    {
                        _hasLoopRange = true;
                        _loopStart = validLoopStart;
                        _loopEnd = validLoopEnd;
                    }
                    else
                    {
                        _hasLoopRange = false;
                        _loopStart = 0f;
                        _loopEnd = 0f;
                    }
                }

                bool targetPlaying = playing ?? IsPlaying;
                if (ActiveMode == ModeAnim)
                    IsPlaying = _animDuration > 0f && targetPlaying;
                else if (ActiveMode == ModeTimeline)
                    IsPlaying = (_hasLoopRange || _timelineDuration > 0f) && targetPlaying;

                if (ActiveMode == ModeAnim && _animInput is not null && _animRuntime is not null)
                {
                    ResolveAnimPreviewTimes(time, out float sampleTime, out float displayTime, out double rawTime);
                    _animRawTime = rawTime;
                    _animInput.Cursor = sampleTime;
                    CurrentTime = displayTime;
                    _animRuntime.Evaluate();
                    return;
                }

                if (ActiveMode == ModeTimeline && _timelineRuntime is not null)
                    ApplyTimelineState(_timelineRuntime, time);
            }
            catch (Exception ex)
            {
                SafeStopPreview();
                LastError = $"Preview seek failed: {ex.Message}";
                throw;
            }
        }

        /// <summary>在游戏主线程推进当前活跃预览的播放时钟并同步求值。</summary>
        public void Tick(float deltaSeconds)
        {
            if (!IsPreviewing || !IsPlaying || !float.IsFinite(deltaSeconds) || deltaSeconds < 0f)
                return;

            try
            {
                double scaledDt = (double)deltaSeconds * _speed;

                if (ActiveMode == ModeAnim && _animInput is not null && _animRuntime is not null)
                {
                    if (_animDuration <= 0f)
                    {
                        IsPlaying = false;
                        return;
                    }

                    if (_hasLoopRange)
                    {
                        if (scaledDt <= 0d)
                            return;

                        double next = FoldLoopRange(_animRawTime + scaledDt, _loopStart, _loopEnd);
                        float rangeTime = ToLoopRangeFloat(next, _loopStart, _loopEnd);
                        _animRawTime = (float)next >= _loopEnd ? _loopStart : next;
                        _animInput.Cursor = FoldAnimTime(rangeTime, _animDuration, _animWrapMode);
                        CurrentTime = rangeTime;
                    }
                    else
                    {
                        _animRawTime += scaledDt;
                        float foldedTime = FoldAnimTime(_animRawTime, _animDuration, _animWrapMode);
                        _animInput.Cursor = foldedTime;
                        CurrentTime = foldedTime;
                        if (_animWrapMode == WrapMode.Clamp && _animRawTime >= _animDuration)
                        {
                            _animRawTime = _animDuration;
                            IsPlaying = false;
                        }
                    }

                    _animRuntime.Evaluate();
                    return;
                }

                if (ActiveMode == ModeTimeline && _timelineRuntime is not null)
                {
                    TimelineRuntime runtime = _timelineRuntime;
                    if (_hasLoopRange)
                    {
                        if (scaledDt <= 0d)
                            return;

                        AdvanceTimelineLoopRange(runtime, scaledDt);
                    }
                    else
                    {
                        if (_timelineDuration <= 0f)
                        {
                            IsPlaying = false;
                            return;
                        }

                        runtime.Tick((float)scaledDt);
                        if (!ReferenceEquals(_timelineRuntime, runtime))
                            return;

                        CurrentTime = runtime.Time;
                        _timelineLoopTime = runtime.Time;
                        if (runtime.State == TimelinePlayState.Completed)
                            IsPlaying = false;
                    }

                    if (ReferenceEquals(_timelineRuntime, runtime))
                        runtime.EvaluateBoundAnimations();
                }
            }
            catch (Exception ex)
            {
                // 预览求值异常时立刻撤回并记录错误，绝不向外抛异常中断游戏主循环。
                SafeStopPreview();
                LastError = $"Preview tick failed: {ex.Message}";
            }
        }

        /// <summary>幂等停止当前活跃的动画或时间轴预览，并还原层状态与属性初值。</summary>
        public void StopPreview()
        {
            try
            {
                if (_animRuntime is not null)
                {
                    AnimationRuntime runtime = _animRuntime;
                    AnimationLayer? savedLayer = _savedAnimLayer;
                    AnimationState? state = _animState;
                    ClipBlendMode savedBlendMode = _savedAnimBlendMode;
                    AnimationMask? savedMask = _savedAnimMask;
                    float savedWeight = _savedAnimLayerWeight;

                    _animRuntime = null;
                    _savedAnimLayer = null;
                    _savedAnimMask = null;
                    _animState = null;
                    _animInput = null;
                    _animDuration = 0f;
                    _animRawTime = 0d;

                    if (state is not null)
                        state.Stop();

                    if (savedLayer is not null)
                    {
                        bool hasOtherActiveState = false;
                        IReadOnlyList<AnimationState> states = savedLayer.States;
                        for (int i = 0; i < states.Count; i++)
                        {
                            AnimationState other = states[i];
                            if (!ReferenceEquals(other, state) && other.State != AnimationPlayState.Stopped)
                            {
                                hasOtherActiveState = true;
                                break;
                            }
                        }

                        if (!hasOtherActiveState)
                        {
                            // 清空该层状态列表并还原层配置，避免在预览层残留已停止的状态对象。
                            savedLayer.Stop();
                            savedLayer.BlendMode = savedBlendMode;
                            savedLayer.Mask = savedMask;
                            savedLayer.Weight = savedWeight;
                        }
                    }

                    // 触发一次求值，让无驱动通道经 AnimationBinder 自动还原至基值。
                    runtime.Evaluate();
                }

                if (_timelineRuntime is not null)
                {
                    TimelineRuntime timeline = _timelineRuntime;
                    _timelineRuntime = null;
                    _timelineTargetIds.Clear();

                    timeline.Stop(restoreInitial: true);
                    timeline.EvaluateBoundAnimations();
                }
            }
            finally
            {
                _timelineTargetIds.Clear();
                _timelineDuration = 0f;
                _timelineLoopTime = 0d;
                _speed = 1f;
                _hasLoopRange = false;
                _loopStart = 0f;
                _loopEnd = 0f;
                ActiveMode = ModeNone;
                ActiveTargetId = null;
                CurrentTime = 0f;
                IsPlaying = false;
            }
        }

        private void SafeStopPreview()
        {
            try { StopPreview(); }
            catch { /* 忽略错误撤回期间的二次异常，确保状态归零 */ }
        }

        private static bool TryResolveCompatibleInput(Func<string, LiveLinkTargetResolution?> targetResolver, string targetId, Type expectedRootType,
            [NotNullWhen(true)] out TimelineInput? input)
        {
            LiveLinkTargetResolution? resolved = targetResolver(targetId);
            if (resolved?.Target is TimelineInput candidate && expectedRootType.IsInstanceOfType(candidate))
            {
                input = candidate;
                return true;
            }

            input = null;
            return false;
        }

        private static void ValidateSpeed(float speed)
        {
            if (!float.IsFinite(speed) || speed <= 0f)
                throw new InvalidDataException("Property 'speed' must be a finite positive number.");
        }

        private static bool ValidateLoopRange(float? loopStart, float? loopEnd, out float normalizedStart, out float normalizedEnd)
        {
            normalizedStart = 0f;
            normalizedEnd = 0f;
            if (!loopStart.HasValue && !loopEnd.HasValue)
                return false;

            if (!loopStart.HasValue || !loopEnd.HasValue
                || !float.IsFinite(loopStart.Value) || !float.IsFinite(loopEnd.Value)
                || loopStart.Value < 0f || loopEnd.Value <= loopStart.Value)
            {
                throw new InvalidDataException("Properties 'loopStart' and 'loopEnd' must both be finite numbers with 0 <= loopStart < loopEnd.");
            }

            normalizedStart = NormalizeZero(loopStart.Value);
            normalizedEnd = loopEnd.Value;
            return true;
        }

        private static float NormalizeZero(float value) => value == 0f ? 0f : value;

        private static float ResolveAnimDisplayTime(float time, float duration, float foldedTime, bool hasLoopRange, float loopStart, float loopEnd)
            => hasLoopRange && duration > 0f && time >= loopStart && time < loopEnd ? NormalizeZero(time) : foldedTime;

        private void ResolveAnimPreviewTimes(float time, out float sampleTime, out float displayTime, out double rawTime)
        {
            if (IsPlaying && _hasLoopRange)
            {
                // 播放态启用自定义区间时立即将越界时间正向取模折入 [loopStart, loopEnd) 再采样。
                double folded = FoldLoopRange(time, _loopStart, _loopEnd);
                displayTime = ToLoopRangeFloat(folded, _loopStart, _loopEnd);
                rawTime = displayTime;
                sampleTime = FoldAnimTime(displayTime, _animDuration, _animWrapMode);
                return;
            }

            // 暂停态 Scrub 保留精确求值到请求时刻，不强行折回自定义循环区间内。
            sampleTime = FoldAnimTime(time, _animDuration, _animWrapMode);
            displayTime = ResolveAnimDisplayTime(time, _animDuration, sampleTime, _hasLoopRange, _loopStart, _loopEnd);
            rawTime = _hasLoopRange ? displayTime : ResolveRawAnimTime(time, _animDuration, _animWrapMode, sampleTime);
        }

        private void ApplyTimelineState(TimelineRuntime runtime, float time)
        {
            if (IsPlaying)
            {
                if (_hasLoopRange)
                {
                    // 播放态启用自定义区间时立即正向取模折入 [loopStart, loopEnd)，并经 Play 闭合残留窗口与置位首帧事件包含标记。
                    double folded = FoldLoopRange(time, _loopStart, _loopEnd);
                    float rangeTime = ToLoopRangeFloat(folded, _loopStart, _loopEnd);
                    runtime.Play(rangeTime);
                    if (!IsTimelinePlaying(runtime))
                        return;

                    CurrentTime = rangeTime;
                    _timelineLoopTime = rangeTime;
                }
                else
                {
                    runtime.Play(time);
                    if (!IsTimelinePlaying(runtime))
                        return;

                    CurrentTime = runtime.Time;
                    _timelineLoopTime = runtime.Time;
                }
            }
            else
            {
                if (runtime.State == TimelinePlayState.Playing)
                    runtime.Pause();
                runtime.EvaluateAt(time);
                if (!ReferenceEquals(_timelineRuntime, runtime))
                    return;

                float displayTime = _hasLoopRange && time >= _loopStart && time < _loopEnd ? NormalizeZero(time) : runtime.Time;
                CurrentTime = displayTime;
                _timelineLoopTime = displayTime;
            }

            runtime.EvaluateBoundAnimations();
        }

        private bool IsTimelinePlaying(TimelineRuntime runtime)
        {
            if (!ReferenceEquals(_timelineRuntime, runtime))
                return false;
            if (runtime.State != TimelinePlayState.Playing)
            {
                IsPlaying = false;
                CurrentTime = runtime.Time;
                _timelineLoopTime = runtime.Time;
                return false;
            }

            return true;
        }

        private void AdvanceTimelineLoopRange(TimelineRuntime runtime, double scaledDt)
        {
            double span = (double)_loopEnd - _loopStart;
            if (span <= 0d || !double.IsFinite(_timelineLoopTime) || !double.IsFinite(scaledDt))
                return;

            double current = _timelineLoopTime;
            if (current < _loopStart || current >= _loopEnd)
            {
                current = FoldLoopRange(current, _loopStart, _loopEnd);
                float resetTime = ToLoopRangeFloat(current, _loopStart, _loopEnd);
                _timelineLoopTime = resetTime;
                runtime.Play(resetTime);
                if (!IsTimelinePlaying(runtime))
                    return;

                current = resetTime;
            }

            double next = current + scaledDt;
            if (next < _loopEnd && (float)next < _loopEnd)
            {
                float rangeTime = NormalizeZero((float)next);
                _timelineLoopTime = next;
                runtime.EvaluateAt(rangeTime, fireEvents: true);
                if (!IsTimelinePlaying(runtime))
                    return;

                CurrentTime = rangeTime;
                return;
            }

            double rawCrossings;
            double wrapped;
            if (next >= _loopEnd)
            {
                rawCrossings = Math.Floor((next - _loopStart) / span);
                wrapped = FoldLoopRange(next, _loopStart, _loopEnd);
                if ((float)wrapped >= _loopEnd)
                {
                    rawCrossings += 1d;
                    wrapped = _loopStart;
                }
            }
            else
            {
                // next 在双精度下略小于 _loopEnd 但单精度已舍入到 _loopEnd，按完成本圈并回到起点处理。
                rawCrossings = 1d;
                wrapped = _loopStart;
            }

            int crossings = rawCrossings > MaxLoopRangeCrossingsPerTick ? MaxLoopRangeCrossingsPerTick : (int)rawCrossings;
            float finalTime = ToLoopRangeFloat(wrapped, _loopStart, _loopEnd);
            _timelineLoopTime = wrapped;

            for (int i = 0; i < crossings; i++)
            {
                // 先正向推进至区间终点以触发尾部事件与窗口更新，再经 Play(_loopStart) 闭合全部活跃窗口并无事件回到区间起点。
                runtime.EvaluateAt(_loopEnd, fireEvents: true);
                if (!IsTimelinePlaying(runtime))
                    return;

                runtime.Play(_loopStart);
                if (!IsTimelinePlaying(runtime))
                    return;
            }

            runtime.EvaluateAt(finalTime, fireEvents: true);
            if (!IsTimelinePlaying(runtime))
                return;

            CurrentTime = finalTime;
        }

        private static double FoldLoopRange(double time, float loopStart, float loopEnd)
        {
            double span = (double)loopEnd - loopStart;
            if (span <= 0d || !double.IsFinite(time))
                return loopStart;

            if (time >= loopStart && time < loopEnd)
                return time == 0d ? 0d : time;

            double wrapped = loopStart + MathUtils.Repeat(time - loopStart, span);
            // 浮点加法在极靠近 loopEnd 时可能舍入到 loopEnd，收口到 loopStart 以严格保证 [loopStart, loopEnd)。
            return wrapped >= loopEnd ? loopStart : wrapped;
        }

        private static float ToLoopRangeFloat(double time, float loopStart, float loopEnd)
        {
            float value = (float)time;
            if (!float.IsFinite(value) || value < loopStart || value >= loopEnd)
                return loopStart;
            return NormalizeZero(value);
        }

        private static double ResolveRawAnimTime(float time, float duration, WrapMode wrapMode, float foldedTime)
            => duration <= 0f || wrapMode == WrapMode.Clamp ? foldedTime : time;

        private static float FoldAnimTime(double time, float duration, WrapMode wrapMode)
        {
            if (duration <= 0f || !double.IsFinite(time))
                return 0f;

            return wrapMode switch
            {
                WrapMode.Loop => (float)MathUtils.Repeat(time, duration),
                WrapMode.PingPong => (float)MathUtils.PingPong(time, duration),
                _ => (float)Math.Clamp(time, 0d, duration),
            };
        }

        private static Dictionary<string, string>? BuildNormalizedInlineLookup(Dictionary<string, string>? inlineAnimJsons)
        {
            if (inlineAnimJsons is null || inlineAnimJsons.Count == 0)
                return null;

            Dictionary<string, string> lookup = new(inlineAnimJsons.Count, StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in inlineAnimJsons)
            {
                if (TryNormalizeClipPath(pair.Key, out string key))
                    lookup[key] = pair.Value;
            }

            return lookup;
        }

        private static AnimationClip? ResolvePreviewClip(string path, Dictionary<string, string>? normalizedLookup, Dictionary<string, AnimationClip> cache)
        {
            if (!TryNormalizeClipPath(path, out string normalized))
                return null;

            if (cache.TryGetValue(normalized, out AnimationClip? cached))
                return cached;

            if (normalizedLookup is not null && normalizedLookup.TryGetValue(normalized, out string? inlineJson) && !string.IsNullOrWhiteSpace(inlineJson))
            {
                AnimationClip clip = JsonSerialization.FromJson<AnimationClip>(inlineJson);
                cache[normalized] = clip;
                return clip;
            }

            if (JsonAssetManager.TryGet<AnimationClip>(normalized, out JsonAsset<AnimationClip>? asset))
                return asset.Value;

            return null;
        }

        private static bool TryNormalizeClipPath(string? path, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrWhiteSpace(path))
                return false;

            try
            {
                normalized = JsonAssetManager.NormalizePath(path);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}
#endif
