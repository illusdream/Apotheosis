using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Apotheosis.Runtime.Foundation;
using ApotheosisEditor.Backend;
using Photino.NET;

namespace ApotheosisEditor;

/// <summary>Apotheosis Editor v2 独立桌面外壳入口，托管本地环回 RPC 服务与 Photino WebView2 窗口。</summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // 必须在 JIT 触碰任何 Apotheosis/tML 类型前完成程序集解析器注册。
        TmlAssemblyResolver.Register();
        RunEditor(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunEditor(string[] args)
    {
        ApotheosisBootstrap.EnsureCoreRegistriesInitialized();

        string? projectRootArg = null;
        string? devUrl = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--project-root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                projectRootArg = args[++i];
            else if (string.Equals(args[i], "--dev", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                devUrl = args[++i];
        }

        string projectRoot = !string.IsNullOrWhiteSpace(projectRootArg) ? Path.GetFullPath(projectRootArg) : DetectProjectRoot();
        TimelineSchemaService timelineSchema = new();
        AssetService assets = new(projectRoot, timelineSchema);
        ContentRefService contentRefs = new(assets.AssetsRoot);
        LiveLinkBridge liveLink = new();
        RpcServer rpcServer = new(assets, liveLink, timelineSchema: timelineSchema, contentRefs: contentRefs);

        try
        {
            Task.Run(() => rpcServer.StartAsync()).GetAwaiter().GetResult();
            string startUrl = BuildStartUrl(devUrl, rpcServer.Port, rpcServer.RpcUrl);
            bool enableDevTools = false;
#if DEBUG
            enableDevTools = true;
#endif
            new PhotinoWindow()
                .SetTitle("Apotheosis Editor v2")
                .SetUseOsDefaultSize(false)
                .SetSize(1440, 900)
                .Center()
                .SetDevToolsEnabled(enableDevTools)
                .Load(startUrl)
                .WaitForClose();
        }
        finally
        {
            // 在线程池执行异步断开与停服，避免阻塞 STA 窗口线程或触发 ObjectDisposedException。
            try
            {
                Task.Run(async () =>
                {
                    await liveLink.DisconnectAsync().ConfigureAwait(false);
                    await rpcServer.DisposeAsync().ConfigureAwait(false);
                }).Wait(TimeSpan.FromSeconds(2));
            }
            catch { /* 忽略退出阶段超时或取消异常 */ }
            finally { liveLink.Dispose(); }
        }
    }

    private static string BuildStartUrl(string? devUrl, int port, string rpcUrl)
    {
        string encodedRpc = Uri.EscapeDataString(rpcUrl);
        if (string.IsNullOrWhiteSpace(devUrl))
            return $"http://127.0.0.1:{port}/index.html?rpc={encodedRpc}";

        string trimmed = devUrl.Trim();
        char sep = trimmed.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"{trimmed}{sep}rpc={encodedRpc}";
    }

    private static string DetectProjectRoot()
        => WalkUp(AppContext.BaseDirectory) ?? WalkUp(Environment.CurrentDirectory) ?? Path.GetFullPath(Environment.CurrentDirectory);

    private static string? WalkUp(string startDir)
    {
        if (string.IsNullOrWhiteSpace(startDir) || !Directory.Exists(startDir))
            return null;
        for (DirectoryInfo? cur = new(Path.GetFullPath(startDir)); cur is not null; cur = cur.Parent)
        {
            if (File.Exists(Path.Combine(cur.FullName, "Apotheosis.csproj")))
                return cur.FullName;
        }
        return null;
    }
}
