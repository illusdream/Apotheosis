#if DEBUG
#nullable enable

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.PostProcess;

namespace Apotheosis.DebugTool.LiveLink
{
    /// <summary>面向外部编辑器的 NamedPipe 实时联动服务端，负责后台收发与主线程安全排水执行。</summary>
    public sealed class LiveLinkServer : IDisposable
    {
        private const int MaxRequestsPerFrame = 64;
        private const string SpeedErrorMessage = "Property 'speed' must be a finite positive number.";
        private const string LoopRangeErrorMessage = "Properties 'loopStart' and 'loopEnd' must both be finite numbers with 0 <= loopStart < loopEnd.";

        private readonly object _lifecycleLock = new();
        private readonly ConcurrentQueue<QueueItem> _pendingQueue = new();
        private readonly List<LiveLinkTargetEntry> _targetScratch = new();

        private CancellationTokenSource? _cts;
        private Task? _serverLoopTask;
        private bool _isRunning;
        private bool _isConnected;
        private bool _isSealed;
        private long _handledRequestCount;
        private string? _lastError;
        private int _worldUnloadPending;
        private int _worldEpoch;
        private int _serverEpoch;

        /// <summary>监听的命名管道名称。</summary>
        public string PipeName { get; }

        /// <summary>服务端后台监听循环是否正在运行。</summary>
        public bool IsRunning => Volatile.Read(ref _isRunning);

        /// <summary>当前是否有客户端保持连接。</summary>
        public bool IsConnected => Volatile.Read(ref _isConnected);

        /// <summary>累计已在主线程处理的请求数。</summary>
        public long HandledRequestCount => Interlocked.Read(ref _handledRequestCount);

        /// <summary>最近一次管道或协议错误摘要。</summary>
        public string? LastError => Volatile.Read(ref _lastError);

        /// <summary>属性首写基线快照管理器。</summary>
        public BindableBaselineSnapshot Snapshot { get; } = new();

        /// <summary>实时动画与时间轴预览控制器。</summary>
        public LiveLinkPreviewController Preview { get; } = new();

        /// <summary>使用指定管道名称创建 Live Link 服务端实例。</summary>
        public LiveLinkServer(string pipeName = LiveLinkProtocol.DefaultPipeName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
            PipeName = pipeName;
        }

        /// <summary>启动后台命名管道监听循环。</summary>
        public void Start()
        {
            lock (_lifecycleLock)
            {
                if (_isRunning || Volatile.Read(ref _isSealed))
                    return;

                int serverEpoch = Interlocked.Increment(ref _serverEpoch);
                DrainAndCancelPendingQueue();
                _cts = new CancellationTokenSource();
                Volatile.Write(ref _isRunning, true);
                Volatile.Write(ref _lastError, null);
                CancellationToken token = _cts.Token;
                _serverLoopTask = Task.Run(() => RunServerLoopAsync(token, serverEpoch), token);
            }
        }

        /// <summary>停止后台监听循环并取消全部在途请求，确保退出游戏或热重载不阻塞。</summary>
        public void Stop()
        {
            Task? loopTask;
            lock (_lifecycleLock)
            {
                Interlocked.Increment(ref _serverEpoch);
                Volatile.Write(ref _isRunning, false);
                Volatile.Write(ref _isConnected, false);

                if (_cts is not null)
                {
                    try { _cts.Cancel(); }
                    catch { /* 忽略取消异常 */ }
                    _cts.Dispose();
                    _cts = null;
                }

                loopTask = _serverLoopTask;
                _serverLoopTask = null;
            }

            DrainAndCancelPendingQueue();

            if (loopTask is not null)
            {
                try { loopTask.Wait(TimeSpan.FromSeconds(2)); }
                catch { /* 忽略后台循环退出时的取消异常 */ }
            }

            // 后台循环退出收尾阶段可能投递断连清理项，等待结束后再清空一次残留队列。
            DrainAndCancelPendingQueue();
        }

        /// <summary>重启命名管道监听循环。</summary>
        public void Restart()
        {
            if (Volatile.Read(ref _isSealed))
                return;

            Stop();
            Start();
        }

        /// <summary>卸载期间封锁服务端并立即停止监听，防止主线程或面板重入。</summary>
        internal void SealAndStop()
        {
            lock (_lifecycleLock)
                Volatile.Write(ref _isSealed, true);

            Stop();
        }

