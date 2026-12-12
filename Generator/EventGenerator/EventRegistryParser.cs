using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Apotheosis.Generator.AssetPathGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Apotheosis.Generator.EventGenerator;

internal readonly record struct RegistryEntry
{
    public ushort Id { get; }
    public string Value { get; }
    public bool IsDiscarded { get; }
    public TextSpan Span { get; }
    public LinePositionSpan LineSpan { get; }

    public RegistryEntry(ushort id, string value, bool isDiscarded, TextSpan span, LinePositionSpan lineSpan)
    {
        Id = id;
        Value = value;
        IsDiscarded = isDiscarded;
        Span = span;
        LineSpan = lineSpan;
    }
}

internal readonly record struct RegistryError
{
    public string Message { get; }
    public TextSpan Span { get; }
    public LinePositionSpan LineSpan { get; }

    public RegistryError(string message, TextSpan span, LinePositionSpan lineSpan)
    {
        Message = message;
        Span = span;
        LineSpan = lineSpan;
    }
}

internal readonly record struct ParsedEventRegistry
{
    public string FilePath { get; }
    public ushort MaxEventCount { get; }
    public EquatableArray<RegistryEntry> Entries { get; }
    public EquatableArray<RegistryError> Errors { get; }

    public ParsedEventRegistry(
        string filePath,
        ushort maxEventCount,
        EquatableArray<RegistryEntry> entries,
        EquatableArray<RegistryError> errors)
    {
        FilePath = filePath;
        MaxEventCount = maxEventCount;
        Entries = entries;
        Errors = errors;
    }
}

internal static class EventRegistryParser
{
    public const string DiscardedToken = "DISCARDED";
    private const string MaxEventCountKey = "MaxEventCount";

    public static bool IsEventRegistryPath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        string normalized = path.Replace('\\', '/');
        return normalized.EndsWith("/Runtime/Events/EventRegistry.txt", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "Runtime/Events/EventRegistry.txt", StringComparison.OrdinalIgnoreCase);
    }

    public static ParsedEventRegistry Parse(string filePath, SourceText? text)
    {
        var entries = ImmutableArray.CreateBuilder<RegistryEntry>();
        var errors = ImmutableArray.CreateBuilder<RegistryError>();

        if (text is null)
        {
            errors.Add(new RegistryError(
                "无法读取 Runtime/Events/EventRegistry.txt 的文本内容。",
                default,
                new LinePositionSpan(LinePosition.Zero, LinePosition.Zero)));
            return new ParsedEventRegistry(
                filePath,
                0,
                EquatableArray<RegistryEntry>.Empty,
                new EquatableArray<RegistryError>(errors.ToImmutable()));
        }

        bool seenMaxEventCount = false;
        ushort maxEventCount = 0;
        TextSpan maxEventCountSpan = default;
        LinePositionSpan maxEventCountLineSpan = new(LinePosition.Zero, LinePosition.Zero);
        ushort maxSeenId = 0;
        var seenIds = new HashSet<ushort>();
        var seenActiveTypes = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < text.Lines.Count; i++)
        {
            int lineNumber = i + 1;
            TextLine textLine = text.Lines[i];
            TextSpan lineSpan = textLine.Span;
            LinePositionSpan linePositionSpan = text.Lines.GetLinePositionSpan(lineSpan);
            string rawLine = textLine.ToString();
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
            {
                continue;
            }

            int eqIndex = trimmed.IndexOf('=');
            if (eqIndex <= 0 || eqIndex == trimmed.Length - 1)
            {
                errors.Add(new RegistryError($"第 {lineNumber} 行格式无效：'{trimmed}'。", lineSpan, linePositionSpan));
                continue;
            }

            string left = trimmed.Substring(0, eqIndex).Trim();
            string right = trimmed.Substring(eqIndex + 1).Trim();
            if (left.Length == 0 || right.Length == 0)
            {
                errors.Add(new RegistryError($"第 {lineNumber} 行键值不能为空。", lineSpan, linePositionSpan));
                continue;
            }

            if (string.Equals(left, MaxEventCountKey, StringComparison.Ordinal))
            {
                if (seenMaxEventCount)
                {
                    errors.Add(new RegistryError($"第 {lineNumber} 行重复声明 MaxEventCount。", lineSpan, linePositionSpan));
                    continue;
                }

                if (!ushort.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out ushort parsedMax))
                {
                    errors.Add(new RegistryError($"第 {lineNumber} 行 MaxEventCount 值无效：'{right}'，必须为 0..{ushort.MaxValue} 的整数。", lineSpan, linePositionSpan));
                    continue;
                }

                maxEventCount = parsedMax;
                maxEventCountSpan = lineSpan;
                maxEventCountLineSpan = linePositionSpan;
                seenMaxEventCount = true;
                continue;
            }

            if (!ushort.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out ushort id) || id == 0)
            {
                errors.Add(new RegistryError($"第 {lineNumber} 行事件 ID 无效：'{left}'，必须为 1..{ushort.MaxValue}。", lineSpan, linePositionSpan));
                continue;
            }

            if (!seenIds.Add(id))
            {
                errors.Add(new RegistryError($"第 {lineNumber} 行事件 ID 重复：{id}。", lineSpan, linePositionSpan));
                continue;
            }

            if (id > maxSeenId)
            {
                maxSeenId = id;
            }

            if (string.Equals(right, DiscardedToken, StringComparison.Ordinal))
            {
                entries.Add(new RegistryEntry(id, DiscardedToken, true, lineSpan, linePositionSpan));
                continue;
            }

            if (!IsValidDottedTypeName(right))
            {
                errors.Add(new RegistryError($"第 {lineNumber} 行事件类型名格式无效：'{right}'。", lineSpan, linePositionSpan));
                continue;
            }

            if (!seenActiveTypes.Add(right))
            {
                errors.Add(new RegistryError($"第 {lineNumber} 行活跃事件类型重复登记：'{right}'。", lineSpan, linePositionSpan));
                continue;
            }

            entries.Add(new RegistryEntry(id, right, false, lineSpan, linePositionSpan));
        }

        if (!seenMaxEventCount)
        {
            TextSpan firstSpan = text.Lines.Count > 0 ? text.Lines[0].Span : default;
            LinePositionSpan firstLineSpan = text.Lines.Count > 0
                ? text.Lines.GetLinePositionSpan(firstSpan)
                : new LinePositionSpan(LinePosition.Zero, LinePosition.Zero);
            errors.Add(new RegistryError("缺少 MaxEventCount 声明。", firstSpan, firstLineSpan));
        }
        else if (maxEventCount < maxSeenId)
        {
            errors.Add(new RegistryError(
                $"MaxEventCount ({maxEventCount}) 小于清单中最大事件 ID ({maxSeenId})。",
                maxEventCountSpan,
                maxEventCountLineSpan));
        }

        return new ParsedEventRegistry(
            filePath,
            maxEventCount,
            new EquatableArray<RegistryEntry>(entries.ToImmutable()),
            new EquatableArray<RegistryError>(errors.ToImmutable()));
    }

    public static Location CreateLocation(string filePath, TextSpan span, LinePositionSpan lineSpan)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return Location.None;
        }

        return Location.Create(filePath, span, lineSpan);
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
}
