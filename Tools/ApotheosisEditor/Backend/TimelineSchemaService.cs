using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace ApotheosisEditor.Backend;

/// <summary>时间轴目标短键到运行时类型的 Schema 描述。</summary>
public sealed record TimelineTargetSchema(string Key, string TypeName, string FullTypeName);

/// <summary>时间轴事件或窗口节点上的可序列化字段 Schema 描述。</summary>
public sealed record TimelineFieldSchema(string Name, string ValueType, bool Nullable, List<string>? EnumValues, bool HasDefault, JsonElement? DefaultValue, string? Summary);

/// <summary>时间轴多态事件或窗口节点的 Schema 描述。</summary>
public sealed record TimelineNodeSchema(string TypeId, string TypeName, string? TargetFullTypeName, List<string> CompatibleTargets, string? Summary, List<TimelineFieldSchema> Fields);

/// <summary>宿主类型上单个可绑定属性的 Schema 描述。</summary>
public sealed record TimelinePropertyMemberSchema(string Name, string ValueType, bool CanRead, bool CanWrite);

/// <summary>单个宿主类型的可绑定属性集合 Schema 描述。</summary>
public sealed record TimelinePropertyTypeSchema(string TypeName, string FullTypeName, List<TimelinePropertyMemberSchema> Properties);

/// <summary>主 Mod 编译期导出的离线时间轴 Schema 根模型。</summary>
public sealed record TimelineEditorSchema(int Version, List<TimelineTargetSchema> Targets, List<TimelineNodeSchema> Events, List<TimelineNodeSchema> Windows,
    List<TimelinePropertyTypeSchema> Properties);

/// <summary>返回给编辑器的离线时间轴 Schema 状态快照。</summary>
public sealed record TimelineSchemaSnapshot(string Status, string? Message, DateTime? GeneratedAtUtc, TimelineEditorSchema? Schema);

/// <summary>单次时间轴保存校验期间固定的不可变 Schema 校验会话，保证整份文档共享同一快照。</summary>
public sealed class TimelineSchemaValidationSession
{
    private readonly TimelineSchemaService.CachedSchemaState _state;

    internal TimelineSchemaValidationSession(TimelineSchemaService.CachedSchemaState state) => _state = state;

    /// <summary>当前会话绑定的 Schema 状态快照。</summary>
    public TimelineSchemaSnapshot Snapshot => _state.Snapshot;

    /// <summary>依据本次会话固定的 Schema 校验单个事件或窗口节点；Schema 未就绪时跳过多态校验。</summary>
    public void ValidateNode(string trackKind, string? slotId, string? slotTargetType, JsonElement node, List<string> errors, List<string> warnings)
        => TimelineSchemaService.ValidateNodeCore(_state, trackKind, slotId, slotTargetType, node, errors, warnings);
}

/// <summary>负责定位、懒缓存加载主 Mod 编译期生成的时间轴 Schema 并提供多态节点校验的服务。</summary>
public sealed class TimelineSchemaService
{
    /// <summary>Schema 已成功加载并可用。</summary>
    public const string StatusReady = "ready";

    /// <summary>主 Mod 尚未构建，未找到生成的 Schema 文件。</summary>
    public const string StatusNotBuilt = "not_built";

    /// <summary>找到 Schema 文件但读取或解析失败。</summary>
    public const string StatusError = "error";

    /// <summary>源生成器输出的目标文件名。</summary>
    public const string SchemaFileName = "TimelineEditorSchema.g.cs";

    private const string BeginMarkerLine = "// APOTHEOSIS_TIMELINE_SCHEMA_BEGIN";
    private const string EndMarkerLine = "// APOTHEOSIS_TIMELINE_SCHEMA_END";
    private const string GeneratorSubDir = "Apotheosis.Generator.TimelineSchemaGenerator.TimelineSchemaGenerator";
    private const string NotBuiltMessage = "尚未构建主 Mod，未找到 TimelineEditorSchema.g.cs（请先执行 dotnet build Apotheosis.csproj）。";
    private const int TransientRetryDelayMs = 25;

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly object _syncLock = new();
    private readonly string _generatedGeneratorRoot;
    private readonly string _preferredSchemaPath;

    private string? _cachedFilePath;
    private DateTime _cachedWriteTimeUtc;
    private long _cachedFileLength = -1;
    private CachedSchemaState? _cachedState;