        /// <summary>解除卸载封锁，允许重新初始化时启动监听。</summary>
        internal void Unseal()
        {
            lock (_lifecycleLock)
                Volatile.Write(ref _isSealed, false);
        }

        /// <summary>线程安全地通知服务端世界即将卸载，实际清理延后至主线程执行。</summary>
        public void NotifyWorldUnload()
        {
            Interlocked.Increment(ref _worldEpoch);
            Interlocked.Exchange(ref _worldUnloadPending, 1);
        }

        /// <summary>在游戏主线程停止活跃预览并还原全部属性基线；切离世界时可丢弃已重置的后处理旧快照。</summary>
        public void CleanupSessionOnMainThread(bool discardPostProcessSnapshots = false)
        {
            // 必须先停止预览释放动画驱动，再还原属性基线，防止停预览求值把旧基值覆写回刚还原的属性。
            try
            {
                Preview.StopPreview();
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _lastError, $"StopPreview cleanup failed: {ex.Message}");
            }

            if (discardPostProcessSnapshots)
                DiscardPostProcessSnapshots();

            try
            {
                RestoreAllAndSyncPostProcess();
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _lastError, $"Snapshot restore failed: {ex.Message}");
            }
        }

        /// <summary>在游戏主线程先停止活跃预览再还原全部已覆写属性并同步后处理动画基值。</summary>
        public int RestoreAllPropertiesOnMainThread()
        {
            if (Preview.IsPreviewing)
                Preview.StopPreview();

            return RestoreAllAndSyncPostProcess();
        }

        /// <summary>在游戏主线程每帧排空队列请求、执行断连/退世界清理并推进活跃预览。</summary>
        public void PumpMainThread(float deltaSeconds)
        {
            if (Volatile.Read(ref _isSealed))
                return;

            if (Interlocked.Exchange(ref _worldUnloadPending, 0) != 0)
                CleanupSessionOnMainThread(discardPostProcessSnapshots: true);

            int processed = 0;
            while (processed < MaxRequestsPerFrame && _pendingQueue.TryDequeue(out QueueItem? item))
            {
                int currentServerEpoch = Volatile.Read(ref _serverEpoch);
                int currentWorldEpoch = Volatile.Read(ref _worldEpoch);

                if (item.IsDisconnectCleanup)
                {
                    if (item.ServerEpoch == currentServerEpoch && item.WorldEpoch == currentWorldEpoch)
                        CleanupSessionOnMainThread();
                    continue;
                }

                if (item.ServerEpoch != currentServerEpoch)
                {
                    item.Response!.TrySetCanceled();
                    continue;
                }

                if (item.WorldEpoch != currentWorldEpoch)
                {
                    item.Response!.TrySetResult(BuildErrorResponse(TryReadRequestId(item.Payload!), "Request discarded because the world unloaded."));
                    continue;
                }

                byte[] responsePayload = ExecuteRequestOnMainThread(item.Payload!);
                Interlocked.Increment(ref _handledRequestCount);
                item.Response!.TrySetResult(responsePayload);
                processed++;
            }

            bool wasPreviewing = Preview.IsPreviewing;
            Preview.Tick(deltaSeconds);
            if (wasPreviewing && !Preview.IsPreviewing && Preview.LastError is string previewError)
                Volatile.Write(ref _lastError, previewError);
        }

        /// <inheritdoc/>
        public void Dispose() => Stop();

        private void DrainAndCancelPendingQueue()
        {
            while (_pendingQueue.TryDequeue(out QueueItem? item))
                item.Response?.TrySetCanceled();
        }

        private async Task RunServerLoopAsync(CancellationToken ct, int serverEpoch)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using NamedPipeServerStream pipe = new(
                        PipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    Volatile.Write(ref _isConnected, true);
                    Volatile.Write(ref _lastError, null);

                    try
                    {
                        await HandleClientLoopAsync(pipe, ct, serverEpoch).ConfigureAwait(false);
                    }
                    finally
                    {
                        // 断连清理投递至同一 FIFO 队列，确保严格在旧连接请求之后、新连接请求之前执行。
                        if (!ct.IsCancellationRequested && Volatile.Read(ref _serverEpoch) == serverEpoch)
                            _pendingQueue.Enqueue(QueueItem.CreateDisconnectCleanup(Volatile.Read(ref _worldEpoch), serverEpoch));

                        Volatile.Write(ref _isConnected, false);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Volatile.Write(ref _lastError, ex.Message);
                    try
                    {
                        await Task.Delay(250, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }

            Volatile.Write(ref _isConnected, false);
            if (Volatile.Read(ref _serverEpoch) == serverEpoch)
                Volatile.Write(ref _isRunning, false);
        }

        private async Task HandleClientLoopAsync(NamedPipeServerStream pipe, CancellationToken ct, int serverEpoch)
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                byte[]? requestBytes;
                try
                {
                    requestBytes = await LiveLinkProtocol.ReadFrameAsync(pipe, ct).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    break;
                }
                catch (InvalidDataException ex)
                {
                    Volatile.Write(ref _lastError, ex.Message);
                    break;
                }

                if (requestBytes is null)
                    break;

                int worldEpoch = Volatile.Read(ref _worldEpoch);
                QueueItem pending = QueueItem.CreateRequest(requestBytes, worldEpoch, serverEpoch);
                _pendingQueue.Enqueue(pending);

                if (ct.IsCancellationRequested || Volatile.Read(ref _serverEpoch) != serverEpoch)
                {
                    pending.Response!.TrySetCanceled();
                    break;
                }

                byte[] responseBytes;
                try
                {
                    responseBytes = await pending.Response!.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                try
                {
                    await LiveLinkProtocol.WriteFrameAsync(pipe, responseBytes, ct).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    break;
                }
            }
        }

        private byte[] ExecuteRequestOnMainThread(byte[] requestBytes)
        {
            string? idRawJson = null;

            try
            {
                using JsonDocument document = JsonDocument.Parse(requestBytes);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return BuildErrorResponse(null, "Request root must be a JSON object.");

                if (root.TryGetProperty("id", out JsonElement idElement))
                    idRawJson = idElement.GetRawText();

                if (!root.TryGetProperty("cmd", out JsonElement cmdElement) || cmdElement.ValueKind != JsonValueKind.String)
                    return BuildErrorResponse(idRawJson, "Missing string 'cmd' property.");

                string cmd = cmdElement.GetString() ?? string.Empty;
                return DispatchCommand(cmd, root, idRawJson);
            }
            catch (Exception ex)
            {
                return BuildErrorResponse(idRawJson, ex.Message);
            }
        }

        private byte[] DispatchCommand(string cmd, JsonElement root, string? idRawJson)
        {
            switch (cmd)
            {
                case "hello":
                    return BuildOkResponse(idRawJson, writer =>
                    {
                        writer.WriteString("pipeName", PipeName);
                        writer.WriteBoolean("inWorld", LiveLinkTargets.IsInWorld());
                        writer.WriteString("worldName", LiveLinkTargets.GetWorldName());
                    });

                case "ping":
                    return BuildOkResponse(idRawJson, static writer => writer.WriteBoolean("pong", true));

                case "list_schema":
                    return BuildOkResponse(idRawJson, static writer =>
                    {
                        writer.WritePropertyName("schemas");
                        LiveLinkPropertyBridge.WriteSchema(writer);
                    });

                case "list_targets":
                    LiveLinkTargets.FillSnapshot(_targetScratch);
                    return BuildOkResponse(idRawJson, writer =>
                    {
                        writer.WritePropertyName("targets");
                        writer.WriteStartArray();
                        for (int i = 0; i < _targetScratch.Count; i++)
                        {
                            LiveLinkTargetEntry entry = _targetScratch[i];
                            writer.WriteStartObject();
                            writer.WriteString("id", entry.Id);
                            writer.WriteString("displayName", entry.DisplayName);
                            writer.WriteString("type", entry.TypeName);
                            writer.WriteString("kind", entry.Kind);
                            writer.WriteEndObject();
                        }

                        writer.WriteEndArray();
                    });

                case "read_props":
                    return HandleReadProps(root, idRawJson);

                case "write_props":
                    return HandleWriteProps(root, idRawJson);

                case "restore_props":
                    return HandleRestoreProps(root, idRawJson);

                case "preview_anim":
                    return HandlePreviewAnim(root, idRawJson);

                case "preview_timeline":
                    return HandlePreviewTimeline(root, idRawJson);

                case "set_preview_time":
                    return HandleSetPreviewTime(root, idRawJson);

                case "stop_preview":
                    Preview.StopPreview();
                    return BuildOkResponse(idRawJson, writer => writer.WriteString("mode", Preview.ActiveMode));

                default:
                    return BuildErrorResponse(idRawJson, $"Unknown command '{cmd}'.");
            }
        }

        private byte[] HandleReadProps(JsonElement root, string? idRawJson)
        {
            if (!TryGetRequiredString(root, "target", out string targetId, out string? error))
                return BuildErrorResponse(idRawJson, error!);

            if (!LiveLinkTargets.TryResolve(targetId, out LiveLinkTargetResolution? resolved))
                return BuildErrorResponse(idRawJson, $"Target '{targetId}' not found.");

            HashSet<string>? filterIds = null;
            if (root.TryGetProperty("properties", out JsonElement filterElem) && filterElem.ValueKind != JsonValueKind.Null)
            {
                if (filterElem.ValueKind != JsonValueKind.Array)
                    return BuildErrorResponse(idRawJson, "Property 'properties' must be a JSON string array.");

                filterIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonElement item in filterElem.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is string propId)
                        filterIds.Add(propId);
                }
            }

            return BuildOkResponse(idRawJson, writer =>
            {
                writer.WriteString("target", targetId);
                writer.WritePropertyName("values");
                LiveLinkPropertyBridge.WriteProperties(writer, resolved.Target, filterIds);
            });
        }

        private byte[] HandleWriteProps(JsonElement root, string? idRawJson)
        {
            if (!TryGetRequiredString(root, "target", out string targetId, out string? error))
                return BuildErrorResponse(idRawJson, error!);

            if (!LiveLinkTargets.TryResolve(targetId, out LiveLinkTargetResolution? resolved))
                return BuildErrorResponse(idRawJson, $"Target '{targetId}' not found.");

            if (!root.TryGetProperty("values", out JsonElement valuesElem) || valuesElem.ValueKind != JsonValueKind.Object)
                return BuildErrorResponse(idRawJson, "Missing object 'values' property.");

            // 若当前预览正在驱动同一目标或其对应后处理动画运行时，先停止预览归位至真初始态，再捕获基线并写入。
            if (IsPreviewDrivingOrAliased(targetId))
                Preview.StopPreview();

            LiveLinkPropertyBridge.ApplyProperties(targetId, resolved.Target, valuesElem, Snapshot, out int applied, out List<string>? errors);
            if (applied > 0)
                SyncPostProcessAnimationBaseValues(targetId);

            return BuildOkResponse(idRawJson, writer =>
            {
                writer.WriteString("target", targetId);
                writer.WriteNumber("applied", applied);
                writer.WritePropertyName("errors");
                writer.WriteStartArray();
                if (errors is not null)
                {
                    for (int i = 0; i < errors.Count; i++)
                        writer.WriteStringValue(errors[i]);
                }

                writer.WriteEndArray();
            });
        }

        private byte[] HandleRestoreProps(JsonElement root, string? idRawJson)
        {
            int restored;
            if (!root.TryGetProperty("target", out JsonElement targetElem) || targetElem.ValueKind == JsonValueKind.Null)
            {
                restored = RestoreAllPropertiesOnMainThread();
            }
            else if (targetElem.ValueKind == JsonValueKind.String)
            {
                string? targetId = targetElem.GetString();
                if (string.IsNullOrWhiteSpace(targetId))
                    return BuildErrorResponse(idRawJson, "Property 'target' must be a non-empty string or null.");

                if (IsPreviewDrivingOrAliased(targetId))
                    Preview.StopPreview();

                restored = Snapshot.RestoreTarget(targetId);
                if (restored > 0)
                    SyncPostProcessAnimationBaseValues(targetId);
            }
            else
            {
                return BuildErrorResponse(idRawJson, "Property 'target' must be a non-empty string or null.");
            }

            return BuildOkResponse(idRawJson, writer => writer.WriteNumber("restored", restored));
        }

        private byte[] HandlePreviewAnim(JsonElement root, string? idRawJson)
        {
            if (!TryGetRequiredString(root, "target", out string targetId, out string? error))
                return BuildErrorResponse(idRawJson, error!);

            if (!LiveLinkTargets.TryResolve(targetId, out LiveLinkTargetResolution? resolved))
                return BuildErrorResponse(idRawJson, $"Target '{targetId}' not found.");

            if (resolved.Target is not AnimationRuntime animRuntime)
                return BuildErrorResponse(idRawJson, $"Target '{targetId}' is not an AnimationRuntime.");

            if (!TryExtractJsonPayload(root, "anim", out string animJson, out error))
                return BuildErrorResponse(idRawJson, error!);

            float time = ReadOptionalFloat(root, "time", 0f);
            bool playing = ReadOptionalBool(root, "playing", false);
            int layer = ReadOptionalInt(root, "layer", LiveLinkPreviewController.DefaultPreviewLayer);
            if (!TryReadOptionalSpeed(root, out float? speed, out error))
                return BuildErrorResponse(idRawJson, error!);
            if (!TryReadOptionalLoopRange(root, out bool? loopRangeEnabled, out float loopStart, out float loopEnd, out error))
                return BuildErrorResponse(idRawJson, error!);

            float? effectiveLoopStart = loopRangeEnabled == true ? loopStart : null;
            float? effectiveLoopEnd = loopRangeEnabled == true ? loopEnd : null;
            Preview.StartAnimPreview(targetId, animRuntime, animJson, time, playing, layer, speed ?? 1f, effectiveLoopStart, effectiveLoopEnd);
            return BuildPreviewStateResponse(idRawJson);
        }

        private byte[] HandlePreviewTimeline(JsonElement root, string? idRawJson)
        {
            if (!TryExtractJsonPayload(root, "timeline", out string timelineJson, out string? error))
                return BuildErrorResponse(idRawJson, error!);

            Dictionary<string, string>? slotMap = null;
            if (root.TryGetProperty("slots", out JsonElement slotsElem) && slotsElem.ValueKind != JsonValueKind.Null)
            {
                if (slotsElem.ValueKind != JsonValueKind.Object)
                    return BuildErrorResponse(idRawJson, "Property 'slots' must be a JSON object.");

                slotMap = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (JsonProperty pair in slotsElem.EnumerateObject())
                {
                    if (pair.Value.ValueKind == JsonValueKind.String && pair.Value.GetString() is string targetId)
                        slotMap[pair.Name] = targetId;
                }
            }

            Dictionary<string, string>? inlineClips = null;
            if (root.TryGetProperty("clips", out JsonElement clipsElem) && clipsElem.ValueKind != JsonValueKind.Null)
            {
                if (clipsElem.ValueKind != JsonValueKind.Object)
                    return BuildErrorResponse(idRawJson, "Property 'clips' must be a JSON object.");

                inlineClips = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (JsonProperty pair in clipsElem.EnumerateObject())
                {
                    if (pair.Value.ValueKind == JsonValueKind.String && pair.Value.GetString() is string clipStr)
                        inlineClips[pair.Name] = clipStr;
                    else if (pair.Value.ValueKind == JsonValueKind.Object)
                        inlineClips[pair.Name] = pair.Value.GetRawText();
                    else
                        return BuildErrorResponse(idRawJson, $"Inline clip '{pair.Name}' must be a JSON string or object.");
                }
            }

            float time = ReadOptionalFloat(root, "time", 0f);
            bool playing = ReadOptionalBool(root, "playing", false);
            if (!TryReadOptionalSpeed(root, out float? speed, out error))
                return BuildErrorResponse(idRawJson, error!);
            if (!TryReadOptionalLoopRange(root, out bool? loopRangeEnabled, out float loopStart, out float loopEnd, out error))
                return BuildErrorResponse(idRawJson, error!);

            float? effectiveLoopStart = loopRangeEnabled == true ? loopStart : null;
            float? effectiveLoopEnd = loopRangeEnabled == true ? loopEnd : null;
            Preview.StartTimelinePreview(timelineJson, slotMap, inlineClips, time, playing, LiveLinkTargets.Resolve, speed ?? 1f, effectiveLoopStart, effectiveLoopEnd);
            return BuildPreviewStateResponse(idRawJson);
        }

        private byte[] HandleSetPreviewTime(JsonElement root, string? idRawJson)
        {
            if (!root.TryGetProperty("time", out JsonElement timeElem) || timeElem.ValueKind != JsonValueKind.Number || !timeElem.TryGetSingle(out float time))
                return BuildErrorResponse(idRawJson, "Missing numeric 'time' property.");

            bool? playing = null;
            if (root.TryGetProperty("playing", out JsonElement playingElem) && playingElem.ValueKind != JsonValueKind.Null)
            {
                if (playingElem.ValueKind != JsonValueKind.True && playingElem.ValueKind != JsonValueKind.False)
                    return BuildErrorResponse(idRawJson, "Property 'playing' must be a boolean.");
                playing = playingElem.GetBoolean();
            }

            if (!TryReadOptionalSpeed(root, out float? speed, out string? error))
                return BuildErrorResponse(idRawJson, error!);
            if (!TryReadOptionalLoopRange(root, out bool? loopRangeEnabled, out float loopStart, out float loopEnd, out error))
                return BuildErrorResponse(idRawJson, error!);

            float? fromTime = null;
            if (root.TryGetProperty("fromTime", out JsonElement fromTimeElem) && fromTimeElem.ValueKind != JsonValueKind.Null)
            {
                if (fromTimeElem.ValueKind != JsonValueKind.Number || !fromTimeElem.TryGetSingle(out float parsedFromTime) || !float.IsFinite(parsedFromTime))
                    return BuildErrorResponse(idRawJson, "Property 'fromTime' must be a finite number.");
                fromTime = parsedFromTime;
            }

            bool fireEvents = ReadOptionalBool(root, "fireEvents", false);
            Preview.SetPreviewTime(time, playing, speed, loopRangeEnabled, loopStart, loopEnd, fireEvents, fromTime);
            return BuildPreviewStateResponse(idRawJson);
        }

        private void DiscardPostProcessSnapshots()
        {
            // RenderManager.OnWorldUnload 已将后处理重置为默认态，退世界时丢弃旧快照避免写回陈旧调试值。
            Snapshot.DiscardTarget(LiveLinkTargets.PostProcessBloomId);
            Snapshot.DiscardTarget(LiveLinkTargets.PostProcessDistortionId);
            Snapshot.DiscardTarget(LiveLinkTargets.PostProcessColorAdjustmentsId);
            Snapshot.DiscardTarget(LiveLinkTargets.PostProcessSplitToningId);
        }

        private int RestoreAllAndSyncPostProcess()
        {
            bool hadBloom = Snapshot.HasTarget(LiveLinkTargets.PostProcessBloomId);
            bool hadDistortion = Snapshot.HasTarget(LiveLinkTargets.PostProcessDistortionId);
            bool hadColorAdjustments = Snapshot.HasTarget(LiveLinkTargets.PostProcessColorAdjustmentsId);
            bool hadSplitToning = Snapshot.HasTarget(LiveLinkTargets.PostProcessSplitToningId);

            int restored = Snapshot.RestoreAll();
            if (hadBloom)
                SyncPostProcessAnimationBaseValues(LiveLinkTargets.PostProcessBloomId);
            if (hadDistortion)
                SyncPostProcessAnimationBaseValues(LiveLinkTargets.PostProcessDistortionId);
            if (hadColorAdjustments)
                SyncPostProcessAnimationBaseValues(LiveLinkTargets.PostProcessColorAdjustmentsId);
            if (hadSplitToning)
                SyncPostProcessAnimationBaseValues(LiveLinkTargets.PostProcessSplitToningId);
            return restored;
        }

        private static void SyncPostProcessAnimationBaseValues(string targetId)
        {
            PostProcessModule pp = RenderManager.PostProcess;
            switch (targetId)
            {
                case LiveLinkTargets.PostProcessBloomId:
                    if (pp.BloomAnimation.TryGetBinder(pp.Bloom, out AnimationBinder<BloomSettings>? bloomBinder))
                        bloomBinder.CaptureBaseValues();
                    break;
                case LiveLinkTargets.PostProcessDistortionId:
                    if (pp.DistortionAnimation.TryGetBinder(pp.Distortion, out AnimationBinder<DistortionSettings>? distortionBinder))
                        distortionBinder.CaptureBaseValues();
                    break;
                case LiveLinkTargets.PostProcessColorAdjustmentsId:
                    if (pp.ColorAdjustmentsAnimation.TryGetBinder(pp.ColorAdjustments, out AnimationBinder<ColorAdjustmentsSettings>? colorBinder))
                        colorBinder.CaptureBaseValues();
                    break;
                case LiveLinkTargets.PostProcessSplitToningId:
                    if (pp.SplitToningAnimation.TryGetBinder(pp.SplitToning, out AnimationBinder<SplitToningSettings>? splitBinder))
                        splitBinder.CaptureBaseValues();
                    break;
            }
        }

        private bool IsPreviewDrivingOrAliased(string targetId)
        {
            if (Preview.IsDrivingTarget(targetId))
                return true;
            if (LiveLinkTargets.TryGetPostProcessAnimTargetId(targetId, out string? animTargetId) && Preview.IsDrivingTarget(animTargetId))
                return true;

            return LiveLinkTargets.TryGetTimelineInputTargetId(targetId, out string? inputTargetId) && Preview.IsDrivingTarget(inputTargetId);
        }

        private byte[] BuildPreviewStateResponse(string? idRawJson)
        {
            return BuildOkResponse(idRawJson, writer =>
            {
                writer.WriteString("mode", Preview.ActiveMode);
                if (Preview.ActiveTargetId is not null)
                    writer.WriteString("target", Preview.ActiveTargetId);
                writer.WriteNumber("time", Preview.CurrentTime);
                writer.WriteBoolean("playing", Preview.IsPlaying);
                writer.WriteNumber("speed", Preview.Speed);
                if (Preview.HasLoopRange)
                {
                    writer.WriteNumber("loopStart", Preview.LoopStart);
                    writer.WriteNumber("loopEnd", Preview.LoopEnd);
                }
            });
        }

        private static bool TryGetRequiredString(JsonElement root, string propertyName, out string value, out string? error)
        {
            if (root.TryGetProperty(propertyName, out JsonElement elem) && elem.ValueKind == JsonValueKind.String)
            {
                string? text = elem.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    value = text;
                    error = null;
                    return true;
                }
            }

            value = string.Empty;
            error = $"Missing non-empty string '{propertyName}' property.";
            return false;
        }

        private static bool TryExtractJsonPayload(JsonElement root, string propertyName, out string json, out string? error)
        {
            if (root.TryGetProperty(propertyName, out JsonElement elem))
            {
                if (elem.ValueKind == JsonValueKind.String && elem.GetString() is string text && !string.IsNullOrWhiteSpace(text))
                {
                    json = text;
                    error = null;
                    return true;
                }

                if (elem.ValueKind == JsonValueKind.Object)
                {
                    json = elem.GetRawText();
                    error = null;
                    return true;
                }
            }

            json = string.Empty;
            error = $"Missing JSON string or object '{propertyName}' property.";
            return false;
        }

        private static float ReadOptionalFloat(JsonElement root, string propertyName, float defaultValue)
        {
            if (!root.TryGetProperty(propertyName, out JsonElement elem) || elem.ValueKind == JsonValueKind.Null)
                return defaultValue;
            if (elem.ValueKind != JsonValueKind.Number || !elem.TryGetSingle(out float value) || !float.IsFinite(value))
                throw new InvalidDataException($"Property '{propertyName}' must be a finite number.");
            return value;
        }

        private static bool ReadOptionalBool(JsonElement root, string propertyName, bool defaultValue)
        {
            if (!root.TryGetProperty(propertyName, out JsonElement elem) || elem.ValueKind == JsonValueKind.Null)
                return defaultValue;
            if (elem.ValueKind != JsonValueKind.True && elem.ValueKind != JsonValueKind.False)
                throw new InvalidDataException($"Property '{propertyName}' must be a boolean.");
            return elem.GetBoolean();
        }

        private static int ReadOptionalInt(JsonElement root, string propertyName, int defaultValue)
        {
            if (!root.TryGetProperty(propertyName, out JsonElement elem) || elem.ValueKind == JsonValueKind.Null)
                return defaultValue;
            if (elem.ValueKind != JsonValueKind.Number || !elem.TryGetInt32(out int value))
                throw new InvalidDataException($"Property '{propertyName}' must be an integer.");
            return value;
        }

        private static bool TryReadOptionalSpeed(JsonElement root, out float? speed, out string? error)
        {
            speed = null;
            error = null;
            if (!root.TryGetProperty("speed", out JsonElement elem) || elem.ValueKind == JsonValueKind.Null)
                return true;

            if (elem.ValueKind != JsonValueKind.Number || !elem.TryGetSingle(out float value) || !float.IsFinite(value) || value <= 0f)
            {
                error = SpeedErrorMessage;
                return false;
            }

            speed = value;
            return true;
        }

        private static bool TryReadOptionalLoopRange(JsonElement root, out bool? loopRangeEnabled, out float loopStart, out float loopEnd, out string? error)
        {
            loopRangeEnabled = null;
            loopStart = 0f;
            loopEnd = 0f;
            error = null;

            bool hasStart = root.TryGetProperty("loopStart", out JsonElement startElem);
            bool hasEnd = root.TryGetProperty("loopEnd", out JsonElement endElem);
            if (!hasStart && !hasEnd)
                return true;

            if (!hasStart || !hasEnd)
            {
                error = LoopRangeErrorMessage;
                return false;
            }

            if (startElem.ValueKind == JsonValueKind.Null && endElem.ValueKind == JsonValueKind.Null)
            {
                loopRangeEnabled = false;
                return true;
            }

            if (startElem.ValueKind != JsonValueKind.Number || endElem.ValueKind != JsonValueKind.Number
                || !startElem.TryGetSingle(out float start) || !endElem.TryGetSingle(out float end)
                || !float.IsFinite(start) || !float.IsFinite(end)
                || start < 0f || end <= start)
            {
                error = LoopRangeErrorMessage;
                return false;
            }

            loopRangeEnabled = true;
            loopStart = start == 0f ? 0f : start;
            loopEnd = end;
            return true;
        }

        private static byte[] BuildOkResponse(string? idRawJson, Action<Utf8JsonWriter> writeBody)
        {
            ArrayBufferWriter<byte> buffer = new();
            using (Utf8JsonWriter writer = new(buffer, JsonPrimitives.CreateWriterOptions(indented: false)))
            {
                writer.WriteStartObject();
                WriteIdField(writer, idRawJson);
                writer.WriteBoolean("ok", true);
                writeBody(writer);
                writer.WriteEndObject();
            }

            return buffer.WrittenSpan.ToArray();
        }

        private static byte[] BuildErrorResponse(string? idRawJson, string errorMessage)
        {
            ArrayBufferWriter<byte> buffer = new();
            using (Utf8JsonWriter writer = new(buffer, JsonPrimitives.CreateWriterOptions(indented: false)))
            {
                writer.WriteStartObject();
                WriteIdField(writer, idRawJson);
                writer.WriteBoolean("ok", false);
                writer.WriteString("error", errorMessage);
                writer.WriteEndObject();
            }

            return buffer.WrittenSpan.ToArray();
        }

        private static void WriteIdField(Utf8JsonWriter writer, string? idRawJson)
        {
            if (string.IsNullOrEmpty(idRawJson))
                return;

            writer.WritePropertyName("id");
            writer.WriteRawValue(idRawJson);
        }

        private static string? TryReadRequestId(byte[] requestBytes)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(requestBytes);
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("id", out JsonElement idElement))
                    return idElement.GetRawText();
            }
            catch
            {
                // 忽略损坏请求体的 id 解析失败
            }

            return null;
        }

        private sealed class QueueItem
        {
            public bool IsDisconnectCleanup { get; }
            public byte[]? Payload { get; }
            public TaskCompletionSource<byte[]>? Response { get; }
            public int WorldEpoch { get; }
            public int ServerEpoch { get; }

            private QueueItem(bool isDisconnectCleanup, byte[]? payload, TaskCompletionSource<byte[]>? response, int worldEpoch, int serverEpoch)
            {
                IsDisconnectCleanup = isDisconnectCleanup;
                Payload = payload;
                Response = response;
                WorldEpoch = worldEpoch;
                ServerEpoch = serverEpoch;
            }

            public static QueueItem CreateRequest(byte[] payload, int worldEpoch, int serverEpoch)
                => new(false, payload, new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously), worldEpoch, serverEpoch);

            public static QueueItem CreateDisconnectCleanup(int worldEpoch, int serverEpoch)
                => new(true, null, null, worldEpoch, serverEpoch);
        }
    }
}
#endif
