using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Apotheosis.EventTools;

internal sealed class EventRegistryEntry
{
    public ushort Id { get; }
    public string Value { get; set; }
    public bool IsDiscarded
    {
        get
        {
            return string.Equals(Value, EventRegistryFile.DiscardedToken, StringComparison.Ordinal);
        }
    }

    public EventRegistryEntry(ushort id, string value)
    {
        Id = id;
        Value = value;
    }
}

internal static class EventRegistryFile
{
    public const string DiscardedToken = "DISCARDED";
    private const string MaxEventCountKey = "MaxEventCount";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// 读取、校验并幂等同步 EventRegistry.txt；内容未变化时不执行写盘。
    /// </summary>
    public static bool TrySync(string registryPath, IReadOnlyList<string> activeEvents, out bool fileWritten, out string? errorMessage)
    {
        fileWritten = false;
        errorMessage = null;

        bool fileExists = File.Exists(registryPath);
        string existingText = fileExists ? File.ReadAllText(registryPath, Encoding.UTF8) : string.Empty;
        string lineEnding = existingText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        int maxEventCount = 0;
        var entries = new List<EventRegistryEntry>();

        if (fileExists)
        {
            if (!TryParse(existingText, registryPath, out maxEventCount, out entries, out errorMessage))
            {
                return false;
            }
        }

        var activeSet = new HashSet<string>(activeEvents, StringComparer.Ordinal);
        var existingActiveNames = new HashSet<string>(StringComparer.Ordinal);
        bool hasSemanticChange = !fileExists;

        for (int i = 0; i < entries.Count; i++)
        {
            EventRegistryEntry entry = entries[i];
            if (entry.IsDiscarded)
            {
                continue;
            }

            if (!activeSet.Contains(entry.Value))
            {
                entry.Value = DiscardedToken;
                hasSemanticChange = true;
            }
            else
            {
                existingActiveNames.Add(entry.Value);
            }
        }

        for (int i = 0; i < activeEvents.Count; i++)
        {
            string fullTypeName = activeEvents[i];
            if (existingActiveNames.Contains(fullTypeName))
            {
                continue;
            }

            if (maxEventCount >= ushort.MaxValue)
            {
                errorMessage = $"{registryPath}(1,1): error APOEV006: 事件数量超出 ushort 上限 ({ushort.MaxValue})，无法为 '{fullTypeName}' 分配新 ID。";
                return false;
            }

            maxEventCount++;
            entries.Add(new EventRegistryEntry((ushort)maxEventCount, fullTypeName));
            existingActiveNames.Add(fullTypeName);
            hasSemanticChange = true;
        }

        if (fileExists && !hasSemanticChange)
        {
            return true;
        }

        entries.Sort(static (left, right) => left.Id.CompareTo(right.Id));

        string formatted = Format(maxEventCount, entries, lineEnding);
        if (fileExists && string.Equals(existingText, formatted, StringComparison.Ordinal))
        {
            return true;
        }

        string? parentDir = Path.GetDirectoryName(registryPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        File.WriteAllText(registryPath, formatted, Utf8NoBom);
        fileWritten = true;
        return true;
    }

    private static bool TryParse(
        string content,
        string registryPath,
        out int maxEventCount,
        out List<EventRegistryEntry> entries,
        out string? errorMessage)
    {
        maxEventCount = 0;
        entries = new List<EventRegistryEntry>();
        errorMessage = null;

        bool seenMaxEventCount = false;
        int maxEventCountLine = 1;
        int maxSeenId = 0;
        var seenIds = new HashSet<ushort>();
        var seenActiveTypes = new HashSet<string>(StringComparer.Ordinal);

        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            int lineNumber = i + 1;
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            int eqIndex = trimmed.IndexOf('=');
            if (eqIndex <= 0 || eqIndex == trimmed.Length - 1)
            {
                errorMessage = $"{registryPath}({lineNumber},1): error APOEV002: EventRegistry.txt 第 {lineNumber} 行格式无效：'{trimmed}'。";
                return false;
            }

            string left = trimmed.Substring(0, eqIndex).Trim();
            string right = trimmed.Substring(eqIndex + 1).Trim();
            if (left.Length == 0 || right.Length == 0)
            {
                errorMessage = $"{registryPath}({lineNumber},1): error APOEV002: EventRegistry.txt 第 {lineNumber} 行键值不能为空。";
                return false;
            }

            if (string.Equals(left, MaxEventCountKey, StringComparison.Ordinal))
            {
                if (seenMaxEventCount)
                {
                    errorMessage = $"{registryPath}({lineNumber},1): error APOEV003: EventRegistry.txt 重复声明 MaxEventCount。";
                    return false;
                }

                if (!int.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedMax) || parsedMax < 0 || parsedMax > ushort.MaxValue)
                {
                    errorMessage = $"{registryPath}({lineNumber},1): error APOEV003: MaxEventCount 值无效：'{right}'，必须为 0..{ushort.MaxValue} 的整数。";
                    return false;
                }

                maxEventCount = parsedMax;
                maxEventCountLine = lineNumber;
                seenMaxEventCount = true;
                continue;
            }

            if (!ushort.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out ushort id) || id == 0)
            {
                errorMessage = $"{registryPath}({lineNumber},1): error APOEV004: 第 {lineNumber} 行事件 ID 无效：'{left}'，必须为 1..{ushort.MaxValue}。";
                return false;
            }

