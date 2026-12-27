using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace ApotheosisEditor.Backend;

/// <summary>按需从本地 tModLoader 安装目录解析并加载托管依赖程序集（避免复制 tML/FNA/ReLogic 到编辑器输出目录）。</summary>
public static class TmlAssemblyResolver
{
    private const string DefaultTmlInstallDir = @"C:\Program Files (x86)\Steam\steamapps\common\tModLoader";
    private const string MetadataKey = "TmlInstallDir";

    private static bool _registered;
    private static string _rootDir = DefaultTmlInstallDir;
    private static string _librariesDir = string.Empty;
    private static Dictionary<string, string> _fallbackIndex = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>定位 tModLoader 目录并注册默认程序集加载上下文解析钩子。</summary>
    public static void Register(string? tmlInstallDir = null)
    {
        if (_registered)
            return;

        string rootDir = ResolveTmlInstallDir(tmlInstallDir);
        _rootDir = rootDir;
        _librariesDir = Path.Combine(rootDir, "Libraries");
        _fallbackIndex = BuildFallbackIndex(_librariesDir);
        AssemblyLoadContext.Default.Resolving += OnResolving;
        _registered = true;
    }

    private static string ResolveTmlInstallDir(string? explicitDir)
    {
        if (!string.IsNullOrWhiteSpace(explicitDir))
            return Path.GetFullPath(explicitDir);

        // 优先级：环境变量 > 编译期写入的 AssemblyMetadata("TmlInstallDir") > 默认 Steam 路径。
        string? envDir = Environment.GetEnvironmentVariable("TML_INSTALL_DIR")
            ?? Environment.GetEnvironmentVariable("tModLoaderInstallDir")
            ?? Environment.GetEnvironmentVariable("TmlInstallDir")
            ?? Environment.GetEnvironmentVariable("tModLoaderSteamPath")
            ?? Environment.GetEnvironmentVariable("APOTHEOSIS_TML_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
            return Path.GetFullPath(envDir);

        foreach (AssemblyMetadataAttribute meta in typeof(TmlAssemblyResolver).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (string.Equals(meta.Key, MetadataKey, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(meta.Value))
                return Path.GetFullPath(meta.Value);
        }

        return DefaultTmlInstallDir;
    }

    private static Assembly? OnResolving(AssemblyLoadContext context, AssemblyName assemblyName)
    {
        string? name = assemblyName.Name;
        if (string.IsNullOrWhiteSpace(name))
            return null;

        // 1. 优先精确匹配 tML 根目录（如 tModLoader.dll）。
        string rootCandidate = Path.Combine(_rootDir, name + ".dll");
        if (File.Exists(rootCandidate))
            return context.LoadFromAssemblyPath(rootCandidate);

        // 2. 其次精确匹配 Libraries/<AssemblyName>/<最新语义版本号>/（如 FNA、ReLogic）。
        string? directLibrary = TryFindInPackageDirectory(name);
        if (directLibrary is not null)
            return context.LoadFromAssemblyPath(directLibrary);

        // 3. 回退到按语义版本择优的 Libraries 索引（覆盖包目录名与程序集名不同的依赖）。
        if (_fallbackIndex.TryGetValue(name, out string? fallbackPath) && File.Exists(fallbackPath))
            return context.LoadFromAssemblyPath(fallbackPath);

        return null;
    }

    private static string? TryFindInPackageDirectory(string assemblyName)
    {
        if (string.IsNullOrEmpty(_librariesDir) || !Directory.Exists(_librariesDir))
            return null;

        string packageDir = Path.Combine(_librariesDir, assemblyName);
        if (!Directory.Exists(packageDir))
            return null;

        string dllFileName = assemblyName + ".dll";
        string[] versionDirs = Directory.GetDirectories(packageDir);
        Array.Sort(versionDirs, static (a, b) => CompareVersionNamesDesc(Path.GetFileName(a), Path.GetFileName(b)));

        for (int i = 0; i < versionDirs.Length; i++)
        {
            string? matched = TryFindDllInVersionDirectory(versionDirs[i], dllFileName);
            if (matched is not null)
                return matched;
        }

        string rootDll = Path.Combine(packageDir, dllFileName);
        return File.Exists(rootDll) ? rootDll : null;
    }

    private static string? TryFindDllInVersionDirectory(string versionDir, string dllFileName)
    {
        string direct = Path.Combine(versionDir, dllFileName);
        if (File.Exists(direct))
            return direct;

        string libDir = Path.Combine(versionDir, "lib");
        if (!Directory.Exists(libDir))
            return null;

        string[] tfmDirs = Directory.GetDirectories(libDir);
        Array.Sort(tfmDirs, static (a, b) => CompareTfmDesc(Path.GetFileName(a), Path.GetFileName(b)));
        for (int i = 0; i < tfmDirs.Length; i++)
        {
            string candidate = Path.Combine(tfmDirs[i], dllFileName);
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static Dictionary<string, string> BuildFallbackIndex(string librariesDir)
    {
        Dictionary<string, (string VersionName, string TfmName, string Path)> best = new(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(librariesDir))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 递归收集 Libraries/ 下托管依赖，同名冲突时按语义版本与目标框架确定性择优，避免文件系统顺序抖动。
        Stack<string> pending = new();
        pending.Push(librariesDir);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            foreach (string subDir in Directory.EnumerateDirectories(dir))
            {
                string dirName = Path.GetFileName(subDir);
                if (string.Equals(dirName, "Native", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dirName, "tModCodeAssist", StringComparison.OrdinalIgnoreCase)
                    || dirName.StartsWith("runtime", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                pending.Push(subDir);
            }

            foreach (string dll in Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly))
            {
                if (dll.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
                    continue;

                string name = Path.GetFileNameWithoutExtension(dll);
                if (string.IsNullOrEmpty(name))
                    continue;

                ExtractVersionAndTfm(librariesDir, dll, out string versionName, out string tfmName);
                if (!best.TryGetValue(name, out (string VersionName, string TfmName, string Path) current)
                    || CompareCandidateDesc(versionName, tfmName, dll, current.VersionName, current.TfmName, current.Path) < 0)
                {
                    best[name] = (versionName, tfmName, dll);
                }
            }
        }

        Dictionary<string, string> index = new(best.Count, StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, (string VersionName, string TfmName, string Path)> kvp in best)
            index.Add(kvp.Key, kvp.Value.Path);
        return index;
    }

    private static void ExtractVersionAndTfm(string librariesDir, string dllPath, out string versionName, out string tfmName)
    {
        string rel = Path.GetRelativePath(librariesDir, dllPath);
        string[] parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        versionName = parts.Length >= 3 ? parts[1] : string.Empty;
        tfmName = parts.Length >= 5 && string.Equals(parts[2], "lib", StringComparison.OrdinalIgnoreCase) ? parts[3] : string.Empty;
    }

    private static int CompareCandidateDesc(string vA, string tA, string pA, string vB, string tB, string pB)
    {
        int cmp = CompareVersionNamesDesc(vA, vB);
        if (cmp != 0)
            return cmp;
        cmp = CompareTfmDesc(tA, tB);
        if (cmp != 0)
            return cmp;
        return string.Compare(pA, pB, StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareVersionNamesDesc(string a, string b)
    {
        bool hasA = TryParseSemVer(a, out Version verA, out bool preA);
        bool hasB = TryParseSemVer(b, out Version verB, out bool preB);
        if (hasA && hasB)
        {
            int verCmp = verB.CompareTo(verA);
            if (verCmp != 0)
                return verCmp;
            // 同版本号下正式版优先于预发布版。
            if (preA != preB)
                return preA ? 1 : -1;
        }
        else if (hasA != hasB)
        {
            return hasA ? -1 : 1;
        }

        return string.Compare(b, a, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseSemVer(string text, out Version version, out bool isPrerelease)
    {
        isPrerelease = false;
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(text))
            return false;

        int dash = text.IndexOf('-');
        string core = dash >= 0 ? text[..dash] : text;
        isPrerelease = dash >= 0;

        string[] segs = core.Split('.');
        if (segs.Length < 2 || segs.Length > 4)
            return false;

        int[] nums = new int[4];
        for (int i = 0; i < segs.Length; i++)
        {
            if (!int.TryParse(segs[i], out int n) || n < 0)
                return false;
            nums[i] = n;
        }

        version = new Version(nums[0], nums[1], nums[2], nums[3]);
        return true;
    }

    private static int CompareTfmDesc(string a, string b)
    {
        int rankA = GetTfmRank(a);
        int rankB = GetTfmRank(b);
        if (rankA != rankB)
            return rankB.CompareTo(rankA);
        return string.Compare(b, a, StringComparison.OrdinalIgnoreCase);
    }

    private static int GetTfmRank(string tfm)
    {
        if (string.IsNullOrEmpty(tfm))
            return 0;

        // 优先现代 .NET（net10.0 > net9.0 > ... > net6.0），其次 netstandard，最后其他。
        if (tfm.StartsWith("net", StringComparison.OrdinalIgnoreCase) && !tfm.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase)
            && !tfm.StartsWith("netcoreapp", StringComparison.OrdinalIgnoreCase))
        {
            string rest = tfm[3..];
            int dash = rest.IndexOf('-');
            if (dash >= 0)
                rest = rest[..dash];
            if (TryParseSemVer(rest, out Version v, out _))
                return 2000 + v.Major * 10 + v.Minor;
        }

        if (tfm.StartsWith("netcoreapp", StringComparison.OrdinalIgnoreCase) && TryParseSemVer(tfm[10..], out Version coreV, out _))
            return 1500 + coreV.Major * 10 + coreV.Minor;

        if (tfm.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase) && TryParseSemVer(tfm[11..], out Version stdV, out _))
            return 1000 + stdV.Major * 10 + stdV.Minor;

        return 100;
    }
}