    /// <summary>项目根目录绝对路径。</summary>
    public string ProjectRoot { get; }

    /// <summary>使用指定项目根目录初始化时间轴 Schema 服务。</summary>
    public TimelineSchemaService(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ProjectRoot = Path.GetFullPath(projectRoot);
        _generatedGeneratorRoot = Path.Combine(ProjectRoot, "Generated", "Apotheosis.Generator");
        _preferredSchemaPath = Path.Combine(_generatedGeneratorRoot, GeneratorSubDir, SchemaFileName);
    }

    /// <summary>获取当前离线时间轴 Schema 状态快照，按文件时间戳与大小自动懒刷新缓存。</summary>
    public TimelineSchemaSnapshot GetSnapshot() => GetOrLoadState().Snapshot;

    /// <summary>固定一份当前 Schema 快照，供单次时间轴保存校验全程复用。</summary>
    public TimelineSchemaValidationSession BeginValidation() => new(GetOrLoadState());

    /// <summary>依据已就绪的编译期 Schema 校验单个事件或窗口节点；Schema 未就绪时跳过多态校验。</summary>
    public void ValidateNode(string trackKind, string? slotId, string? slotTargetType, JsonElement node, List<string> errors, List<string> warnings)
        => ValidateNodeCore(GetOrLoadState(), trackKind, slotId, slotTargetType, node, errors, warnings);

    internal static void ValidateNodeCore(CachedSchemaState state, string trackKind, string? slotId, string? slotTargetType, JsonElement node,
        List<string> errors, List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(warnings);

        if (!string.Equals(state.Snapshot.Status, StatusReady, StringComparison.Ordinal) || state.EventsById is null || state.WindowsById is null)
            return;

        if (!node.TryGetProperty("$type", out JsonElement typeEl) || typeEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(typeEl.GetString()))
            return;

        string typeId = typeEl.GetString()!;
        string slotLabel = string.IsNullOrWhiteSpace(slotId) ? "<unnamed>" : slotId;
        bool isEvent = string.Equals(trackKind, "event", StringComparison.Ordinal);
        Dictionary<string, IndexedNodeSchema> lookup = isEvent ? state.EventsById : state.WindowsById;
        string kindLabel = isEvent ? "event" : "window";

        if (!lookup.TryGetValue(typeId, out IndexedNodeSchema? indexed))
        {
            errors.Add($"Slot '{slotLabel}' {kindLabel} node uses unregistered $type '{typeId}'.");
            return;
        }

        // 逐项校验节点中已出现且在 Schema 中声明的业务字段。
        foreach (JsonProperty prop in node.EnumerateObject())
        {
            if (prop.NameEquals("$type"))
                continue;
            if (isEvent && prop.NameEquals("t"))
                continue;
            if (!isEvent && (prop.NameEquals("start") || prop.NameEquals("end")))
                continue;

            if (!indexed.FieldsByName.TryGetValue(prop.Name, out TimelineFieldSchema? field))
                continue;

            if (!IsValidFieldValue(prop.Value, field, out string? detail))
                errors.Add($"Slot '{slotLabel}' {kindLabel} '{typeId}' field '{prop.Name}' expects {field.ValueType}: {detail}");
        }

        // 仅当目标约束为空或 System.Object 时视为通用节点；有目标约束但未命中槽位（含 0 命中 TimelineTargets）均记告警。
        bool isUniversal = string.IsNullOrWhiteSpace(indexed.Schema.TargetFullTypeName)
            || string.Equals(indexed.Schema.TargetFullTypeName, "System.Object", StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(slotTargetType) && !isUniversal && !indexed.CompatibleTargets.Contains(slotTargetType))
        {
            string expectedDesc = indexed.Schema.CompatibleTargets.Count > 0
                ? $"[{string.Join(", ", indexed.Schema.CompatibleTargets)}]"
                : $"target '{indexed.Schema.TargetFullTypeName}' (no matching TimelineTargets key)";
            warnings.Add($"Slot '{slotLabel}' (targetType='{slotTargetType}') uses {kindLabel} '{typeId}' which requires {expectedDesc}.");
        }
    }

