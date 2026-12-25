using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Curves;
using Apotheosis.Runtime.Animation.Serialization;
using Apotheosis.Runtime.Animation.Skeleton;
using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace ApotheosisEditor.Backend;

/// <summary>工作区根目录信息。</summary>
public sealed record WorkspaceInfo(string ProjectRoot, string AssetsRoot);

/// <summary>资产目录树节点。</summary>
public sealed record AssetTreeNode(string Name, string Path, string Kind,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<AssetTreeNode>? Children = null);

/// <summary>已读取或新建的资产文件内容。</summary>
public sealed record AssetDocument(string Path, string Kind, JsonElement Json, string RawText);

/// <summary>负责安全读写、校验与管理 <c>Assets/</c> 下动画相关资产的服务。</summary>
public sealed class AssetService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonDocumentOptions ParseOpts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly StringComparison PathCmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".vs", ".idea", "node_modules" };
    private readonly string _assetsRootPrefix;

    /// <summary>项目根目录绝对路径。</summary>
    public string ProjectRoot { get; }
    /// <summary>资产根目录绝对路径。</summary>
    public string AssetsRoot { get; }
    /// <summary>关联的离线时间轴 Schema 服务。</summary>
    public TimelineSchemaService TimelineSchema { get; }

    /// <summary>使用指定项目根目录初始化资产服务。</summary>
    public AssetService(string projectRoot, TimelineSchemaService? timelineSchema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ProjectRoot = Path.GetFullPath(projectRoot);
        AssetsRoot = Path.GetFullPath(Path.Combine(ProjectRoot, "Assets"));
        _assetsRootPrefix = Path.EndsInDirectorySeparator(AssetsRoot) ? AssetsRoot : AssetsRoot + Path.DirectorySeparatorChar;
        TimelineSchema = timelineSchema ?? new TimelineSchemaService(ProjectRoot);
    }

    /// <summary>返回工作区与资产根目录路径。</summary>
    public WorkspaceInfo GetWorkspaceInfo() => new(ProjectRoot, AssetsRoot);

    /// <summary>扫描 <c>Assets/</c> 目录树并返回目录及 <c>.skel</c>/<c>.anim</c>/<c>.timeline</c> 文件。</summary>
    public AssetTreeNode ListTree()
    {
        List<AssetTreeNode> children = new();
        if (Directory.Exists(AssetsRoot)) ScanDirectory(AssetsRoot, children);
        return new AssetTreeNode("Assets", string.Empty, "dir", children);
    }

    /// <summary>读取指定资产文件并校验合法 JSON。</summary>
    public AssetDocument ReadFile(string relativePath)
    {
        string full = ResolveSafePath(relativePath);
        if (!File.Exists(full)) throw new FileNotFoundException($"Asset file not found: '{relativePath}'.");
        string kind = RequireKind(full);
        string raw = File.ReadAllText(full, Encoding.UTF8).TrimStart('\uFEFF');
        using JsonDocument doc = JsonDocument.Parse(raw, ParseOpts);
        return new AssetDocument(ToRelPath(full), kind, doc.RootElement.Clone(), raw);
    }

    /// <summary>校验资产合法性后以缩进 UTF-8（无 BOM）原子落盘原始 JSON。</summary>
    public object WriteFile(string relativePath, JsonElement payload)
    {
        string full = ResolveSafePath(relativePath);
        string kind = RequireKind(full);
        string raw = payload.ValueKind switch
        {
            JsonValueKind.Object => payload.GetRawText(),
            JsonValueKind.String => payload.GetString() ?? throw new InvalidDataException("Payload string cannot be null."),
            _ => throw new InvalidDataException("Expected 'json' payload to be a JSON object or string."),
        };
        using JsonDocument doc = JsonDocument.Parse(raw, ParseOpts);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Asset JSON root must be a JSON object.");

        List<string> warnings = ValidateAsset(kind, raw, doc.RootElement);
        // 校验后直接写出前端原始 JSON，避免 C# 重序列化抹除多态节点或自定义扩展字段。
        string formatted = FormatIndentedJson(doc.RootElement);
        WriteTextAtomic(full, formatted);
        return new { path = ToRelPath(full), kind, bytesWritten = Utf8NoBom.GetByteCount(formatted), warnings };
    }

    /// <summary>按指定类型与模板创建新资产文件并原子落盘。</summary>
    public AssetDocument CreateAsset(string relativePath, string kind, string? template)
    {
        string normKind = NormalizeKind(kind);
        string ext = "." + normKind;
        string trimmed = (relativePath ?? string.Empty).Trim();
        string full = ResolveSafePath(trimmed.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? trimmed : trimmed + ext);
        if (File.Exists(full)) throw new IOException($"Asset already exists: '{ToRelPath(full)}'.");

        string json = BuildTemplateJson(normKind, Path.GetFileNameWithoutExtension(full), string.IsNullOrWhiteSpace(template) ? "empty" : template.Trim());
        WriteTextAtomic(full, json);
        using JsonDocument doc = JsonDocument.Parse(json, ParseOpts);
        return new AssetDocument(ToRelPath(full), normKind, doc.RootElement.Clone(), json);
    }

    /// <summary>删除指定的资产文件（仅限白名单扩展名）。</summary>
    public object DeleteFile(string relativePath)
    {
        string full = ResolveSafePath(relativePath);
        _ = RequireKind(full);
        if (!File.Exists(full)) throw new FileNotFoundException($"Asset file not found: '{relativePath}'.");
        File.Delete(full);
        return new { path = ToRelPath(full), deleted = true };
    }

    /// <summary>重命名或移动指定资产文件（严格限制在 <c>Assets/</c> 内且不允许跨扩展名）。</summary>
    public object RenameFile(string oldRelativePath, string newRelativePath)
    {
        string oldFull = ResolveSafePath(oldRelativePath);
        string newFull = ResolveSafePath(newRelativePath);
        string oldKind = RequireKind(oldFull);
        string newKind = RequireKind(newFull);
        if (!string.Equals(oldKind, newKind, StringComparison.Ordinal))
            throw new InvalidDataException($"Cannot rename asset across different extensions: '.{oldKind}' to '.{newKind}'.");
        if (!File.Exists(oldFull)) throw new FileNotFoundException($"Asset file not found: '{oldRelativePath}'.");
        if (!string.Equals(oldFull, newFull, PathCmp) && File.Exists(newFull)) throw new IOException($"Target asset already exists: '{ToRelPath(newFull)}'.");
        if (Path.GetDirectoryName(newFull) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        File.Move(oldFull, newFull);
        return new { oldPath = ToRelPath(oldFull), newPath = ToRelPath(newFull) };
    }

    private void ScanDirectory(string dirPath, List<AssetTreeNode> output)
    {
        string[] subDirs = Directory.GetDirectories(dirPath);
        Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < subDirs.Length; i++)
        {
            string name = Path.GetFileName(subDirs[i]);
            if (IgnoredDirs.Contains(name)) continue;
            List<AssetTreeNode> children = new();
            ScanDirectory(subDirs[i], children);
            output.Add(new AssetTreeNode(name, ToRelPath(subDirs[i]), "dir", children));
        }

        string[] files = Directory.GetFiles(dirPath);
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < files.Length; i++)
        {
            if (TryGetKind(files[i], out string kind))
                output.Add(new AssetTreeNode(Path.GetFileName(files[i]), ToRelPath(files[i]), kind));
        }
    }

    private string ResolveSafePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) throw new ArgumentException("Asset path cannot be empty.", nameof(relativePath));
        string trimmed = relativePath.Trim();
        if (Path.IsPathRooted(trimmed) || trimmed.Contains('\0')) throw new UnauthorizedAccessException($"Path must be relative to Assets/: '{relativePath}'.");

        // 统一分隔符并剥离可选前导 "./" 与重复 "Assets/" 前缀，兼容无前缀相对路径与标准 "Assets/..." 资产键且避免 Assets/Assets/...。
        string candidate = trimmed.Replace('\\', '/');
        while (true)
        {
            if (candidate.StartsWith("./", StringComparison.Ordinal))
                candidate = candidate[2..].TrimStart('/');
            else if (candidate.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                candidate = candidate["Assets/".Length..].TrimStart('/');
            else
                break;
        }
        if (string.IsNullOrWhiteSpace(candidate))
            throw new ArgumentException("Asset path cannot be empty.", nameof(relativePath));

        // 剥离前缀后再次拦截绝对路径，并以带尾分隔符的 AssetsRoot 前缀拦截路径穿越与同前缀兄弟目录（如 Assets2/）。
        string normalized = candidate.Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized)) throw new UnauthorizedAccessException($"Path must be relative to Assets/: '{relativePath}'.");
        string combined = Path.GetFullPath(Path.Combine(AssetsRoot, normalized));
        if (!combined.StartsWith(_assetsRootPrefix, PathCmp)) throw new UnauthorizedAccessException($"Path escapes Assets directory: '{relativePath}'.");
        return combined;
    }

    private string ToRelPath(string fullPath) => Path.GetRelativePath(AssetsRoot, fullPath).Replace('\\', '/');

    private List<string> ValidateAsset(string kind, string rawJson, JsonElement root)
    {
        EditorCodecs.EnsureRegistered();
        if (kind == "skel")
        {
            SkeletonData data = JsonSerialization.FromJson<SkeletonData>(rawJson);
            data.ToAsset();
            return new List<string>();
        }
        if (kind == "anim")
        {
            _ = JsonSerialization.FromJson<AnimationClip>(rawJson);
            return new List<string>();
        }
        if (kind == "timeline")
            return ValidateTimeline(rawJson, root);
        throw new InvalidDataException($"Unsupported asset kind '{kind}'.");
    }

    private List<string> ValidateTimeline(string rawJson, JsonElement root)
    {
        List<string> warnings = new();
        // 单次保存固定同一份 Schema 快照贯穿整份文档，避免逐节点重查磁盘或跨节点快照漂移。
        TimelineSchemaValidationSession schemaSession = TimelineSchema.BeginValidation();
        try
        {
            _ = JsonSerialization.FromJson<TimelineData>(rawJson);
            ValidateTimelineNodesWithSchema(root, schemaSession, warnings);
        }
        catch (InvalidDataException ex) when (IsUnknownTimelineNodePolymorphicError(ex))
        {
            // 仅因未注册 Event/Window 多态类型抛错时降级：先对节点做结构与 Schema 校验，其余轨道仍走运行时强校验。
            string sanitized = ValidateAndFilterUnknownTimelineNodes(root, schemaSession, warnings);
            _ = JsonSerialization.FromJson<TimelineData>(sanitized);
        }
        return warnings;
    }

    private static bool IsUnknownTimelineNodePolymorphicError(InvalidDataException ex)
        => ex.Message.Contains("Unknown polymorphic type id", StringComparison.Ordinal)
            && (ex.Message.Contains("'TimelineEvent'", StringComparison.Ordinal) || ex.Message.Contains("'TimelineWindow'", StringComparison.Ordinal));

    private static void ValidateTimelineNodesWithSchema(JsonElement root, TimelineSchemaValidationSession schemaSession, List<string> warnings)
    {
        if (!root.TryGetProperty("slots", out JsonElement slotsEl) || slotsEl.ValueKind != JsonValueKind.Array)
            return;

        List<string> schemaErrors = new();
        foreach (JsonElement slot in slotsEl.EnumerateArray())
        {
            if (slot.ValueKind != JsonValueKind.Object)
                continue;
            string? slotId = ReadOptionalStringProp(slot, "slotId");
            string? slotTargetType = ReadOptionalStringProp(slot, "targetType");
            if (!slot.TryGetProperty("tracks", out JsonElement tracksEl) || tracksEl.ValueKind != JsonValueKind.Array)
                continue;

            foreach (JsonElement track in tracksEl.EnumerateArray())
            {
                if (track.ValueKind != JsonValueKind.Object
                    || !track.TryGetProperty("kind", out JsonElement kindEl) || kindEl.ValueKind != JsonValueKind.String)
                {
                    continue;
                }
                string? trackKind = kindEl.GetString();
                if (trackKind is not ("event" or "window"))
                    continue;

                string listProp = trackKind == "event" ? "events" : "windows";
                if (!track.TryGetProperty(listProp, out JsonElement listEl) || listEl.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (JsonElement item in listEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                        schemaSession.ValidateNode(trackKind, slotId, slotTargetType, item, schemaErrors, warnings);
                }
            }
        }

        if (schemaErrors.Count > 0)
            throw new InvalidDataException(string.Join(" ", schemaErrors));
    }

    private static string ValidateAndFilterUnknownTimelineNodes(JsonElement root, TimelineSchemaValidationSession schemaSession, List<string> warnings)
    {
        List<string> schemaErrors = new();
        ArrayBufferWriter<byte> buf = new();
        using (Utf8JsonWriter w = new(buf, JsonPrimitives.CreateWriterOptions(indented: false)))
        {
            w.WriteStartObject();
            foreach (JsonProperty prop in root.EnumerateObject())
            {
                if (prop.NameEquals("slots") && prop.Value.ValueKind == JsonValueKind.Array)
                {
                    w.WritePropertyName(prop.Name);
                    w.WriteStartArray();
                    foreach (JsonElement slot in prop.Value.EnumerateArray())
                        WriteValidatedSlot(w, slot, schemaSession, schemaErrors, warnings);
                    w.WriteEndArray();
                }
                else prop.WriteTo(w);
            }
            w.WriteEndObject();
        }

        if (schemaErrors.Count > 0)
            throw new InvalidDataException(string.Join(" ", schemaErrors));

        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    private static void WriteValidatedSlot(Utf8JsonWriter w, JsonElement slot, TimelineSchemaValidationSession schemaSession,
        List<string> schemaErrors, List<string> warnings)
    {
        if (slot.ValueKind != JsonValueKind.Object) { slot.WriteTo(w); return; }
        string? slotId = ReadOptionalStringProp(slot, "slotId");
        string? slotTargetType = ReadOptionalStringProp(slot, "targetType");
        w.WriteStartObject();
        foreach (JsonProperty prop in slot.EnumerateObject())
        {
            if (prop.NameEquals("tracks") && prop.Value.ValueKind == JsonValueKind.Array)
            {
                w.WritePropertyName(prop.Name);
                w.WriteStartArray();
                foreach (JsonElement track in prop.Value.EnumerateArray())
                    WriteValidatedTrack(w, track, slotId, slotTargetType, schemaSession, schemaErrors, warnings);
                w.WriteEndArray();
            }
            else prop.WriteTo(w);
        }
        w.WriteEndObject();
    }

    private static void WriteValidatedTrack(Utf8JsonWriter w, JsonElement track, string? slotId, string? slotTargetType,
        TimelineSchemaValidationSession schemaSession, List<string> schemaErrors, List<string> warnings)
    {
        if (track.ValueKind != JsonValueKind.Object
            || !track.TryGetProperty("kind", out JsonElement kindEl) || kindEl.ValueKind != JsonValueKind.String)
        {
            track.WriteTo(w);
            return;
        }
        string? trackKind = kindEl.GetString();
        if (trackKind is not ("event" or "window")) { track.WriteTo(w); return; }

        string listProp = trackKind == "event" ? "events" : "windows";
        w.WriteStartObject();
        foreach (JsonProperty prop in track.EnumerateObject())
        {
            if (!prop.NameEquals(listProp)) { prop.WriteTo(w); continue; }
            if (prop.Value.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"Timeline {trackKind} track property '{listProp}' must be a JSON array.");

            w.WritePropertyName(prop.Name);
            w.WriteStartArray();
            foreach (JsonElement item in prop.Value.EnumerateArray())
            {
                if (trackKind == "event")
                {
                    string typeId = ValidateEventNodeStructure(item);
                    schemaSession.ValidateNode("event", slotId, slotTargetType, item, schemaErrors, warnings);
                    if (JsonPolymorphicRegistry<TimelineEvent>.TryGet(typeId, out _)) item.WriteTo(w);
                }
                else
                {
                    string typeId = ValidateWindowNodeStructure(item);
                    schemaSession.ValidateNode("window", slotId, slotTargetType, item, schemaErrors, warnings);
                    if (JsonPolymorphicRegistry<TimelineWindow>.TryGet(typeId, out _)) item.WriteTo(w);
                }
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static string? ReadOptionalStringProp(JsonElement obj, string name)
        => obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static string ValidateEventNodeStructure(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Timeline event node must be a JSON object.");
        string typeId = RequireNodeTypeId(node, "TimelineEvent");
        _ = RequireFiniteNumber(node, "t", "TimelineEvent");
        return typeId;
    }

    private static string ValidateWindowNodeStructure(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Timeline window node must be a JSON object.");
        string typeId = RequireNodeTypeId(node, "TimelineWindow");
        float start = RequireFiniteNumber(node, "start", "TimelineWindow");
        float end = RequireFiniteNumber(node, "end", "TimelineWindow");
        if (end < start) throw new InvalidDataException($"TimelineWindow 'end' ({end}) must be greater than or equal to 'start' ({start}).");
        return typeId;
    }

    private static string RequireNodeTypeId(JsonElement node, string label)
    {
        if (node.TryGetProperty("$type", out JsonElement el) && el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
            return el.GetString()!;
        throw new InvalidDataException($"{label} node missing non-empty string '$type' discriminator.");
    }

    private static float RequireFiniteNumber(JsonElement node, string name, string label)
    {
        if (node.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetSingle(out float val) && float.IsFinite(val))
            return val;
        throw new InvalidDataException($"{label} node missing finite numeric '{name}' field.");
    }

    private static string FormatIndentedJson(JsonElement root)
    {
        ArrayBufferWriter<byte> buf = new();
        using (Utf8JsonWriter writer = new(buf, JsonPrimitives.CreateWriterOptions(indented: true)))
            root.WriteTo(writer);
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    private static string BuildTemplateJson(string kind, string stem, string template)
    {
        if (string.Equals(template, "empty", StringComparison.OrdinalIgnoreCase))
        {
            return kind switch
            {
                "skel" => JsonSerialization.ToJson(new SkeletonData { Name = stem }, indented: true),
                "anim" => JsonSerialization.ToJson(new AnimationClip(stem) { Duration = 1f, WrapMode = WrapMode.Loop }, indented: true),
                _ => JsonSerialization.ToJson(new TimelineData { Name = stem, Duration = 2f, WrapMode = WrapMode.Clamp }, indented: true),
            };
        }
        if (!string.Equals(template, "vanillaPlayer", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Unknown template '{template}'. Expected 'empty' or 'vanillaPlayer'.");

        return kind switch
        {
            "skel" => JsonSerialization.ToJson(CreateVanillaPlayerSkeleton(stem), indented: true),
            "anim" => JsonSerialization.ToJson(CreateVanillaPlayerAnim(stem), indented: true),
            _ => JsonSerialization.ToJson(new TimelineData
            {
                Name = string.IsNullOrWhiteSpace(stem) ? "VanillaPlayerTimeline" : stem,
                Duration = 2f,
                WrapMode = WrapMode.Clamp,
                Slots = [new TimelineSlotData { SlotId = "player_anim_0", TargetType = "player_anim" }],
            }, indented: true),
        };
    }

    private static SkeletonData CreateVanillaPlayerSkeleton(string name)
    {
        SkeletonAsset asset = new SkeletonAsset.Builder(string.IsNullOrWhiteSpace(name) ? "VanillaPlayer" : name)
            .AddBone("Root", null, 0f, Transform3D.Identity).AddBone("Body", "Root", 0f, Transform3D.Identity)
            .AddBone2D("Head", "Body", 12f, new Vector2(0f, -12f)).AddBone2D("FrontArm", "Body", 12f, new Vector2(-2f, -4f))
            .AddBone2D("BackArm", "Body", 12f, new Vector2(2f, -4f)).AddBone2D("Legs", "Root", 12f, new Vector2(0f, 10f))
            .AddSocket2D("FrontHand", "FrontArm", new Vector2(12f, 0f)).AddSocket2D("BackHand", "BackArm", new Vector2(12f, 0f))
            .AddSocket2D("HeadTop", "Head", new Vector2(0f, -14f)).AddSocket2D("Back", "Body", new Vector2(-6f, 0f))
            .Build();
        return SkeletonData.FromAsset(asset);
    }

    private static AnimationClip CreateVanillaPlayerAnim(string name)
    {
        EditorCodecs.EnsureRegistered();
        AnimationClip clip = new(string.IsNullOrWhiteSpace(name) ? "VanillaPlayerIdle" : name) { Duration = 1f, WrapMode = WrapMode.Loop };
        Quaternion qZero = Quaternion.Identity, qSwing = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.35f);
        clip.Add("FrontArm.Rotation", new AnimationCurve<Quaternion>([
            Keyframe<Quaternion>.Eased(0f, qZero, EaseType.InOutQuad),
            Keyframe<Quaternion>.Eased(0.5f, qSwing, EaseType.InOutQuad),
            Keyframe<Quaternion>.Eased(1f, qZero, EaseType.InOutQuad)], WrapMode.Loop));
        clip.Add("FrontArmStretch", new AnimationCurve<EditorCompositeArmStretchAmount>([
            Keyframe<EditorCompositeArmStretchAmount>.Step(0f, EditorCompositeArmStretchAmount.Full),
            Keyframe<EditorCompositeArmStretchAmount>.Step(0.5f, EditorCompositeArmStretchAmount.ThreeQuarters)], WrapMode.Loop));
        return clip;
    }

    private static void WriteTextAtomic(string fullPath, string content)
    {
        if (Path.GetDirectoryName(fullPath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        string temp = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try { File.WriteAllText(temp, content, Utf8NoBom); File.Move(temp, fullPath, overwrite: true); }
        catch { try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 保留主异常 */ } throw; }
    }

    private static bool TryGetKind(string path, out string kind)
    {
        kind = Path.GetExtension(path).ToLowerInvariant() switch { ".skel" => "skel", ".anim" => "anim", ".timeline" => "timeline", _ => string.Empty };
        return kind.Length > 0;
    }

    private static string RequireKind(string path)
        => TryGetKind(path, out string kind) ? kind : throw new InvalidDataException($"Unsupported asset extension: '{Path.GetExtension(path)}'.");

    private static string NormalizeKind(string kind) => (kind ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant() switch
    {
        "skel" => "skel", "anim" => "anim", "timeline" => "timeline",
        _ => throw new ArgumentException($"Unsupported asset kind '{kind}'. Expected 'skel', 'anim', or 'timeline'."),
    };
}
