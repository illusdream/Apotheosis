#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Animation.Serialization;
using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Foundation.Serialization.Hosting;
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
        private List<AnimationRuntime>? _timelineAnimRuntimes;
        private readonly HashSet<string> _timelineTargetIds = new(StringComparer.Ordinal);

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

        /// <summary>最近一次预览异常摘要。</summary>
        public string? LastError { get; private set; }

        /// <summary>判断当前活跃的时间轴预览是否正在驱动指定目标标识。</summary>
        public bool IsDrivingTarget(string targetId)
            => !string.IsNullOrWhiteSpace(targetId) && ActiveMode == ModeTimeline && _timelineRuntime is not null && _timelineTargetIds.Contains(targetId);

        /// <summary>在指定动画运行时的高优先级预览层上启动实时 <c>.anim</c> 预览。</summary>
        public void StartAnimPreview(string targetId, AnimationRuntime runtime, string animJson, float time, bool playing, int layerIndex = DefaultPreviewLayer)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
            ArgumentNullException.ThrowIfNull(runtime);
            ArgumentException.ThrowIfNullOrWhiteSpace(animJson);
            if (!float.IsFinite(time))
                throw new InvalidDataException($"Invalid preview time: {time}.");

            // 先完成反序列化校验，再停止旧预览，避免损坏载荷中断已有会话。
            AnimationClip clip = JsonSerialization.FromJson<AnimationClip>(animJson);

            StopPreview();
            LastError = null;

            try
            {
                float duration = clip.Duration;
                WrapMode wrapMode = clip.WrapMode;
                float foldedTime = FoldAnimTime(time, duration, wrapMode);
                // 零时长单帧静态 Pose 需给予正长度采样窗口，避免 BlendEnvelope 因时长 <= 0 返回零权重。
                float sampleWindowDuration = duration > 0f ? duration : 1f;

                TimelineAnimationClip previewClip = new(clip)
                {
                    StartTime = 0f,
                    Duration = sampleWindowDuration,
                    WrapMode = wrapMode,
                };
                TimelineAnimationInput input = new([previewClip])
                {
                    Cursor = foldedTime,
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
                _animDuration = duration;
                _animWrapMode = wrapMode;
                _animRawTime = ResolveRawAnimTime(time, duration, wrapMode, foldedTime);
                _animState = layer.Play(input, fadeIn: 0f, duration: float.PositiveInfinity, wrapMode: WrapMode.Clamp, fadeOut: 0f, ease: EaseType.Linear, transition: TransitionMode.CrossFade);

                ActiveMode = ModeAnim;
                ActiveTargetId = targetId;
                CurrentTime = foldedTime;
                IsPlaying = duration > 0f && playing;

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
            float time, bool playing, Func<string, LiveLinkTargetResolution?> targetResolver)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(timelineJson);
            ArgumentNullException.ThrowIfNull(targetResolver);
            if (!float.IsFinite(time))
                throw new InvalidDataException($"Invalid preview time: {time}.");

            TimelineData data = JsonSerialization.FromJson<TimelineData>(timelineJson);
            TimelineCompiler compiler = new();
            Dictionary<string, LiveLinkTargetResolution> resolvedBySlot = new(StringComparer.Ordinal);
            HashSet<string> boundTargetIds = new(StringComparer.Ordinal);

            if (data.Slots is not null)
            {
                for (int i = 0; i < data.Slots.Count; i++)
                {
                    TimelineSlotData? slotData = data.Slots[i];
                    if (slotData is null || string.IsNullOrWhiteSpace(slotData.SlotId))
                        continue;

                    string targetId = slotData.SlotId;
                    if (slotTargetMap is not null && slotTargetMap.TryGetValue(slotData.SlotId, out string? mapped) && !string.IsNullOrWhiteSpace(mapped))
                        targetId = mapped;

                    LiveLinkTargetResolution? resolved = targetResolver(targetId);
                    if (resolved is null)
                        throw new InvalidDataException($"Cannot resolve target '{targetId}' for timeline slot '{slotData.SlotId}'.");

                    resolved.BindSlotToCompiler(compiler, slotData.SlotId);
                    resolvedBySlot[slotData.SlotId] = resolved;
                    boundTargetIds.Add(targetId);
                }
            }

            Dictionary<string, AnimationClip> inlineClipCache = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string>? normalizedInlineLookup = BuildNormalizedInlineLookup(inlineAnimJsons);

            compiler.SetAssetResolver<AnimationClip>(path => ResolvePreviewClip(path, normalizedInlineLookup, inlineClipCache));
            TimelineAsset asset = compiler.Compile(data);

            // 必须在绑定并捕获新时间轴初值之前停掉旧预览，确保初值快照干净。
            StopPreview();
            LastError = null;

            try
            {
                TimelineRuntime runtime = new(asset);
                _timelineRuntime = runtime;
                List<AnimationRuntime>? animRuntimes = null;

                foreach (KeyValuePair<string, LiveLinkTargetResolution> pair in resolvedBySlot)
                {
                    if (!runtime.TryBind(pair.Key, pair.Value.Target, out string? reason))
                        throw new InvalidDataException(reason ?? $"Failed to bind timeline slot '{pair.Key}'.");

                    if (pair.Value.Target is AnimationRuntime animRuntime)
                    {
                        animRuntimes ??= new List<AnimationRuntime>();
                        if (!animRuntimes.Contains(animRuntime))
                            animRuntimes.Add(animRuntime);
                        _timelineAnimRuntimes = animRuntimes;
                    }
                }

                _timelineTargetIds.Clear();
                foreach (string targetId in boundTargetIds)
                    _timelineTargetIds.Add(targetId);

                ActiveMode = ModeTimeline;
                ActiveTargetId = !string.IsNullOrWhiteSpace(data.Name) ? data.Name : string.Join(", ", resolvedBySlot.Keys);
                IsPlaying = playing;

                if (playing)
                    runtime.Play(time);
                else
                    runtime.EvaluateAt(time);

                CurrentTime = runtime.Time;
                EvaluateTimelineAnimRuntimes();
            }
            catch (Exception ex)
            {
                SafeStopPreview();
                LastError = $"Timeline preview failed: {ex.Message}";
                throw;
            }
        }

        /// <summary>热更新当前预览播放头时间与可选播放状态，无需重发载荷。</summary>
        public void SetPreviewTime(float time, bool? playing = null)
        {
            if (!IsPreviewing)
                throw new InvalidOperationException("No active LiveLink preview session.");
            if (!float.IsFinite(time))
                throw new InvalidDataException($"Invalid preview time: {time}.");

            try
            {
                if (playing.HasValue)
                    IsPlaying = ActiveMode == ModeAnim && _animDuration <= 0f ? false : playing.Value;

                if (ActiveMode == ModeAnim && _animInput is not null && _animRuntime is not null)
                {
                    float foldedTime = FoldAnimTime(time, _animDuration, _animWrapMode);
                    _animRawTime = ResolveRawAnimTime(time, _animDuration, _animWrapMode, foldedTime);
                    _animInput.Cursor = foldedTime;
                    CurrentTime = foldedTime;
                    _animRuntime.Evaluate();
                    return;
                }

                if (ActiveMode == ModeTimeline && _timelineRuntime is not null)
                {
                    if (IsPlaying)
                    {
                        _timelineRuntime.Play(time);
                    }
                    else
                    {
                        if (_timelineRuntime.State == TimelinePlayState.Playing)
                            _timelineRuntime.Pause();
                        _timelineRuntime.EvaluateAt(time);
                    }

                    CurrentTime = _timelineRuntime.Time;
                    EvaluateTimelineAnimRuntimes();
                }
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
                if (ActiveMode == ModeAnim && _animInput is not null && _animRuntime is not null)
                {
                    if (_animDuration <= 0f)
                    {
                        IsPlaying = false;
                        return;
                    }

                    _animRawTime += deltaSeconds;
                    float foldedTime = FoldAnimTime(_animRawTime, _animDuration, _animWrapMode);
                    _animInput.Cursor = foldedTime;
                    CurrentTime = foldedTime;
                    if (_animWrapMode == WrapMode.Clamp && _animRawTime >= _animDuration)
                    {
                        _animRawTime = _animDuration;
                        IsPlaying = false;
                    }

                    _animRuntime.Evaluate();
                    return;
                }

                if (ActiveMode == ModeTimeline && _timelineRuntime is not null)
                {
                    _timelineRuntime.Tick(deltaSeconds);
                    CurrentTime = _timelineRuntime.Time;
                    if (_timelineRuntime.State == TimelinePlayState.Completed)
                        IsPlaying = false;

                    EvaluateTimelineAnimRuntimes();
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
                    List<AnimationRuntime>? animRuntimes = _timelineAnimRuntimes;
                    _timelineRuntime = null;
                    _timelineAnimRuntimes = null;
                    _timelineTargetIds.Clear();

                    timeline.Stop(restoreInitial: true);
                    if (animRuntimes is not null)
                    {
                        for (int i = 0; i < animRuntimes.Count; i++)
                        {
                            animRuntimes[i].Mixer.Update(0f);
                            animRuntimes[i].Evaluate();
                        }
                    }
                }
            }
            finally
            {
                _timelineTargetIds.Clear();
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

        private void EvaluateTimelineAnimRuntimes()
        {
            if (_timelineAnimRuntimes is null)
                return;

            for (int i = 0; i < _timelineAnimRuntimes.Count; i++)
                _timelineAnimRuntimes[i].Evaluate();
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
