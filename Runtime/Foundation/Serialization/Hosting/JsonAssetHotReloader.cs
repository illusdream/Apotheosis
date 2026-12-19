#if DEBUG
#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using log4net;
using Microsoft.Xna.Framework;
using Terraria;

namespace Apotheosis.Runtime.Foundation.Serialization.Hosting
{
    /// <summary>仅在 <c>Development/DEBUG</c> 模式下生效的 JSON 资产运行时热重载器。</summary>
    internal sealed class JsonAssetHotReloader : IDisposable
    {
        private const string ProjectDirMetadataKey = "ApotheosisProjectDir";
        private const int DebounceMs = 160;
        private const int PollIntervalMs = 80;
        private const int FileReadRetries = 5;
        private const int FileReadRetryDelayMs = 45;

        private static readonly HashSet<string> ExcludedDirNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "bin",
            "obj",
            ".git",
            ".vs",
            ".idea",
            "Generated",
            "Generator",
        };

        private readonly struct PendingReload
        {
            public readonly string NormalizedPath;
            public readonly object ParsedValue;
            public readonly long ParseMs;

            public PendingReload(string normalizedPath, object parsedValue, long parseMs)
            {
                NormalizedPath = normalizedPath;
                ParsedValue = parsedValue;
                ParseMs = parseMs;
            }
        }

        private readonly ILog _logger;
        private readonly string _projectDir;
        private readonly FileSystemWatcher _watcher;
        private readonly Timer _debounceTimer;

        private readonly ConcurrentDictionary<string, long> _pendingFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentQueue<PendingReload> _completedQueue = new();

        private int _processingFlag;
        private volatile bool _disposed;

        internal JsonAssetHotReloader(ILog logger, string projectDir, string assetsDir)
        {
            _logger = logger;
            _projectDir = projectDir;

            // 先以禁用态创建定时器，待 FileSystemWatcher 完全就绪后再激活；构造失败时回滚释放防 ALC 泄露。
            _debounceTimer = new Timer(OnDebounceTick, null, Timeout.Infinite, Timeout.Infinite);
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(assetsDir)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                    EnableRaisingEvents = false,
                };

                watcher.Changed += OnFileEvent;
                watcher.Created += OnFileEvent;
                watcher.Renamed += OnFileRenamed;
                watcher.EnableRaisingEvents = true;

