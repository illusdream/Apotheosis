using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Apotheosis.Runtime.Foundation.Serialization;

namespace ApotheosisEditor.Backend;

/// <summary>Live Link 命名管道连接状态。</summary>
public enum LiveLinkConnectionState : byte
{
    /// <summary>未连接。</summary>
    Disconnected = 0,
    /// <summary>正在建立连接。</summary>
    Connecting = 1,
    /// <summary>已连接并可收发命令。</summary>
    Connected = 2,
}

/// <summary>推送给前端的 Live Link 状态快照。</summary>
public sealed record LiveLinkStateSnapshot(string State, JsonElement? Hello, JsonElement Schemas, JsonElement Targets, string? LastError);

/// <summary>表示游戏侧 Live Link 服务端返回的业务级错误（不断开底层管道）。</summary>
public sealed class LiveLinkBusinessException(string message) : Exception(message);

/// <summary>负责与游戏内 Live Link 服务端通信的命名管道桥接器（单在途串行问答与低频世界状态探测）。</summary>
public sealed class LiveLinkBridge : IDisposable
{
    /// <summary>默认命名管道名称。</summary>
    public const string DefaultPipeName = "Apotheosis.LiveLink";
    /// <summary>单帧最大允许字节数（4 MB）。</summary>
    public const int MaxFrameBytes = 4 * 1024 * 1024;
    private static readonly JsonElement EmptyArray = JsonDocument.Parse("[]").RootElement.Clone();

    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly object _stateLock = new();
    private readonly int _connectTimeoutMs, _requestTimeoutMs, _probeIntervalMs;
    private NamedPipeClientStream? _pipe;
    private CancellationTokenSource? _sessionCts;
    private long _nextRequestId;
    private int _disposed;
    private LiveLinkConnectionState _state = LiveLinkConnectionState.Disconnected;
    private JsonElement? _hello;
    private JsonElement _schemas = EmptyArray, _targets = EmptyArray;
    private string? _lastError;

    /// <summary>连接的命名管道名称。</summary>
    public string PipeName { get; private set; }
    /// <summary>连接状态、世界信息、Schema 或目标列表变化时触发。</summary>
    public event Action<LiveLinkStateSnapshot>? StateChanged;

