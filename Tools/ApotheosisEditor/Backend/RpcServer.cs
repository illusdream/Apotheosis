using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace ApotheosisEditor.Backend;

/// <summary>托管前端静态资源与 <c>/rpc</c> WebSocket JSON-RPC 服务的本地环回服务器。</summary>
public sealed class RpcServer : IAsyncDisposable
{
    /// <summary>默认优先绑定的本地环回端口（便于稳定 WebView2 源以持久保留前端布局）。</summary>
    public const int DefaultPort = 18421;
    private const int MaxMessageBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly AssetService _assets;
    private readonly LiveLinkBridge _liveLink;
    private readonly TimelineSchemaService _timelineSchema;
    private readonly ContentRefService _contentRefs;
    private readonly string _wwwrootPath;
    private readonly int _preferredPort;
    private readonly ConcurrentDictionary<Guid, ClientConnection> _clients = new();
    private WebApplication? _app;

    /// <summary>服务器实际监听的本地环回端口。</summary>
    public int Port { get; private set; }

    /// <summary>WebSocket JSON-RPC 完整地址。</summary>
    public string RpcUrl => $"ws://127.0.0.1:{Port}/rpc";

    /// <summary>创建本地环回静态资源与 JSON-RPC 服务器。</summary>
    public RpcServer(AssetService assets, LiveLinkBridge liveLink, string? wwwrootPath = null, int preferredPort = DefaultPort,
        TimelineSchemaService? timelineSchema = null, ContentRefService? contentRefs = null)
    {
        _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        _liveLink = liveLink ?? throw new ArgumentNullException(nameof(liveLink));
        _timelineSchema = timelineSchema ?? _assets.TimelineSchema;
        _contentRefs = contentRefs ?? new ContentRefService(_assets.AssetsRoot);
        _wwwrootPath = string.IsNullOrWhiteSpace(wwwrootPath) ? Path.Combine(AppContext.BaseDirectory, "wwwroot") : Path.GetFullPath(wwwrootPath);
        _preferredPort = preferredPort;
        _liveLink.StateChanged += OnLiveLinkStateChanged;
    }

    /// <summary>在本地环回地址启动 Kestrel（优先绑定固定端口，冲突时自动回退随机空闲端口）。</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        if (_app is not null)
            return;

