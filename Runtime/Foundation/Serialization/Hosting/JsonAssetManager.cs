#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Foundation.Serialization.Hosting
{
    /// <summary>将 UTF-8 JSON 字节解析为强类型资产实例的加载委托。</summary>
    public delegate T JsonAssetLoader<out T>(ReadOnlySpan<byte> utf8Bytes) where T : class;

    /// <summary>全局 JSON 资产托管系统，负责扩展名解析器注册、启动期预加载、缓存读取与开发期热重载派发。</summary>
    public sealed class JsonAssetManager : ModSystem
    {
        private delegate object UntypedJsonAssetLoader(ReadOnlySpan<byte> utf8Bytes);

        private sealed class LoaderEntry
        {
            public Type AssetType { get; }
            public UntypedJsonAssetLoader LoadUntyped { get; }
            public Func<string, object, IJsonAssetHandle> CreateHandle { get; }
            public int LoadOrder { get; }

            public LoaderEntry(Type assetType, UntypedJsonAssetLoader loadUntyped, Func<string, object, IJsonAssetHandle> createHandle, int loadOrder = 0)
            {
                AssetType = assetType;
                LoadUntyped = loadUntyped;
                CreateHandle = createHandle;
                LoadOrder = loadOrder;
            }
        }

        private const string ModPathPrefix = "Apotheosis/";
        private const string AssetsDirPrefix = "Assets/";

        private static readonly object SyncLock = new();
        private static readonly Dictionary<string, LoaderEntry> Loaders = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, IJsonAssetHandle> AssetsCache = new(StringComparer.OrdinalIgnoreCase);
        private static Mod? _mod;
        private static volatile bool _unloading;
        [ThreadStatic]
        private static HashSet<string>? _loadingPaths;
#if DEBUG
        private static readonly object HotReloaderLock = new();
        private static readonly Dictionary<string, byte[]> DependentSourceBytes = new(StringComparer.OrdinalIgnoreCase);
        private static JsonAssetHotReloader? _hotReloader;
#endif

        /// <summary>主线程成功应用热重载批次后递增的全局代际计数，每次批处理最多递增一次。</summary>
        public static int ReloadEpoch { get; private set; }

        /// <summary>任意 JSON 资产在主线程完成热重载后触发的通用事件，参数依次为路径、旧值与新值。</summary>
        public static event Action<string, object, object>? AnyAssetReloaded;

        /// <summary>规范化 Mod 相对资源路径：统一正斜杠、去除前导斜杠与可选 <c>Apotheosis/</c> 前缀。</summary>
        public static string NormalizePath(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (!TryNormalizePath(path, out string normalized))
                throw new ArgumentException("Asset path cannot be empty after normalization.", nameof(path));

            return normalized;
        }

        /// <summary>为指定扩展名注册线程安全的 JSON 资产解析器，可按 <paramref name="loadOrder"/> 指定跨资产分层加载顺序。</summary>
        public static void RegisterLoader<T>(string extension, JsonAssetLoader<T> loader, int loadOrder = 0) where T : class
        {
            ArgumentNullException.ThrowIfNull(loader);
            string normalizedExt = NormalizeExtension(extension);

            LoaderEntry entry = new(typeof(T), bytes => loader(bytes) ?? throw new InvalidDataException($"JSON asset loader for '{normalizedExt}' returned null."),
                static (path, value) => new JsonAsset<T>(path, (T)value), loadOrder);

            lock (SyncLock)
            {
                if (Loaders.TryGetValue(normalizedExt, out LoaderEntry? existing) && existing.AssetType != typeof(T))
                {
                    throw new InvalidOperationException(
                        $"JSON asset extension '{normalizedExt}' is already registered for '{existing.AssetType.FullName}', cannot register for '{typeof(T).FullName}'.");
                }

                Loaders[normalizedExt] = entry;
            }
        }

        /// <summary>为实现 <see cref="IJsonReadable{TSelf}"/> 的模型类型注册默认 JSON 解析器。</summary>
        public static void RegisterJsonModel<T>(string extension, int loadOrder = 0) where T : class, IJsonReadable<T>
            => RegisterLoader(extension, static bytes => JsonSerialization.FromUtf8Bytes<T>(bytes), loadOrder);

        /// <summary>按相对路径获取强类型 JSON 资产句柄；未命中缓存时按后缀从 Mod 资源包按需加载并缓存。</summary>
        public static JsonAsset<T> Get<T>(string relativePath) where T : class
        {
            string normalized = NormalizePath(relativePath);

            LoaderEntry? loader;
            Mod? mod;
            lock (SyncLock)
            {
                if (AssetsCache.TryGetValue(normalized, out IJsonAssetHandle? existing))
                    return CastOrThrow<T>(normalized, existing);

                string ext = Path.GetExtension(normalized);
                if (string.IsNullOrEmpty(ext) || !Loaders.TryGetValue(ext, out loader))
                    throw new InvalidOperationException($"No JSON asset loader is registered for extension '{ext}' (path: '{normalized}').");

                if (loader.AssetType != typeof(T))
                    throw new InvalidOperationException($"JSON asset '{normalized}' is registered as '{loader.AssetType.FullName}', cannot access as '{typeof(T).FullName}'.");

                mod = _mod;
            }

            if (mod is null)
                throw new InvalidOperationException($"JsonAssetManager is not loaded; cannot load '{normalized}' on demand.");

            if (!mod.FileExists(normalized))
                throw new FileNotFoundException($"JSON asset '{normalized}' was not found in mod '{mod.Name}'.", normalized);

            // 在锁外执行文件读取与反序列化，避免阻塞其他路径的并发读取或预加载。
            byte[] bytes = mod.GetFileBytes(normalized);
#if DEBUG
            if (loader.LoadOrder > 0 && bytes is { Length: > 0 })
            {
                lock (SyncLock)
                    DependentSourceBytes[normalized] = bytes;
            }
#endif
            object parsed = LoadWithCycleGuard(normalized, loader, bytes);

            lock (SyncLock)
            {
                if (AssetsCache.TryGetValue(normalized, out IJsonAssetHandle? raced))
                    return CastOrThrow<T>(normalized, raced);

                IJsonAssetHandle handle = loader.CreateHandle(normalized, parsed);
                AssetsCache[normalized] = handle;
                return (JsonAsset<T>)handle;
            }
        }

        /// <summary>尝试按相对路径获取强类型 JSON 资产句柄；路径无效、类型不匹配或加载失败时返回 <c>false</c>。</summary>
        public static bool TryGet<T>(string relativePath, [NotNullWhen(true)] out JsonAsset<T>? asset) where T : class
        {
            if (!TryNormalizePath(relativePath, out string normalized))
            {
                asset = null;
                return false;
            }

            LoaderEntry? loader;
            Mod? mod;
            lock (SyncLock)
            {
                if (AssetsCache.TryGetValue(normalized, out IJsonAssetHandle? existing))
                {
                    if (existing is JsonAsset<T> typed)
                    {
                        asset = typed;
                        return true;
                    }

                    asset = null;
                    return false;
                }

                string ext = Path.GetExtension(normalized);
                if (string.IsNullOrEmpty(ext) || !Loaders.TryGetValue(ext, out loader) || loader.AssetType != typeof(T) || _mod is null)
                {
                    asset = null;
                    return false;
                }

                mod = _mod;
            }

            try
            {
                if (!mod.FileExists(normalized))
                {
                    asset = null;
                    return false;
                }

                byte[] bytes = mod.GetFileBytes(normalized);
#if DEBUG
                if (loader.LoadOrder > 0 && bytes is { Length: > 0 })
                {
                    lock (SyncLock)
                        DependentSourceBytes[normalized] = bytes;
                }
#endif
                object parsed = LoadWithCycleGuard(normalized, loader, bytes);

                lock (SyncLock)
                {
                    if (AssetsCache.TryGetValue(normalized, out IJsonAssetHandle? raced))
                    {
                        if (raced is JsonAsset<T> typed)
                        {
                            asset = typed;
                            return true;
                        }

                        asset = null;
                        return false;
                    }

                    IJsonAssetHandle handle = loader.CreateHandle(normalized, parsed);
                    AssetsCache[normalized] = handle;
                    asset = (JsonAsset<T>)handle;
                    return true;
                }
            }
            catch
            {
                asset = null;
                return false;
            }
        }

        /// <summary>绑定当前 Mod 实例并重置卸载状态。</summary>
        public override void Load()
        {
            lock (SyncLock)
            {
                _unloading = false;
                _mod = Mod;
            }
        }

        /// <summary>在启动期后台加载线程全量预加载 <c>Assets/</c> 下全部已注册扩展名的 JSON 资产，并在调试模式启动热重载监听。</summary>
        public override void PostSetupContent()
        {
            Mod? mod = _mod ?? Mod;
            if (_unloading || mod is null)
                return;

            Stopwatch sw = Stopwatch.StartNew();
            int loadedCount = PreloadFromSource(mod.GetFileNames(), mod.GetFileBytes, msg => mod.Logger.Error(msg));
            sw.Stop();
            mod.Logger.Info($"[JsonAssets] Preloaded {loadedCount} JSON asset(s) in {sw.ElapsedMilliseconds} ms.");

#if DEBUG
            lock (HotReloaderLock)
            {
                if (!_unloading)
                {
                    _hotReloader?.Dispose();
                    _hotReloader = JsonAssetHotReloader.TryStart(mod.Logger);
                }
            }
#endif
        }

        /// <summary>每逻辑帧末在主线程排空开发期热重载队列并原地更新受管资产。</summary>
        public override void PostUpdateEverything()
        {
#if DEBUG
            if (_unloading)
                return;

            lock (HotReloaderLock)
            {
                if (!_unloading)
                    _hotReloader?.ProcessPendingOnMainThread();
            }
#endif
        }

        /// <summary>按序停止开发期热重载监听、清理全部资产缓存与监听回调，并清空解析器注册表与 Mod 引用。</summary>
        public override void Unload()
        {
            _unloading = true;

#if DEBUG
            lock (HotReloaderLock)
            {
                _hotReloader?.Dispose();
                _hotReloader = null;
            }
#endif

            ResetState();
        }

        internal static int PreloadFromSource(IEnumerable<string> paths, Func<string, byte[]> readBytes, Action<string>? logError = null)
        {
            ArgumentNullException.ThrowIfNull(paths);
            ArgumentNullException.ThrowIfNull(readBytes);

            List<(string NormalizedPath, LoaderEntry Loader)> candidates = new();
            HashSet<string> seenPaths = new(StringComparer.OrdinalIgnoreCase);
            foreach (string rawPath in paths)
            {
                if (!TryNormalizePath(rawPath, out string normalized))
                    continue;

                if (!normalized.StartsWith(AssetsDirPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                string ext = Path.GetExtension(normalized);
                if (string.IsNullOrEmpty(ext) || !seenPaths.Add(normalized))
                    continue;

                LoaderEntry? loader;
                lock (SyncLock)
                {
                    if (AssetsCache.ContainsKey(normalized) || !Loaders.TryGetValue(ext, out loader))
                        continue;
                }

                candidates.Add((normalized, loader));
            }

            // 按 LoadOrder 升序分层预加载，同阶按路径保持确定顺序。
            candidates.Sort(static (a, b) =>
            {
                int orderCmp = a.Loader.LoadOrder.CompareTo(b.Loader.LoadOrder);
                return orderCmp != 0 ? orderCmp : StringComparer.OrdinalIgnoreCase.Compare(a.NormalizedPath, b.NormalizedPath);
            });

            int loadedCount = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                (string normalized, LoaderEntry loader) = candidates[i];
                lock (SyncLock)
                {
                    if (AssetsCache.ContainsKey(normalized))
                        continue;
                }

                try
                {
                    byte[] bytes = readBytes(normalized);
                    if (bytes is null)
                        throw new InvalidDataException("Asset byte buffer is null.");

#if DEBUG
                    // 高阶资产在调用解析器前记录源字节，首轮缺上游失败时后续补齐上游也能自动重编恢复。
                    if (loader.LoadOrder > 0 && bytes.Length > 0)
                    {
                        lock (SyncLock)
                            DependentSourceBytes[normalized] = bytes;
                    }
#endif

                    object parsed = LoadWithCycleGuard(normalized, loader, bytes);
                    lock (SyncLock)
                    {
                        if (!AssetsCache.ContainsKey(normalized))
                        {
                            AssetsCache[normalized] = loader.CreateHandle(normalized, parsed);
                            loadedCount++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    // 单文件损坏仅记录错误并跳过，保证其余合法资产与整个 Mod 正常加载。
                    logError?.Invoke($"[JsonAssets] Failed to preload '{normalized}': {ex.Message}");
                }
            }

            return loadedCount;
        }

#if DEBUG
        /// <summary>在主线程按 <c>LoadOrder</c> 升序批量解析并应用热重载变更，同时对受影响的高阶资产执行级联重编。</summary>
        public static int ApplyHotReloadBatch(
            IReadOnlyList<(string NormalizedPath, byte[] Utf8Bytes)> changes,
            Action<string>? logInfo = null, Action<string>? logWarn = null, Action<string, Exception>? onListenerError = null)
        {
            ArgumentNullException.ThrowIfNull(changes);
            if (changes.Count == 0)
                return 0;

            Dictionary<string, int> indexByPath = new(changes.Count, StringComparer.OrdinalIgnoreCase);
            List<(string NormalizedPath, byte[] Utf8Bytes, LoaderEntry Loader)> items = new(changes.Count);

            for (int i = 0; i < changes.Count; i++)
            {
                (string rawPath, byte[] bytes) = changes[i];
                if (bytes is null || bytes.Length == 0 || !TryNormalizePath(rawPath, out string normalized))
                    continue;

                string ext = Path.GetExtension(normalized);
                if (string.IsNullOrEmpty(ext))
                    continue;

                LoaderEntry? loader;
                lock (SyncLock)
                {
                    if (!Loaders.TryGetValue(ext, out loader))
                        continue;
                }

                if (indexByPath.TryGetValue(normalized, out int existingIndex))
                    items[existingIndex] = (normalized, bytes, loader);
                else
                {
                    indexByPath[normalized] = items.Count;
                    items.Add((normalized, bytes, loader));
                }
            }

            if (items.Count == 0)
                return 0;

            items.Sort(static (a, b) =>
            {
                int orderCmp = a.Loader.LoadOrder.CompareTo(b.Loader.LoadOrder);
                return orderCmp != 0 ? orderCmp : StringComparer.OrdinalIgnoreCase.Compare(a.NormalizedPath, b.NormalizedPath);
            });

            int minChangedOrder = int.MaxValue;
            int succeededCount = 0;
            HashSet<string> attemptedPaths = new(items.Count, StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < items.Count; i++)
            {
                (string normalizedPath, byte[] utf8Bytes, LoaderEntry loader) = items[i];
                attemptedPaths.Add(normalizedPath);

                // 高阶资产先缓存最新源字节再尝试编译，兜底防抖拆批时上游尚未到达的场景。
                if (loader.LoadOrder > 0)
                {
                    lock (SyncLock)
                        DependentSourceBytes[normalizedPath] = utf8Bytes;
                }

                Stopwatch sw = Stopwatch.StartNew();
                object parsed;
                try
                {
                    parsed = LoadWithCycleGuard(normalizedPath, loader, utf8Bytes);
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    // 半写文件、语法错误或编译失败仅记录警告，绝不覆盖已有 JsonAsset<T>.Value 或递增 Version。
                    logWarn?.Invoke($"[JsonHotReload] Parse failed for '{normalizedPath}': {ex.Message}");
                    continue;
                }

                sw.Stop();

                if (TryApplyHotReload(normalizedPath, parsed, onListenerError))
                {
                    succeededCount++;
                    minChangedOrder = Math.Min(minChangedOrder, loader.LoadOrder);
                    logInfo?.Invoke($"[JsonHotReload] Reloaded {normalizedPath} ({sw.ElapsedMilliseconds} ms)");
                }
                else if (TryCacheHotReloadedAsset(normalizedPath, parsed))
                {
                    succeededCount++;
                    minChangedOrder = Math.Min(minChangedOrder, loader.LoadOrder);
                    logInfo?.Invoke($"[JsonHotReload] Cached {normalizedPath} ({sw.ElapsedMilliseconds} ms)");
                }
            }

            if (succeededCount > 0)
            {
                // 收集所有高于本批最小变更阶层且本批未尝试过的高阶资产，按 LoadOrder 升序一次级联重编到底。
                List<(string NormalizedPath, byte[] Utf8Bytes, LoaderEntry Loader)>? cascadeList = null;
                lock (SyncLock)
                {
                    foreach (KeyValuePair<string, byte[]> kvp in DependentSourceBytes)
                    {
                        if (attemptedPaths.Contains(kvp.Key))
                            continue;

                        string ext = Path.GetExtension(kvp.Key);
                        if (string.IsNullOrEmpty(ext) || !Loaders.TryGetValue(ext, out LoaderEntry? loader))
                            continue;

                        if (loader.LoadOrder <= minChangedOrder)
                            continue;

                        cascadeList ??= new List<(string NormalizedPath, byte[] Utf8Bytes, LoaderEntry Loader)>();
                        cascadeList.Add((kvp.Key, kvp.Value, loader));
                    }
                }

                if (cascadeList is not null)
                {
                    cascadeList.Sort(static (a, b) =>
                    {
                        int orderCmp = a.Loader.LoadOrder.CompareTo(b.Loader.LoadOrder);
                        return orderCmp != 0 ? orderCmp : StringComparer.OrdinalIgnoreCase.Compare(a.NormalizedPath, b.NormalizedPath);
                    });

                    int cascadedCount = 0;
                    for (int i = 0; i < cascadeList.Count; i++)
                    {
                        (string cascadePath, byte[] cascadeBytes, LoaderEntry cascadeLoader) = cascadeList[i];
                        object parsed;
                        try
                        {
                            parsed = LoadWithCycleGuard(cascadePath, cascadeLoader, cascadeBytes);
                        }
                        catch (Exception ex)
                        {
                            logWarn?.Invoke($"[JsonHotReload] Cascade recompile failed for '{cascadePath}': {ex.Message}");
                            continue;
                        }

                        if (TryApplyHotReload(cascadePath, parsed, onListenerError) || TryCacheHotReloadedAsset(cascadePath, parsed))
                        {
                            cascadedCount++;
                            succeededCount++;
                        }
                    }

                    if (cascadedCount > 0)
                        logInfo?.Invoke($"[JsonHotReload] Cascade-recompiled {cascadedCount} dependent asset(s).");
                }

                ReloadEpoch++;
            }

            return succeededCount;
        }
#endif

        internal static bool TryApplyHotReload(string normalizedPath, object newValue) => TryApplyHotReload(normalizedPath, newValue, null);

        internal static bool TryApplyHotReload(string normalizedPath, object newValue, Action<string, Exception>? onHandlerError)
        {
            ArgumentNullException.ThrowIfNull(newValue);
            if (!TryNormalizePath(normalizedPath, out string normalized))
                return false;

            IJsonAssetHandle? handle;
            Mod? mod;
            lock (SyncLock)
            {
                if (!AssetsCache.TryGetValue(normalized, out handle) || !handle.ValueType.IsInstanceOfType(newValue))
                    return false;

                mod = _mod;
            }

            void ReportHandlerError(Exception ex)
            {
                if (onHandlerError is not null)
                    onHandlerError(handle.Path, ex);
                else
                    mod?.Logger.Error($"[JsonHotReload] Reload listener threw for '{handle.Path}':", ex);
            }

            // 锁外逐订阅者触发 Reloaded 与 AnyAssetReloaded，单回调抛错仅记录日志，不阻断后续订阅者。
            object oldValue = handle.ApplyReload(newValue, ReportHandlerError);

            Action<string, object, object>? globalHandlers = AnyAssetReloaded;
            if (globalHandlers is not null)
            {
                Delegate[] invocationList = globalHandlers.GetInvocationList();
                for (int i = 0; i < invocationList.Length; i++)
                {
                    try
                    {
                        ((Action<string, object, object>)invocationList[i]).Invoke(handle.Path, oldValue, newValue);
                    }
                    catch (Exception ex)
                    {
                        ReportHandlerError(ex);
                    }
                }
            }

            return true;
        }

        internal static bool TryCacheHotReloadedAsset(string normalizedPath, object parsedValue)
        {
            ArgumentNullException.ThrowIfNull(parsedValue);
            if (!TryNormalizePath(normalizedPath, out string normalized))
                return false;

            string ext = Path.GetExtension(normalized);
            if (string.IsNullOrEmpty(ext))
                return false;

            lock (SyncLock)
            {
                if (AssetsCache.ContainsKey(normalized))
                    return false;

                if (!Loaders.TryGetValue(ext, out LoaderEntry? loader) || !loader.AssetType.IsInstanceOfType(parsedValue))
                    return false;

                AssetsCache[normalized] = loader.CreateHandle(normalized, parsedValue);
                return true;
            }
        }

        internal static bool IsExtensionRegistered(string extension)
        {
            if (string.IsNullOrWhiteSpace(extension))
                return false;

            string trimmed = extension.Trim();
            string normalized = trimmed[0] == '.' ? trimmed : "." + trimmed;
            lock (SyncLock)
                return Loaders.ContainsKey(normalized);
        }

        internal static bool TryParseForHotReload(string normalizedPath, ReadOnlySpan<byte> utf8Bytes, [NotNullWhen(true)] out object? parsedValue, out string? error)
        {
            parsedValue = null;
            error = null;

            string ext = Path.GetExtension(normalizedPath);
            if (string.IsNullOrEmpty(ext))
            {
                error = "Missing file extension.";
                return false;
            }

            LoaderEntry? loader;
            lock (SyncLock)
            {
                if (!Loaders.TryGetValue(ext, out loader))
                {
                    error = $"No loader registered for extension '{ext}'.";
                    return false;
                }
            }

            try
            {
                parsedValue = LoadWithCycleGuard(normalizedPath, loader, utf8Bytes);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        internal static void ResetState()
        {
            lock (SyncLock)
            {
                foreach (IJsonAssetHandle handle in AssetsCache.Values)
                    handle.ClearReloadListeners();

                AssetsCache.Clear();
                AnyAssetReloaded = null;
                Loaders.Clear();
                _mod = null;
                ReloadEpoch = 0;
#if DEBUG
                DependentSourceBytes.Clear();
#endif
            }
        }

        private static object LoadWithCycleGuard(string normalizedPath, LoaderEntry loader, ReadOnlySpan<byte> utf8Bytes)
        {
            HashSet<string> loading = _loadingPaths ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!loading.Add(normalizedPath))
                throw new InvalidOperationException($"Circular JsonAsset dependency detected while loading '{normalizedPath}'.");

            try
            {
                return loader.LoadUntyped(utf8Bytes);
            }
            finally
            {
                loading.Remove(normalizedPath);
            }
        }

        private static bool TryNormalizePath(string? path, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrWhiteSpace(path))
                return false;

            string candidate = path.Trim().Replace('\\', '/').TrimStart('/');
            if (candidate.StartsWith(ModPathPrefix, StringComparison.OrdinalIgnoreCase))
                candidate = candidate.Substring(ModPathPrefix.Length).TrimStart('/');

            if (candidate.Length == 0)
                return false;

            normalized = candidate;
            return true;
        }

        private static string NormalizeExtension(string extension)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(extension);
            string trimmed = extension.Trim().ToLowerInvariant();
            string normalized = trimmed[0] == '.' ? trimmed : "." + trimmed;
            if (normalized.Length < 2)
                throw new ArgumentException($"Invalid file extension: '{extension}'.", nameof(extension));

            return normalized;
        }

        private static JsonAsset<T> CastOrThrow<T>(string normalizedPath, IJsonAssetHandle handle) where T : class
        {
            if (handle is JsonAsset<T> typed)
                return typed;

            throw new InvalidOperationException($"JSON asset '{normalizedPath}' is already loaded as '{handle.ValueType.FullName}', cannot access as '{typeof(T).FullName}'.");
        }
    }
}