                _watcher = watcher;
                _debounceTimer.Change(PollIntervalMs, PollIntervalMs);
            }
            catch
            {
                _disposed = true;
                try { _debounceTimer.Dispose(); } catch { }
                if (watcher is not null)
                {
                    try
                    {
                        watcher.EnableRaisingEvents = false;
                        watcher.Changed -= OnFileEvent;
                        watcher.Created -= OnFileEvent;
                        watcher.Renamed -= OnFileRenamed;
                        watcher.Dispose();
                    }
                    catch
                    {
                        // 构造失败回滚阶段静默清理
                    }
                }

                throw;
            }

            _logger.Info($"[JsonHotReload] Watching '{assetsDir}' for registered JSON asset changes.");
        }

        /// <summary>尝试启动 JSON 资产热重载监听（非 Windows、服务端或源码目录不存在时返回 <c>null</c>）。</summary>
        public static JsonAssetHotReloader? TryStart(ILog logger)
        {
            if (Main.dedServ || !OperatingSystem.IsWindows())
                return null;

            string? projectDir = ResolveProjectDirectory(typeof(JsonAssetHotReloader).Assembly);
            if (string.IsNullOrWhiteSpace(projectDir))
                return null;

            string assetsDir = Path.Combine(projectDir, "Assets");
            if (!Directory.Exists(assetsDir))
                return null;

            try
            {
                return new JsonAssetHotReloader(logger, projectDir, assetsDir);
            }
            catch (Exception ex)
            {
                logger.Warn($"[JsonHotReload] Failed to start file watcher: {ex.Message}");
                return null;
            }
        }

        /// <summary>在主线程排空后台反序列化结果并按路径去重应用。</summary>
        public void ProcessPendingOnMainThread()
        {
            if (_disposed || _completedQueue.IsEmpty)
                return;

            // 合并同一路径的连续保存结果，仅在主线程应用最新解析实例。
            Dictionary<string, PendingReload>? latestByPath = null;
            while (_completedQueue.TryDequeue(out PendingReload dequeued))
            {
                latestByPath ??= new Dictionary<string, PendingReload>(StringComparer.OrdinalIgnoreCase);
                latestByPath[dequeued.NormalizedPath] = dequeued;
            }

            if (latestByPath is null)
                return;

            foreach (PendingReload item in latestByPath.Values)
            {
                try
                {
                    int listenerErrorCount = 0;
                    if (JsonAssetManager.TryApplyHotReload(item.NormalizedPath, item.ParsedValue, (path, ex) =>
                    {
                        listenerErrorCount++;
                        _logger.Error($"[JsonHotReload] Reload listener threw for '{path}':", ex);
                    }))
                    {
                        string okMsg = $"[JsonHotReload] Reloaded {item.NormalizedPath} ({item.ParseMs} ms)";
                        _logger.Info(okMsg);
                        ShowInGameMessage(okMsg, Color.LightGreen);
                        if (listenerErrorCount > 0)
                            ShowInGameMessage($"[JsonHotReload] {item.NormalizedPath} 已重载，但有 {listenerErrorCount} 个订阅回调异常（详情见 client.log）", Color.Yellow);
                    }
                    else if (JsonAssetManager.TryCacheHotReloadedAsset(item.NormalizedPath, item.ParsedValue))
                    {
                        string newMsg = $"[JsonHotReload] Cached {item.NormalizedPath} ({item.ParseMs} ms)";
                        _logger.Info(newMsg);
                        ShowInGameMessage(newMsg, Color.LightGreen);
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error($"[JsonHotReload] Failed to apply '{item.NormalizedPath}':", ex);
                    ShowInGameMessage($"[JsonHotReload] 应用失败: {item.NormalizedPath} - {ex.Message}", Color.OrangeRed);
                }
            }
        }

        /// <summary>停止文件监听与防抖定时器并清空队列。</summary>
        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Changed -= OnFileEvent;
                _watcher.Created -= OnFileEvent;
                _watcher.Renamed -= OnFileRenamed;
                _watcher.Dispose();
            }
            catch
            {
                // 卸载阶段静默清理
            }

            try
            {
                // 直接停止定时器而不传入带超时的 WaitHandle，避免回调超时返回后对已销毁句柄 Set() 抛异常或阻塞卸载。
                _debounceTimer.Dispose();
            }
            catch
            {
                // 卸载阶段静默清理
            }

            _pendingFiles.Clear();
            while (_completedQueue.TryDequeue(out _))
            {
            }
        }

        private void OnFileEvent(object sender, FileSystemEventArgs e)
        {
            if (!_disposed && !string.IsNullOrWhiteSpace(e.FullPath))
                EnqueueChangedFile(e.FullPath);
        }

        private void OnFileRenamed(object sender, RenamedEventArgs e)
        {
            if (!_disposed && !string.IsNullOrWhiteSpace(e.FullPath))
                EnqueueChangedFile(e.FullPath);
        }

        private void EnqueueChangedFile(string fullPath)
        {
            string ext = Path.GetExtension(fullPath);
            if (string.IsNullOrEmpty(ext) || !JsonAssetManager.IsExtensionRegistered(ext))
                return;

            if (IsInExcludedDirectory(fullPath))
                return;

            _pendingFiles[fullPath] = Environment.TickCount64;
        }

        private void OnDebounceTick(object? state)
        {
            if (_disposed || _pendingFiles.IsEmpty)
                return;

            if (Interlocked.CompareExchange(ref _processingFlag, 1, 0) != 0)
                return;

            try
            {
                long now = Environment.TickCount64;
                foreach (KeyValuePair<string, long> kvp in _pendingFiles)
                {
                    if (_disposed)
                        return;

                    if (now - kvp.Value < DebounceMs)
                        continue;

                    if (!_pendingFiles.TryRemove(kvp.Key, out long timestamp))
                        continue;

                    // 若在 TryRemove 前刚被更新为更新时间戳，保留较大时间戳继续等待防抖。
                    if (now - timestamp < DebounceMs)
                    {
                        _pendingFiles.AddOrUpdate(kvp.Key, static (_, ts) => ts, static (_, existing, ts) => Math.Max(existing, ts), timestamp);
                        continue;
                    }

                    ParseAndEnqueue(kvp.Key);
                }
            }
            catch (Exception ex)
            {
                _logger.Warn($"[JsonHotReload] Debounce worker error: {ex.Message}");
            }
            finally
            {
                Volatile.Write(ref _processingFlag, 0);
            }
        }

        private void ParseAndEnqueue(string filePath)
        {
            if (_disposed || !File.Exists(filePath))
                return;

            string relPath;
            try
            {
                relPath = JsonAssetManager.NormalizePath(Path.GetRelativePath(_projectDir, filePath));
            }
            catch
            {
                return;
            }

            byte[]? rawBytes = TryReadFileWithRetry(filePath);
            if (rawBytes is null || rawBytes.Length == 0)
            {
                _logger.Warn($"[JsonHotReload] Skipped '{relPath}' because file could not be read or is empty.");
                return;
            }

            Stopwatch sw = Stopwatch.StartNew();
            bool parsedOk = JsonAssetManager.TryParseForHotReload(relPath, rawBytes, out object? parsedValue, out string? error);
            sw.Stop();

            if (!parsedOk || parsedValue is null)
            {
                // 半写文件或 JSON 语法错误仅记录警告，绝不覆盖当前有效的 JsonAsset<T>.Value。
                _logger.Warn($"[JsonHotReload] Parse failed for '{relPath}': {error}");
                return;
            }

            if (!_disposed)
                _completedQueue.Enqueue(new PendingReload(relPath, parsedValue, sw.ElapsedMilliseconds));
        }

        internal static byte[]? TryReadFileWithRetry(string filePath)
        {
            for (int attempt = 0; attempt < FileReadRetries; attempt++)
            {
                bool shouldRetry = false;
                try
                {
                    // 缩小 FileStream 作用域，读到空文件时先释放 FileShare.Read 句柄再休眠重试，避免阻塞编辑器写入或原子替换。
                    using (FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (fs.Length == 0)
                        {
                            shouldRetry = attempt + 1 < FileReadRetries;
                        }
                        else
                        {
                            int expectedLen = checked((int)fs.Length);
                            byte[] bytes = new byte[expectedLen];
                            int readTotal = 0;
                            while (readTotal < expectedLen)
                            {
                                int n = fs.Read(bytes, readTotal, expectedLen - readTotal);
                                if (n <= 0)
                                    break;
                                readTotal += n;
                            }

                            if (readTotal == 0)
                            {
                                shouldRetry = attempt + 1 < FileReadRetries;
                            }
                            else
                            {
                                if (readTotal != bytes.Length)
                                    Array.Resize(ref bytes, readTotal);

                                return bytes;
                            }
                        }
                    }
                }
                catch (IOException) when (attempt + 1 < FileReadRetries)
                {
                    shouldRetry = true;
                }
                catch
                {
                    return null;
                }

                if (!shouldRetry)
                    return null;

                Thread.Sleep(FileReadRetryDelayMs);
            }

            return null;
        }

        private bool IsInExcludedDirectory(string fullPath)
        {
            string rel = Path.GetRelativePath(_projectDir, fullPath).Replace('\\', '/');
            string[] segments = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < segments.Length - 1; i++)
            {
                if (ExcludedDirNames.Contains(segments[i]))
                    return true;
            }

            return false;
        }

        private static string? ResolveProjectDirectory(Assembly assembly)
        {
            foreach (AssemblyMetadataAttribute attr in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            {
                if (string.Equals(attr.Key, ProjectDirMetadataKey, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(attr.Value))
                    return attr.Value;
            }

            return null;
        }

        private static void ShowInGameMessage(string text, Color color)
        {
            if (!Main.gameMenu)
                Main.NewText(text, color);
        }
    }
}
#endif