    /// <summary>创建指定管道名的 Live Link 桥接器。</summary>
    public LiveLinkBridge(string pipeName = DefaultPipeName, int probeIntervalMs = 1500, int requestTimeoutMs = 3000, int connectTimeoutMs = 1500)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        PipeName = pipeName;
        _probeIntervalMs = Math.Max(50, probeIntervalMs);
        _requestTimeoutMs = Math.Max(100, requestTimeoutMs);
        _connectTimeoutMs = Math.Max(100, connectTimeoutMs);
    }

    /// <summary>获取当前 Live Link 状态快照。</summary>
    public LiveLinkStateSnapshot GetState() { lock (_stateLock) return SnapshotLocked(); }

    /// <summary>建立命名管道连接、拉取初始状态并启动低频世界探测。</summary>
    public async Task<LiveLinkStateSnapshot> ConnectAsync(string? pipeName = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        CancelSession();
        SetState(LiveLinkConnectionState.Connecting, null, EmptyArray, EmptyArray, null, clearCached: true);

        CancellationTokenSource sessionCts = new();
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            DisposePipe();
            string targetPipe = !string.IsNullOrWhiteSpace(pipeName) ? pipeName.Trim() : PipeName;
            PipeName = targetPipe;
            NamedPipeClientStream pipe = new(".", targetPipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try { await pipe.ConnectAsync(_connectTimeoutMs, ct).ConfigureAwait(false); }
            catch (Exception ex)
            {
                pipe.Dispose();
                sessionCts.Dispose();
                SetState(LiveLinkConnectionState.Disconnected, null, EmptyArray, EmptyArray, ex.Message, clearCached: true);
                throw;
            }
            _pipe = pipe;
            _sessionCts = sessionCts;
            SetState(LiveLinkConnectionState.Connected, null, EmptyArray, EmptyArray, null, clearCached: false);
        }
        finally { _ioGate.Release(); }

        try
        {
            LiveLinkStateSnapshot snapshot = await RefreshAsync(ct).ConfigureAwait(false);
            _ = Task.Run(() => RunProbeLoopAsync(sessionCts.Token));
            return snapshot;
        }
        catch (Exception ex) { await DisconnectAsync(ex.Message).ConfigureAwait(false); throw; }
    }

    /// <summary>主动断开命名管道并停止后台探测。</summary>
    public async Task<LiveLinkStateSnapshot> DisconnectAsync(string? reason = null)
    {
        CancelSession();
        bool acquired = await _ioGate.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        try { DisposePipe(); }
        finally { if (acquired) _ioGate.Release(); }
        return SetState(LiveLinkConnectionState.Disconnected, null, EmptyArray, EmptyArray, reason, clearCached: true);
    }

    /// <summary>刷新 <c>hello</c>、<c>list_schema</c> 与 <c>list_targets</c> 并广播状态。</summary>
    public async Task<LiveLinkStateSnapshot> RefreshAsync(CancellationToken ct = default)
    {
        JsonElement hello = await SendCommandAsync("hello", null, ct).ConfigureAwait(false);
        JsonElement schemasResp = await SendCommandAsync("list_schema", null, ct).ConfigureAwait(false);
        JsonElement targetsResp = await SendCommandAsync("list_targets", null, ct).ConfigureAwait(false);
        JsonElement schemas = schemasResp.TryGetProperty("schemas", out JsonElement s) ? s.Clone() : EmptyArray;
        JsonElement targets = targetsResp.TryGetProperty("targets", out JsonElement t) ? t.Clone() : EmptyArray;
        return SetState(LiveLinkConnectionState.Connected, hello, schemas, targets, null, clearCached: false);
    }

    /// <summary>发送 <c>ping</c> 探测命令。</summary>
    public Task<JsonElement> PingAsync(CancellationToken ct = default) => SendCommandAsync("ping", null, ct);

    /// <summary>读取目标属性（<c>read_props</c>）。</summary>
    public Task<JsonElement> ReadPropsAsync(JsonElement p, CancellationToken ct = default)
    {
        string target = ReqStr(p, "target");
        JsonElement? props = OptKind(p, "properties", JsonValueKind.Array, "Property 'properties' must be a JSON string array.");
        return SendCommandAsync("read_props", w => { w.WriteString("target", target); WriteOptEl(w, "properties", props); }, ct);
    }

    /// <summary>写入目标属性（<c>write_props</c>）。</summary>
    public Task<JsonElement> WritePropsAsync(JsonElement p, CancellationToken ct = default)
    {
        string target = ReqStr(p, "target");
        JsonElement values = ReqProp(p, "values", JsonValueKind.Object, "Missing object 'values' property.");
        return SendCommandAsync("write_props", w => { w.WriteString("target", target); w.WritePropertyName("values"); values.WriteTo(w); }, ct);
    }

    /// <summary>还原属性基线快照（<c>restore_props</c>）。</summary>
    public Task<JsonElement> RestorePropsAsync(JsonElement p, CancellationToken ct = default)
    {
        string? target = null;
        if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("target", out JsonElement t) && t.ValueKind != JsonValueKind.Null)
        {
            if (t.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(t.GetString()))
                throw new InvalidDataException("Property 'target' must be a non-empty string or null.");
            target = t.GetString();
        }
        return SendCommandAsync("restore_props", w => { if (target is not null) w.WriteString("target", target); }, ct);
    }

    /// <summary>启动实时 <c>.anim</c> 预览（<c>preview_anim</c>）。</summary>
    public Task<JsonElement> PreviewAnimAsync(JsonElement p, CancellationToken ct = default)
    {
        string target = ReqStr(p, "target");
        JsonElement anim = ReqPayload(p, "anim");
        PreviewOpts opt = ReadPreviewOpts(p, allowLayer: true, allowClearLoop: false);
        return SendCommandAsync("preview_anim", w => { w.WriteString("target", target); w.WritePropertyName("anim"); anim.WriteTo(w); WritePreviewOpts(w, opt); }, ct);
    }

    /// <summary>启动实时 <c>.timeline</c> 预览（<c>preview_timeline</c>）。</summary>
    public Task<JsonElement> PreviewTimelineAsync(JsonElement p, CancellationToken ct = default)
    {
        JsonElement timeline = ReqPayload(p, "timeline");
        JsonElement? slots = OptKind(p, "slots", JsonValueKind.Object, "Property 'slots' must be a JSON object.");
        JsonElement? clips = OptKind(p, "clips", JsonValueKind.Object, "Property 'clips' must be a JSON object.");
        PreviewOpts opt = ReadPreviewOpts(p, allowLayer: false, allowClearLoop: false);
        return SendCommandAsync("preview_timeline", w =>
        {
            w.WritePropertyName("timeline"); timeline.WriteTo(w);
            WriteOptEl(w, "slots", slots); WriteOptEl(w, "clips", clips);
            WritePreviewOpts(w, opt);
        }, ct);
    }

    /// <summary>热更新预览时间、播放状态、倍速与可选循环区间（<c>set_preview_time</c>）。</summary>
    public Task<JsonElement> SetPreviewTimeAsync(JsonElement p, CancellationToken ct = default)
    {
        float time = OptFloat(p, "time") ?? throw new InvalidDataException("Missing finite numeric 'time' property.");
        PreviewOpts opt = ReadPreviewOpts(p, allowLayer: false, allowClearLoop: true, includeTime: false);
        bool fireEvents = OptBool(p, "fireEvents") == true;
        float? fromTime = OptFloat(p, "fromTime");
        return SendCommandAsync("set_preview_time", w =>
        {
            w.WriteNumber("time", time);
            WritePreviewOpts(w, opt);
            if (fireEvents) w.WriteBoolean("fireEvents", true);
            if (fromTime.HasValue) w.WriteNumber("fromTime", fromTime.Value);
        }, ct);
    }

    /// <summary>停止当前活跃的实时预览（<c>stop_preview</c>）。</summary>
    public Task<JsonElement> StopPreviewAsync(CancellationToken ct = default) => SendCommandAsync("stop_preview", null, ct);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // 仅取消会话并销毁管道，不强行 Dispose 正在被 finally 释放的 _ioGate。
        CancelSession();
        DisposePipe();
    }

    private async Task<JsonElement> SendCommandAsync(string cmd, Action<Utf8JsonWriter>? writeParams, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        string? disconnectError = null;
        try
        {
            NamedPipeClientStream? pipe = _pipe;
            CancellationTokenSource? sessionCts = _sessionCts;
            if (pipe is null || !pipe.IsConnected || sessionCts is null || sessionCts.IsCancellationRequested)
                throw new InvalidOperationException("LiveLink is not connected.");

            long reqId = Interlocked.Increment(ref _nextRequestId);
            byte[] payload = BuildRequest(reqId, cmd, writeParams);
            using CancellationTokenSource ioCts = CancellationTokenSource.CreateLinkedTokenSource(ct, sessionCts.Token);
            ioCts.CancelAfter(_requestTimeoutMs);

            // 一旦进入帧 I/O，任何取消、超时、断流或 id 失配都必须立刻销毁管道防止流失步。
            try
            {
                await WriteFrameAsync(pipe, payload, ioCts.Token).ConfigureAwait(false);
                byte[]? reply = await ReadFrameAsync(pipe, ioCts.Token).ConfigureAwait(false);
                if (reply is null) throw new EndOfStreamException("LiveLink server closed the pipe.");
                return ParseResponse(reply, reqId);
            }
            catch (LiveLinkBusinessException) { throw; }
            catch (Exception ex) { disconnectError = ex.Message; DisposePipe(); CancelSession(); throw; }
        }
        finally
        {
            _ioGate.Release();
            if (disconnectError is not null)
                SetState(LiveLinkConnectionState.Disconnected, null, EmptyArray, EmptyArray, disconnectError, clearCached: true);
        }
    }

    private async Task RunProbeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && Volatile.Read(ref _disposed) == 0)
        {
            try { await Task.Delay(_probeIntervalMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }

            try
            {
                JsonElement hello = await SendCommandAsync("hello", null, ct).ConfigureAwait(false);
                if (!HasWorldChanged(hello)) continue;
                JsonElement targetsResp = await SendCommandAsync("list_targets", null, ct).ConfigureAwait(false);
                JsonElement schemasResp = await SendCommandAsync("list_schema", null, ct).ConfigureAwait(false);
                JsonElement targets = targetsResp.TryGetProperty("targets", out JsonElement t) ? t.Clone() : EmptyArray;
                JsonElement schemas = schemasResp.TryGetProperty("schemas", out JsonElement s) ? s.Clone() : EmptyArray;
                SetState(LiveLinkConnectionState.Connected, hello, schemas, targets, null, clearCached: false);
            }
            catch (LiveLinkBusinessException ex)
            {
                // 单次业务报错不退出探测循环，仅记录错误并保持在线。
                LiveLinkStateSnapshot snap;
                lock (_stateLock) { _lastError = ex.Message; snap = SnapshotLocked(); }
                StateChanged?.Invoke(snap);
            }
            catch { break; }
        }
    }

    private bool HasWorldChanged(JsonElement nextHello)
    {
        lock (_stateLock)
            return _hello is null || ReadWorld(_hello.Value) != ReadWorld(nextHello);
    }

    private static (bool InWorld, string WorldName) ReadWorld(JsonElement h) => (
        h.TryGetProperty("inWorld", out JsonElement iw) && iw.ValueKind == JsonValueKind.True,
        h.TryGetProperty("worldName", out JsonElement wn) && wn.ValueKind == JsonValueKind.String ? wn.GetString() ?? string.Empty : string.Empty);

    private LiveLinkStateSnapshot SetState(LiveLinkConnectionState state, JsonElement? hello, JsonElement schemas, JsonElement targets, string? lastError, bool clearCached)
    {
        LiveLinkStateSnapshot snap;
        lock (_stateLock)
        {
            _state = state; _lastError = lastError;
            if (clearCached) { _hello = null; _schemas = EmptyArray; _targets = EmptyArray; }
            else if (hello.HasValue) { _hello = hello; _schemas = schemas; _targets = targets; }
            snap = SnapshotLocked();
        }
        StateChanged?.Invoke(snap);
        return snap;
    }

    private LiveLinkStateSnapshot SnapshotLocked() => new(
        _state switch { LiveLinkConnectionState.Connecting => "connecting", LiveLinkConnectionState.Connected => "connected", _ => "disconnected" },
        _hello, _schemas, _targets, _lastError);

    private void CancelSession()
    {
        if (Interlocked.Exchange(ref _sessionCts, null) is not { } cts) return;
        try { cts.Cancel(); } catch { /* 忽略取消异常 */ }
        cts.Dispose();
    }

    private void DisposePipe()
    {
        if (Interlocked.Exchange(ref _pipe, null) is not { } pipe) return;
        try { pipe.Dispose(); } catch { /* 忽略释放异常 */ }
    }

    private static byte[] BuildRequest(long id, string cmd, Action<Utf8JsonWriter>? writeParams)
    {
        ArrayBufferWriter<byte> buf = new();
        using (Utf8JsonWriter w = new(buf, JsonPrimitives.CreateWriterOptions(indented: false)))
        {
            w.WriteStartObject(); w.WriteNumber("id", id); w.WriteString("cmd", cmd); writeParams?.Invoke(w); w.WriteEndObject();
        }
        return buf.WrittenSpan.ToArray();
    }

    private static JsonElement ParseResponse(byte[] bytes, long expectedId)
    {
        using JsonDocument doc = JsonDocument.Parse(bytes);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("LiveLink response root must be a JSON object.");
        if (!root.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt64(out long actualId) || actualId != expectedId)
            throw new InvalidDataException($"LiveLink response id mismatch (expected {expectedId}).");
        if (!root.TryGetProperty("ok", out JsonElement okEl) || okEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("LiveLink response missing boolean 'ok' field.");
        if (!okEl.GetBoolean())
        {
            string err = root.TryGetProperty("error", out JsonElement errEl) && errEl.ValueKind == JsonValueKind.String ? errEl.GetString() ?? "Unknown LiveLink error." : "Unknown LiveLink error.";
            throw new LiveLinkBusinessException(err);
        }

        ArrayBufferWriter<byte> buf = new();
        using (Utf8JsonWriter w = new(buf, JsonPrimitives.CreateWriterOptions(indented: false)))
        {
            w.WriteStartObject();
            foreach (JsonProperty prop in root.EnumerateObject()) { if (!prop.NameEquals("id") && !prop.NameEquals("ok")) prop.WriteTo(w); }
            w.WriteEndObject();
        }
        using JsonDocument clean = JsonDocument.Parse(buf.WrittenMemory);
        return clean.RootElement.Clone();
    }

    /// <summary>从流中读取一帧（4 字节小端长度前缀 + UTF-8 JSON）；对端正常关闭返回 <see langword="null"/>。</summary>
    public static async ValueTask<byte[]?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[4];
        for (int read = 0; read < 4;)
        {
            int n = await stream.ReadAsync(header.AsMemory(read, 4 - read), ct).ConfigureAwait(false);
            if (n == 0) return read == 0 ? null : throw new EndOfStreamException("Unexpected EOF while reading LiveLink frame header.");
            read += n;
        }
        int len = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (len <= 0 || len > MaxFrameBytes) throw new InvalidDataException($"Invalid LiveLink frame length {len} (allowed 1..{MaxFrameBytes}).");
        byte[] payload = new byte[len];
        await stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
        return payload;
    }

    /// <summary>向流中写入一帧（4 字节小端长度前缀 + UTF-8 JSON）。</summary>
    public static async ValueTask WriteFrameAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        if (payload.Length <= 0 || payload.Length > MaxFrameBytes) throw new InvalidDataException($"Invalid LiveLink frame length {payload.Length} (allowed 1..{MaxFrameBytes}).");
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private readonly record struct PreviewOpts(float? Time, bool? Playing, int? Layer, float? Speed, bool ClearLoop, float? LoopStart, float? LoopEnd);

    private static PreviewOpts ReadPreviewOpts(JsonElement p, bool allowLayer, bool allowClearLoop, bool includeTime = true)
    {
        float? time = includeTime ? OptFloat(p, "time") : null;
        bool? playing = OptBool(p, "playing");
        int? layer = allowLayer ? OptInt(p, "layer") : null;
        float? speed = OptFloat(p, "speed");
        if (speed.HasValue && speed.Value <= 0f) throw new InvalidDataException("Property 'speed' must be a finite positive number.");

        bool clearLoop = allowClearLoop && OptBool(p, "clearLoopRange") == true;
        float? ls = null, le = null;
        if (!clearLoop && p.ValueKind == JsonValueKind.Object)
        {
            bool hasS = p.TryGetProperty("loopStart", out JsonElement sEl) && sEl.ValueKind != JsonValueKind.Null;
            bool hasE = p.TryGetProperty("loopEnd", out JsonElement eEl) && eEl.ValueKind != JsonValueKind.Null;
            if (hasS || hasE)
            {
                if (!hasS || !hasE || sEl.ValueKind != JsonValueKind.Number || eEl.ValueKind != JsonValueKind.Number
                    || !sEl.TryGetSingle(out float s) || !eEl.TryGetSingle(out float e) || !float.IsFinite(s) || !float.IsFinite(e) || s < 0f || e <= s)
                    throw new InvalidDataException("Properties 'loopStart' and 'loopEnd' must both be finite numbers with 0 <= loopStart < loopEnd.");
                ls = s; le = e;
            }
        }
        return new PreviewOpts(time, playing, layer, speed, clearLoop, ls, le);
    }

    private static void WritePreviewOpts(Utf8JsonWriter w, PreviewOpts o)
    {
        if (o.Time.HasValue) w.WriteNumber("time", o.Time.Value);
        if (o.Playing.HasValue) w.WriteBoolean("playing", o.Playing.Value);
        if (o.Layer.HasValue) w.WriteNumber("layer", o.Layer.Value);
        if (o.Speed.HasValue) w.WriteNumber("speed", o.Speed.Value);
        if (o.ClearLoop) { w.WriteNull("loopStart"); w.WriteNull("loopEnd"); }
        else if (o.LoopStart.HasValue && o.LoopEnd.HasValue) { w.WriteNumber("loopStart", o.LoopStart.Value); w.WriteNumber("loopEnd", o.LoopEnd.Value); }
    }

    private static void WriteOptEl(Utf8JsonWriter w, string name, JsonElement? el)
    {
        if (el.HasValue) { w.WritePropertyName(name); el.Value.WriteTo(w); }
    }

    private static string ReqStr(JsonElement p, string name)
    {
        if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
            return el.GetString()!;
        throw new InvalidDataException($"Missing non-empty string '{name}' property.");
    }

    private static JsonElement ReqProp(JsonElement p, string name, JsonValueKind kind, string err)
        => p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out JsonElement el) && el.ValueKind == kind ? el : throw new InvalidDataException(err);

    private static JsonElement ReqPayload(JsonElement p, string name)
        => p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out JsonElement el) && el.ValueKind is JsonValueKind.Object or JsonValueKind.String
            ? el : throw new InvalidDataException($"Missing JSON object or string '{name}' property.");

    private static JsonElement? OptKind(JsonElement p, string name, JsonValueKind kind, string err)
    {
        if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty(name, out JsonElement el) || el.ValueKind == JsonValueKind.Null) return null;
        return el.ValueKind == kind ? el : throw new InvalidDataException(err);
    }

    private static float? OptFloat(JsonElement p, string name)
    {
        if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty(name, out JsonElement el) || el.ValueKind == JsonValueKind.Null) return null;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetSingle(out float v) || !float.IsFinite(v)) throw new InvalidDataException($"Property '{name}' must be a finite number.");
        return v;
    }

    private static bool? OptBool(JsonElement p, string name)
    {
        if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty(name, out JsonElement el) || el.ValueKind == JsonValueKind.Null) return null;
        if (el.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new InvalidDataException($"Property '{name}' must be a boolean.");
        return el.GetBoolean();
    }

    private static int? OptInt(JsonElement p, string name)
    {
        if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty(name, out JsonElement el) || el.ValueKind == JsonValueKind.Null) return null;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out int v)) throw new InvalidDataException($"Property '{name}' must be an integer.");
        return v;
    }
}