    private CachedSchemaState GetOrLoadState()
    {
        lock (_syncLock)
        {
            if (!TryResolveSchemaFilePath(out string? filePath, out string? resolveError))
            {
                ResetCacheLocked();
                return resolveError is null ? CachedSchemaState.NotBuilt(NotBuiltMessage) : CachedSchemaState.Error(resolveError, null);
            }

            FileInfo info;
            try
            {
                info = new FileInfo(filePath!);
                if (!info.Exists)
                {
                    ResetCacheLocked();
                    return CachedSchemaState.NotBuilt(NotBuiltMessage);
                }
            }
            catch (Exception ex)
            {
                ResetCacheLocked();
                return CachedSchemaState.Error($"无法读取 Schema 文件元数据：{ex.Message}", null);
            }

            DateTime writeTimeUtc = info.LastWriteTimeUtc;
            long fileLength = info.Length;
            if (_cachedState is not null
                && string.Equals(_cachedFilePath, filePath, StringComparison.OrdinalIgnoreCase)
                && _cachedWriteTimeUtc == writeTimeUtc
                && _cachedFileLength == fileLength)
            {
                return _cachedState;
            }

            CachedSchemaState loaded = LoadFromFileWithRetry(filePath!, writeTimeUtc);
            // 仅缓存 ready 状态；瞬时 IO 或解析错误绝不按 mtime+length 缓存，保证下次调用立即可重读恢复。
            if (string.Equals(loaded.Snapshot.Status, StatusReady, StringComparison.Ordinal))
            {
                _cachedFilePath = filePath;
                _cachedWriteTimeUtc = writeTimeUtc;
                _cachedFileLength = fileLength;
                _cachedState = loaded;
            }
            else
            {
                ResetCacheLocked();
            }

            return loaded;
        }
    }

    private void ResetCacheLocked()
    {
        _cachedFilePath = null;
        _cachedWriteTimeUtc = default;
        _cachedFileLength = -1;
        _cachedState = null;
    }

    private bool TryResolveSchemaFilePath(out string? filePath, out string? error)
    {
        if (File.Exists(_preferredSchemaPath))
        {
            filePath = _preferredSchemaPath;
            error = null;
            return true;
        }

        if (!Directory.Exists(_generatedGeneratorRoot))
        {
            filePath = null;
            error = null;
            return false;
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                string? latestPath = null;
                DateTime latestWriteUtc = DateTime.MinValue;
                foreach (string candidate in Directory.EnumerateFiles(_generatedGeneratorRoot, SchemaFileName, SearchOption.AllDirectories))
                {
                    DateTime writeUtc = File.GetLastWriteTimeUtc(candidate);
                    if (latestPath is null || writeUtc > latestWriteUtc)
                    {
                        latestPath = candidate;
                        latestWriteUtc = writeUtc;
                    }
                }

                filePath = latestPath;
                error = null;
                return latestPath is not null;
            }
            catch (DirectoryNotFoundException)
            {
                filePath = null;
                error = null;
                return false;
            }
            catch (IOException ex) when (attempt == 0)
            {
                _ = ex;
                Thread.Sleep(TransientRetryDelayMs);
            }
            catch (Exception ex)
            {
                filePath = null;
                error = $"扫描 Schema 目录失败：{ex.Message}";
                return false;
            }
        }

