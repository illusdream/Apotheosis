using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Apotheosis.Runtime.Audio;
using Terraria.Audio;
using Terraria.ID;
using Terraria.ModLoader;

namespace ApotheosisEditor.Backend;

/// <summary>单个内容引用下拉候选项。</summary>
public sealed record ContentRefOption(string Id, string Label, string? Summary = null);

/// <summary>供编辑器选择的原版与 Mod 音效及弹幕目录快照。</summary>
public sealed record ContentRefCatalog(IReadOnlyList<ContentRefOption> VanillaSounds, IReadOnlyList<ContentRefOption> ModSounds,
    IReadOnlyList<ContentRefOption> VanillaProjectiles, IReadOnlyList<ContentRefOption> ModProjectiles);

/// <summary>提供原版与 Mod 音效、弹幕引用候选清单的离线扫描服务。</summary>
public sealed class ContentRefService
{
    private const string VanillaPrefix = "Terraria/";
    private const string ModNamePrefix = "Apotheosis/";
    private const string ModAssetsPrefix = "Apotheosis/Assets/";

    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".vs", ".idea", "node_modules" };
    private static readonly Lazy<StaticContentRefs> StaticCache = new(BuildStaticRefs);

    private readonly string _assetsRoot;

    /// <summary>使用指定资产根目录初始化内容引用目录服务。</summary>
    public ContentRefService(string assetsRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetsRoot);
        _assetsRoot = Path.GetFullPath(assetsRoot);
    }

    /// <summary>获取包含缓存原版/Mod 类型列表与实时 Mod 音频扫描结果的完整目录。</summary>
    public ContentRefCatalog GetCatalog()
    {
        StaticContentRefs cached = StaticCache.Value;
        return new ContentRefCatalog(cached.VanillaSounds, ScanModSounds(_assetsRoot), cached.VanillaProjectiles, cached.ModProjectiles);
    }

    private static StaticContentRefs BuildStaticRefs()
    {
        Dictionary<string, string> xmlDocs = LoadTypeXmlSummaries();
        return new StaticContentRefs(BuildVanillaSounds(), BuildVanillaProjectiles(), BuildModProjectiles(xmlDocs));
    }

    private static IReadOnlyList<ContentRefOption> BuildVanillaSounds()
    {
        List<string> names = new();
        if (SoundID.SoundByName is { Count: > 0 } byName)
        {
            foreach (string key in byName.Keys)
            {
                if (!string.IsNullOrWhiteSpace(key))
                    names.Add(key);
            }
        }
        else
        {
            // 离线环境 SoundID.SoundByName 未填充时，回退扫描 SoundID 公开静态 SoundStyle 字段。
            FieldInfo[] fields = typeof(SoundID).GetFields(BindingFlags.Public | BindingFlags.Static);
            for (int i = 0; i < fields.Length; i++)
            {
                if (fields[i].FieldType == typeof(SoundStyle))
                    names.Add(fields[i].Name);
            }
        }

        names.Sort(CompareName);
        List<ContentRefOption> options = new(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            string name = names[i];
            options.Add(new ContentRefOption(VanillaPrefix + name, name));
        }

        return options;
    }

    private static IReadOnlyList<ContentRefOption> BuildVanillaProjectiles()
    {
        List<string> names = new();
        foreach (string name in ProjectileID.Search.Names)
        {
            if (string.IsNullOrWhiteSpace(name) || string.Equals(name, "None", StringComparison.OrdinalIgnoreCase))
                continue;
            names.Add(name);
        }

        names.Sort(CompareName);
        List<ContentRefOption> options = new(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            string name = names[i];
            options.Add(new ContentRefOption(VanillaPrefix + name, name));
        }

        return options;
    }

    private static IReadOnlyList<ContentRefOption> BuildModProjectiles(Dictionary<string, string> xmlDocs)
    {
        Type[] types;
        try
        {
            types = typeof(SoundRef).Assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = Array.FindAll(ex.Types, static t => t is not null)!;
        }

        Type modProjBase = typeof(ModProjectile);
        List<Type> matched = new();
        for (int i = 0; i < types.Length; i++)
        {
            Type type = types[i];
            if (!type.IsAbstract && !type.IsGenericTypeDefinition && modProjBase.IsAssignableFrom(type))
                matched.Add(type);
        }

        matched.Sort(static (a, b) => CompareName(a.Name, b.Name));
        List<ContentRefOption> options = new(matched.Count);
        for (int i = 0; i < matched.Count; i++)
        {
            Type type = matched[i];
            string xmlKey = "T:" + (type.FullName ?? type.Name).Replace('+', '.');
            xmlDocs.TryGetValue(xmlKey, out string? summary);
            options.Add(new ContentRefOption(ModNamePrefix + type.Name, type.Name, summary));
        }

        return options;
    }

    private static IReadOnlyList<ContentRefOption> ScanModSounds(string assetsRoot)
    {
        if (!Directory.Exists(assetsRoot))
            return Array.Empty<ContentRefOption>();

        // 同名不同扩展名按 .ogg > .wav > .mp3 优先级去重，与 AssetPathResolver 保持一致。
        Dictionary<string, (string RelNoExt, int Priority)> bestByKey = new(StringComparer.OrdinalIgnoreCase);
        Stack<string> pending = new();
        pending.Push(assetsRoot);

        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            string[] subDirs;
            try { subDirs = Directory.GetDirectories(dir); }
            catch { continue; }

            for (int i = 0; i < subDirs.Length; i++)
            {
                string dirName = Path.GetFileName(subDirs[i]);
                if (!IgnoredDirs.Contains(dirName))
                    pending.Push(subDirs[i]);
            }

            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch { continue; }

            for (int i = 0; i < files.Length; i++)
            {
                string file = files[i];
                int priority = GetAudioExtensionPriority(Path.GetExtension(file));
                if (priority < 0)
                    continue;

                string rel = Path.GetRelativePath(assetsRoot, file).Replace('\\', '/');
                int lastDot = rel.LastIndexOf('.');
                if (lastDot <= 0)
                    continue;

                string relNoExt = rel[..lastDot];
                if (!bestByKey.TryGetValue(relNoExt, out (string RelNoExt, int Priority) existing) || priority < existing.Priority)
                    bestByKey[relNoExt] = (relNoExt, priority);
            }
        }

        if (bestByKey.Count == 0)
            return Array.Empty<ContentRefOption>();

        List<string> labels = new(bestByKey.Count);
        foreach ((string relNoExt, _) in bestByKey.Values)
            labels.Add(relNoExt);

        labels.Sort(CompareName);
        List<ContentRefOption> options = new(labels.Count);
        for (int i = 0; i < labels.Count; i++)
        {
            string label = labels[i];
            options.Add(new ContentRefOption(ModAssetsPrefix + label, label));
        }

        return options;
    }

    private static int GetAudioExtensionPriority(string ext)
    {
        if (string.Equals(ext, ".ogg", StringComparison.OrdinalIgnoreCase))
            return 0;
        if (string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase))
            return 1;
        if (string.Equals(ext, ".mp3", StringComparison.OrdinalIgnoreCase))
            return 2;
        return -1;
    }

    private static int CompareName(string a, string b)
    {
        int cmp = StringComparer.OrdinalIgnoreCase.Compare(a, b);
        return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a, b);
    }

    private static Dictionary<string, string> LoadTypeXmlSummaries()
    {
        Dictionary<string, string> summaries = new(StringComparer.Ordinal);
        string? xmlPath = ResolveXmlDocPath();
        if (xmlPath is null)
            return summaries;

        try
        {
            XDocument doc = XDocument.Load(xmlPath, LoadOptions.PreserveWhitespace);
            foreach (XElement memberEl in doc.Descendants("member"))
            {
                string? name = memberEl.Attribute("name")?.Value;
                if (string.IsNullOrWhiteSpace(name) || !name.StartsWith("T:", StringComparison.Ordinal))
                    continue;

                XElement? summaryEl = memberEl.Element("summary");
                if (summaryEl is null)
                    continue;

                StringBuilder sb = new();
                CollectXmlText(summaryEl, sb);
                string? cleaned = NormalizeWhitespace(sb.ToString());
                if (!string.IsNullOrEmpty(cleaned))
                    summaries[name] = cleaned;
            }
        }
        catch
        {
            // XML 文档缺失或损坏时降级为无摘要，不影响引用列表可用性。
        }

        return summaries;
    }

    private static string? ResolveXmlDocPath()
    {
        string assemblyLocation = typeof(SoundRef).Assembly.Location;
        if (!string.IsNullOrWhiteSpace(assemblyLocation))
        {
            string besideAssembly = Path.ChangeExtension(assemblyLocation, ".xml");
            if (File.Exists(besideAssembly))
                return besideAssembly;
        }

        string inBaseDir = Path.Combine(AppContext.BaseDirectory, "Apotheosis.xml");
        return File.Exists(inBaseDir) ? inBaseDir : null;
    }

    private static void CollectXmlText(XElement element, StringBuilder sb)
    {
        foreach (XNode node in element.Nodes())
        {
            if (node is XText text)
            {
                sb.Append(text.Value);
            }
            else if (node is XElement child)
            {
                string local = child.Name.LocalName;
                if (string.Equals(local, "see", StringComparison.Ordinal) || string.Equals(local, "seealso", StringComparison.Ordinal))
                {
                    string? cref = child.Attribute("cref")?.Value;
                    string? langword = child.Attribute("langword")?.Value;
                    if (!string.IsNullOrWhiteSpace(cref))
                        sb.Append(FormatCrefShortName(cref));
                    else if (!string.IsNullOrWhiteSpace(langword))
                        sb.Append(langword);
                    else
                        CollectXmlText(child, sb);
                }
                else
                {
                    CollectXmlText(child, sb);
                }
            }
        }
    }

    private static string FormatCrefShortName(string cref)
    {
        string trimmed = cref.Trim();
        if (trimmed.Length > 2 && trimmed[1] == ':')
            trimmed = trimmed[2..];
        int paren = trimmed.IndexOf('(');
        if (paren >= 0)
            trimmed = trimmed[..paren];
        int lastDot = trimmed.LastIndexOf('.');
        if (lastDot >= 0 && lastDot + 1 < trimmed.Length)
            trimmed = trimmed[(lastDot + 1)..];
        return trimmed;
    }

    private static string? NormalizeWhitespace(string raw)
    {
        StringBuilder sb = new(raw.Length);
        bool prevSpace = false;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0 && !prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }

        if (sb.Length > 0 && sb[^1] == ' ')
            sb.Length--;

        return sb.Length == 0 ? null : sb.ToString();
    }

    private sealed record StaticContentRefs(IReadOnlyList<ContentRefOption> VanillaSounds, IReadOnlyList<ContentRefOption> VanillaProjectiles,
        IReadOnlyList<ContentRefOption> ModProjectiles);
}