        if (_preferredPort > 0)
        {
            WebApplication preferredApp = BuildWebApplication(_preferredPort);
            try
            {
                await preferredApp.StartAsync(ct).ConfigureAwait(false);
                Port = ResolveBoundPort(preferredApp);
                _app = preferredApp;
                return;
            }
            catch (Exception ex) when (IsPortBindConflict(ex))
            {
                // 固定端口被占用或被系统保留时，清理后自动回退至随机空闲端口。
                await preferredApp.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                await preferredApp.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        WebApplication fallbackApp = BuildWebApplication(0);
        try
        {
            await fallbackApp.StartAsync(ct).ConfigureAwait(false);
            Port = ResolveBoundPort(fallbackApp);
            _app = fallbackApp;
        }
        catch
        {
            await fallbackApp.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private WebApplication BuildWebApplication(int listenPort)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, listenPort));

        WebApplication app = builder.Build();
        app.Use(HandleLocalCorsAsync);
        app.UseWebSockets();
        if (Directory.Exists(_wwwrootPath))
        {
            PhysicalFileProvider provider = new(_wwwrootPath);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider });
        }

        app.Map("/rpc", HandleRpcWebSocketAsync);
        app.MapGet("/", WriteFallbackHtmlAsync);
        app.MapGet("/index.html", WriteFallbackHtmlAsync);
        return app;
    }

    private static int ResolveBoundPort(WebApplication app)
    {
        string? addr = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();
        return addr is not null ? new Uri(addr).Port : throw new InvalidOperationException("Failed to resolve bound loopback port.");
    }

    private static bool IsPortBindConflict(Exception ex)
    {
        for (Exception? cur = ex; cur is not null; cur = cur.InnerException)
        {
            if (cur is AddressInUseException) return true;
            if (cur is SocketException se && se.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied) return true;
            if (cur is AggregateException agg)
            {
                foreach (Exception inner in agg.InnerExceptions)
                    if (IsPortBindConflict(inner)) return true;
            }
        }
        return false;
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        _liveLink.StateChanged -= OnLiveLinkStateChanged;
        foreach (ClientConnection client in _clients.Values)
            await client.CloseSafeAsync().ConfigureAwait(false);
        _clients.Clear();

        if (Interlocked.Exchange(ref _app, null) is not { } app)
            return;
        try
        {
            using CancellationTokenSource stopCts = new(TimeSpan.FromSeconds(2));
            await app.StopAsync(stopCts.Token).ConfigureAwait(false);
        }
        catch { /* 忽略停机超时异常 */ }
        await app.DisposeAsync().ConfigureAwait(false);
    }

    private static async Task HandleLocalCorsAsync(HttpContext ctx, RequestDelegate next)
    {
        string? origin = ctx.Request.Headers.Origin.FirstOrDefault();
        if (!string.IsNullOrEmpty(origin) && IsAllowedLoopbackOrigin(origin))
        {
            ctx.Response.Headers.AccessControlAllowOrigin = origin;
            ctx.Response.Headers.AccessControlAllowMethods = "GET, POST, OPTIONS";
            ctx.Response.Headers.AccessControlAllowHeaders = "Content-Type";
            ctx.Response.Headers.Vary = "Origin";
            if (HttpMethods.IsOptions(ctx.Request.Method)) { ctx.Response.StatusCode = StatusCodes.Status204NoContent; return; }
        }
        await next(ctx).ConfigureAwait(false);
    }

    private static bool IsAllowedLoopbackOrigin(string origin)
        => Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" && uri.Host is "localhost" or "127.0.0.1";

    private Task WriteFallbackHtmlAsync(HttpContext ctx)
    {
        string indexPath = Path.Combine(_wwwrootPath, "index.html");
        ctx.Response.ContentType = "text/html; charset=utf-8";
        if (File.Exists(indexPath))
            return ctx.Response.SendFileAsync(indexPath);

        string html = $"<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><title>Apotheosis Editor v2</title>"
            + "<style>body{margin:0;padding:48px;font-family:Segoe UI,sans-serif;background:#14161a;color:#e4e7ec}code{background:#232730;padding:2px 6px;border-radius:4px}</style></head>"
            + $"<body><h2>Apotheosis Editor v2 Backend Ready</h2><p>前端尚未构建到 <code>wwwroot/index.html</code>。</p>"
            + $"<p>WebSocket RPC 端点：<code>{RpcUrl}</code></p><p>开发态可使用 <code>--dev http://localhost:5173</code> 直连 Vite。</p></body></html>";
        return ctx.Response.WriteAsync(html, Encoding.UTF8);
    }

    private async Task HandleRpcWebSocketAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        string? origin = ctx.Request.Headers.Origin.FirstOrDefault();
        if (!string.IsNullOrEmpty(origin) && !IsAllowedLoopbackOrigin(origin)) { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return; }

        using WebSocket ws = await ctx.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        Guid id = Guid.NewGuid();
        ClientConnection client = new(ws);
        _clients[id] = client;
        try { await ReceiveLoopAsync(client, ctx.RequestAborted).ConfigureAwait(false); }
        finally { _clients.TryRemove(id, out _); await client.CloseSafeAsync().ConfigureAwait(false); }
    }

    private async Task ReceiveLoopAsync(ClientConnection client, CancellationToken ct)
    {
        byte[] buffer = new byte[16 * 1024];
        using MemoryStream msg = new();
        while (client.Socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            msg.SetLength(0);
            WebSocketReceiveResult r;
            do
            {
                try { r = await client.Socket.ReceiveAsync(buffer, ct).ConfigureAwait(false); }
                catch { return; }
                if (r.MessageType == WebSocketMessageType.Close) return;
                if (msg.Length + r.Count > MaxMessageBytes) { await client.SendJsonAsync(BuildError(null, "RPC message exceeds maximum allowed size."), ct).ConfigureAwait(false); return; }
                msg.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage);

            if (r.MessageType == WebSocketMessageType.Text)
                await client.SendJsonAsync(await ProcessMessageAsync(msg.ToArray(), ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        }
    }

    private async Task<string> ProcessMessageAsync(byte[] utf8, CancellationToken ct)
    {
        JsonElement? id = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(utf8);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return BuildError(null, "RPC request must be a JSON object.");
            if (root.TryGetProperty("id", out JsonElement idElem)) id = idElem.Clone();
            if (!root.TryGetProperty("method", out JsonElement mEl) || mEl.ValueKind != JsonValueKind.String) return BuildError(id, "Missing string 'method' field.");

            JsonElement p = root.TryGetProperty("params", out JsonElement pEl) ? pEl : default;
            object? result = await DispatchAsync(mEl.GetString() ?? string.Empty, p, ct).ConfigureAwait(false);
            return JsonSerializer.Serialize(new { id, ok = true, result }, JsonOptions);
        }
        catch (Exception ex) { return BuildError(id, ex.Message); }
    }

    private async Task<object?> DispatchAsync(string method, JsonElement p, CancellationToken ct) => method switch
    {
        "assets.getWorkspaceInfo" => _assets.GetWorkspaceInfo(),
        "assets.listTree" => _assets.ListTree(),
        "assets.listBuiltinSkeletons" => _assets.ListBuiltinSkeletons(),
        "assets.getContentRefs" => _contentRefs.GetCatalog(),
        "assets.readFile" => _assets.ReadFile(ReqStr(p, "path")),
        "assets.writeFile" => _assets.WriteFile(ReqStr(p, "path"), ReqProp(p, "json")),
        "assets.createAsset" => _assets.CreateAsset(ReqStr(p, "path"), ReqStr(p, "kind"), OptStr(p, "template")),
        "assets.deleteFile" => _assets.DeleteFile(ReqStr(p, "path")),
        "assets.renameFile" => _assets.RenameFile(ReqStr(p, "oldPath"), ReqStr(p, "newPath")),
        "timeline.getSchema" => _timelineSchema.GetSnapshot(),
        "livelink.connect" => await _liveLink.ConnectAsync(OptStr(p, "pipeName"), ct).ConfigureAwait(false),
        "livelink.disconnect" => await _liveLink.DisconnectAsync().ConfigureAwait(false),
        "livelink.getState" => _liveLink.GetState(),
        "livelink.refresh" => await _liveLink.RefreshAsync(ct).ConfigureAwait(false),
        "livelink.ping" => await _liveLink.PingAsync(ct).ConfigureAwait(false),
        "livelink.readProps" => await _liveLink.ReadPropsAsync(p, ct).ConfigureAwait(false),
        "livelink.writeProps" => await _liveLink.WritePropsAsync(p, ct).ConfigureAwait(false),
        "livelink.restoreProps" => await _liveLink.RestorePropsAsync(p, ct).ConfigureAwait(false),
        "livelink.previewAnim" => await _liveLink.PreviewAnimAsync(p, ct).ConfigureAwait(false),
        "livelink.previewTimeline" => await _liveLink.PreviewTimelineAsync(p, ct).ConfigureAwait(false),
        "livelink.setPreviewTime" => await _liveLink.SetPreviewTimeAsync(p, ct).ConfigureAwait(false),
        "livelink.stopPreview" => await _liveLink.StopPreviewAsync(ct).ConfigureAwait(false),
        _ => throw new InvalidOperationException($"Unknown RPC method '{method}'."),
    };

    private void OnLiveLinkStateChanged(LiveLinkStateSnapshot snapshot)
    {
        if (_clients.IsEmpty) return;
        string json = JsonSerializer.Serialize(new { @event = "livelink.stateChanged", data = snapshot }, JsonOptions);
        foreach (ClientConnection client in _clients.Values)
            _ = client.SendJsonAsync(json, CancellationToken.None);
    }

    private static string BuildError(JsonElement? id, string error) => JsonSerializer.Serialize(new { id, ok = false, error }, JsonOptions);

    private static JsonElement ReqProp(JsonElement p, string name)
        => p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out JsonElement el) ? el : throw new InvalidDataException($"Missing '{name}' param.");

    private static string ReqStr(JsonElement p, string name)
        => p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString())
            ? el.GetString()! : throw new InvalidDataException($"Missing non-empty string param '{name}'.");

    private static string? OptStr(JsonElement p, string name)
        => p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private sealed class ClientConnection(WebSocket socket)
    {
        private readonly SemaphoreSlim _sendGate = new(1, 1);
        public WebSocket Socket { get; } = socket;

        public async Task SendJsonAsync(string json, CancellationToken ct)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            await _sendGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (Socket.State == WebSocketState.Open)
                    await Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
            }
            catch { /* 忽略已断连客户端的发送异常 */ }
            finally { _sendGate.Release(); }
        }

        public async Task CloseSafeAsync()
        {
            try
            {
                if (Socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    using CancellationTokenSource cts = new(TimeSpan.FromMilliseconds(300));
                    await Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Shutdown", cts.Token).ConfigureAwait(false);
                }
            }
            catch { /* 忽略关闭握手异常 */ }
        }
    }
}