            if (!seenIds.Add(id))
            {
                errorMessage = $"{registryPath}({lineNumber},1): error APOEV005: 第 {lineNumber} 行事件 ID 重复：{id}。";
                return false;
            }

            if (id > maxSeenId)
            {
                maxSeenId = id;
            }

            if (string.Equals(right, DiscardedToken, StringComparison.Ordinal))
            {
                entries.Add(new EventRegistryEntry(id, DiscardedToken));
                continue;
            }

            if (!IsValidDottedTypeName(right))
            {
                errorMessage = $"{registryPath}({lineNumber},1): error APOEV002: 第 {lineNumber} 行类型名格式无效：'{right}'。";
                return false;
            }

            if (!seenActiveTypes.Add(right))
            {
                errorMessage = $"{registryPath}({lineNumber},1): error APOEV005: 第 {lineNumber} 行活跃事件类型重复登记：'{right}'。";
                return false;
            }

            entries.Add(new EventRegistryEntry(id, right));
        }

        if (!seenMaxEventCount)
        {
            errorMessage = $"{registryPath}(1,1): error APOEV003: EventRegistry.txt 缺少 MaxEventCount 声明。";
            return false;
        }

        if (maxEventCount < maxSeenId)
        {
            errorMessage = $"{registryPath}({maxEventCountLine},1): error APOEV003: MaxEventCount ({maxEventCount}) 小于清单中最大事件 ID ({maxSeenId})。";
            return false;
        }

        return true;
    }

    private static bool IsValidDottedTypeName(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        string[] segments = value.Split('.');
        for (int i = 0; i < segments.Length; i++)
        {
            if (!SyntaxFacts.IsValidIdentifier(segments[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string Format(int maxEventCount, List<EventRegistryEntry> entries, string lineEnding)
    {
        var sb = new StringBuilder();
        sb.Append("# Apotheosis Event Registry (auto-synced by PrepareEvents before build)").Append(lineEnding);
        sb.Append("# Format: <id> = <FullTypeName | DISCARDED>").Append(lineEnding);
        sb.Append(MaxEventCountKey).Append(" = ").Append(maxEventCount.ToString(CultureInfo.InvariantCulture)).Append(lineEnding);

        for (int i = 0; i < entries.Count; i++)
        {
            EventRegistryEntry entry = entries[i];
            sb.Append(entry.Id.ToString(CultureInfo.InvariantCulture)).Append(" = ").Append(entry.Value).Append(lineEnding);
        }

        return sb.ToString();
    }
}