        filePath = null;
        error = "扫描 Schema 目录时发生瞬时 IO 冲突。";
        return false;
    }

    private static CachedSchemaState LoadFromFileWithRetry(string filePath, DateTime writeTimeUtc)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                string rawText;
                // 允许与 dotnet build 并发读写，避免编译重建 Generated/ 时产生文件共享冲突。
                using (FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader reader = new(fs, Encoding.UTF8))
                    rawText = reader.ReadToEnd();

                if (!TryExtractSchemaJson(rawText, out string jsonText, out string? extractError))
                    return CachedSchemaState.Error(extractError!, writeTimeUtc);

                TimelineEditorSchema? schema = JsonSerializer.Deserialize<TimelineEditorSchema>(jsonText, ReadJsonOptions);
                if (schema is null)
                    return CachedSchemaState.Error("TimelineEditorSchema JSON 反序列化结果为空。", writeTimeUtc);

                TimelineEditorSchema normalized = new(
                    schema.Version,
                    schema.Targets ?? new List<TimelineTargetSchema>(),
                    schema.Events ?? new List<TimelineNodeSchema>(),
                    schema.Windows ?? new List<TimelineNodeSchema>(),
                    schema.Properties ?? new List<TimelinePropertyTypeSchema>());

                Dictionary<string, IndexedNodeSchema> eventsById = BuildNodeIndex(normalized.Events);
                Dictionary<string, IndexedNodeSchema> windowsById = BuildNodeIndex(normalized.Windows);
                TimelineSchemaSnapshot snapshot = new(StatusReady, null, writeTimeUtc, normalized);
                return new CachedSchemaState(snapshot, eventsById, windowsById);
            }
            catch (FileNotFoundException)
            {
                return CachedSchemaState.NotBuilt(NotBuiltMessage);
            }
            catch (DirectoryNotFoundException)
            {
                return CachedSchemaState.NotBuilt(NotBuiltMessage);
            }
            catch (IOException) when (attempt == 0)
            {
                Thread.Sleep(TransientRetryDelayMs);
            }
            catch (Exception ex)
            {
                return CachedSchemaState.Error($"解析 TimelineEditorSchema 失败：{ex.Message}", writeTimeUtc);
            }
        }

        return CachedSchemaState.Error("读取 TimelineEditorSchema 时发生瞬时 IO 冲突，请重试。", writeTimeUtc);
    }

    private static bool TryExtractSchemaJson(string rawText, out string jsonText, out string? error)
    {
        using StringReader reader = new(rawText);
        StringBuilder sb = new(rawText.Length);
        bool inside = false;
        bool foundEnd = false;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (!inside)
            {
                if (string.Equals(trimmed, BeginMarkerLine, StringComparison.Ordinal))
                    inside = true;
                continue;
            }

            if (string.Equals(trimmed, EndMarkerLine, StringComparison.Ordinal))
            {
                foundEnd = true;
                break;
            }

            string content = StripLeadingLineComment(line);
            sb.Append(content).Append('\n');
        }

        if (!inside || !foundEnd)
        {
            jsonText = string.Empty;
            error = $"Schema 文件缺少标记行 {BeginMarkerLine} / {EndMarkerLine}。";
            return false;
        }

        jsonText = sb.ToString();
        error = null;
        return true;
    }

    private static string StripLeadingLineComment(string line)
    {
        string trimmedStart = line.TrimStart();
        if (trimmedStart.StartsWith("// ", StringComparison.Ordinal))
            return trimmedStart[3..];
        if (trimmedStart.StartsWith("//", StringComparison.Ordinal))
            return trimmedStart[2..];
        return line;
    }

    private static Dictionary<string, IndexedNodeSchema> BuildNodeIndex(List<TimelineNodeSchema> nodes)
    {
        Dictionary<string, IndexedNodeSchema> map = new(nodes.Count, StringComparer.Ordinal);
        for (int i = 0; i < nodes.Count; i++)
        {
            TimelineNodeSchema node = nodes[i];
            if (string.IsNullOrWhiteSpace(node.TypeId) || map.ContainsKey(node.TypeId))
                continue;

            Dictionary<string, TimelineFieldSchema> fieldsByName = new(StringComparer.Ordinal);
            if (node.Fields is not null)
            {
                for (int j = 0; j < node.Fields.Count; j++)
                {
                    TimelineFieldSchema field = node.Fields[j];
                    if (!string.IsNullOrWhiteSpace(field.Name))
                        fieldsByName[field.Name] = field;
                }
            }

            HashSet<string> compatible = new(StringComparer.Ordinal);
            if (node.CompatibleTargets is not null)
            {
                for (int j = 0; j < node.CompatibleTargets.Count; j++)
                    compatible.Add(node.CompatibleTargets[j]);
            }

            map.Add(node.TypeId, new IndexedNodeSchema(node, fieldsByName, compatible));
        }
        return map;
    }

    private static bool IsValidFieldValue(JsonElement value, TimelineFieldSchema field, out string? detail)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            if (field.Nullable)
            {
                detail = null;
                return true;
            }
            detail = "null is not allowed for non-nullable field.";
            return false;
        }

        switch (field.ValueType)
        {
            case "bool":
                if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) { detail = null; return true; }
                detail = $"got {value.ValueKind}.";
                return false;

            case "byte":
                if (value.ValueKind == JsonValueKind.Number && value.TryGetByte(out _)) { detail = null; return true; }
                detail = $"expected integer in 0..255, got '{value.GetRawText()}'.";
                return false;

            case "short":
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt16(out _)) { detail = null; return true; }
                detail = $"expected 16-bit integer, got '{value.GetRawText()}'.";
                return false;

            case "ushort":
                if (value.ValueKind == JsonValueKind.Number && value.TryGetUInt16(out _)) { detail = null; return true; }
                detail = $"expected unsigned 16-bit integer, got '{value.GetRawText()}'.";
                return false;

            case "int":
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _)) { detail = null; return true; }
                detail = $"expected 32-bit integer, got '{value.GetRawText()}'.";
                return false;

            case "float":
                if (value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out float f) && float.IsFinite(f)) { detail = null; return true; }
                detail = $"expected finite number, got '{value.GetRawText()}'.";
                return false;

            case "double":
                if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double d) && double.IsFinite(d)) { detail = null; return true; }
                detail = $"expected finite number, got '{value.GetRawText()}'.";
                return false;

            case "string":
                if (value.ValueKind == JsonValueKind.String) { detail = null; return true; }
                detail = $"got {value.ValueKind}.";
                return false;

            case "vec2":
                return ValidateFiniteNumberArray(value, 2, out detail);

            case "vec3":
                return ValidateFiniteNumberArray(value, 3, out detail);

            case "vec4":
                return ValidateFiniteNumberArray(value, 4, out detail);

            case "color":
                return ValidateColorValue(value, out detail);

            case "enum":
                return ValidateEnumValue(value, field.EnumValues, out detail);

            case "json":
                detail = null;
                return true;

            default:
                detail = null;
                return true;
        }
    }

    private static bool ValidateFiniteNumberArray(JsonElement value, int expectedLen, out string? detail)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != expectedLen)
        {
            detail = $"expected array of {expectedLen} finite numbers, got '{value.GetRawText()}'.";
            return false;
        }

        foreach (JsonElement elem in value.EnumerateArray())
        {
            if (elem.ValueKind != JsonValueKind.Number || !elem.TryGetSingle(out float f) || !float.IsFinite(f))
            {
                detail = $"array element '{elem.GetRawText()}' is not a finite number.";
                return false;
            }
        }

        detail = null;
        return true;
    }

    private static bool ValidateColorValue(JsonElement value, out string? detail)
    {
        // 与 Runtime JsonPrimitives.ReadColor 严格对齐：只接受 4 字节整数数组 [r, g, b, a]，拒绝 hex 字符串。
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 4)
        {
            detail = $"expected RGBA array of 4 integers (0..255), got '{value.GetRawText()}'.";
            return false;
        }

        foreach (JsonElement elem in value.EnumerateArray())
        {
            if (elem.ValueKind != JsonValueKind.Number || !elem.TryGetByte(out _))
            {
                detail = $"RGBA channel '{elem.GetRawText()}' must be an integer in 0..255.";
                return false;
            }
        }

        detail = null;
        return true;
    }

    private static bool ValidateEnumValue(JsonElement value, List<string>? enumValues, out string? detail)
    {
        // 与 Runtime SerializationCodeEmitter 严格对齐：只接受合法枚举名字符串，拒绝数字枚举值。
        if (value.ValueKind != JsonValueKind.String)
        {
            detail = $"expected enum member name string, got {value.ValueKind}.";
            return false;
        }

        string? text = value.GetString();
        if (!string.IsNullOrEmpty(text) && enumValues is not null)
        {
            for (int i = 0; i < enumValues.Count; i++)
            {
                if (string.Equals(enumValues[i], text, StringComparison.OrdinalIgnoreCase))
                {
                    detail = null;
                    return true;
                }
            }
        }

        string allowed = enumValues is not null && enumValues.Count > 0 ? string.Join(", ", enumValues) : "<none>";
        detail = $"unknown enum value '{text}' (allowed: {allowed}).";
        return false;
    }

    internal sealed record IndexedNodeSchema(TimelineNodeSchema Schema, Dictionary<string, TimelineFieldSchema> FieldsByName, HashSet<string> CompatibleTargets);

    internal sealed record CachedSchemaState(TimelineSchemaSnapshot Snapshot, Dictionary<string, IndexedNodeSchema>? EventsById,
        Dictionary<string, IndexedNodeSchema>? WindowsById)
    {
        public static CachedSchemaState NotBuilt(string message)
            => new(new TimelineSchemaSnapshot(StatusNotBuilt, message, null, null), null, null);

        public static CachedSchemaState Error(string message, DateTime? generatedAtUtc)
            => new(new TimelineSchemaSnapshot(StatusError, message, generatedAtUtc, null), null, null);
    }
}
