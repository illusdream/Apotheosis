using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Apotheosis.Runtime.Animation.Hosting;
using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Serialization;
using Microsoft.Xna.Framework;

namespace ApotheosisEditor.Backend;

/// <summary>时间轴目标短键到运行时类型的 Schema 描述。</summary>
public sealed record TimelineTargetSchema(string Key, string TypeName, string FullTypeName, string Category);

/// <summary>时间轴事件或窗口节点上的可序列化字段 Schema 描述。</summary>
public sealed record TimelineFieldSchema(string Name, string ValueType, bool Nullable, List<string>? EnumValues, bool HasDefault, JsonElement? DefaultValue, string? Summary);

/// <summary>时间轴多态事件或窗口节点的 Schema 描述。</summary>
public sealed record TimelineNodeSchema(string TypeId, string TypeName, string Category, string? TargetFullTypeName, List<string> CompatibleTargets, string? Summary, List<TimelineFieldSchema> Fields);

/// <summary>宿主类型上单个可绑定属性的 Schema 描述。</summary>
public sealed record TimelinePropertyMemberSchema(string Name, string ValueType, bool CanRead, bool CanWrite, string DeclaringType);

/// <summary>单个宿主类型的可绑定属性集合 Schema 描述。</summary>
public sealed record TimelinePropertyTypeSchema(string TypeName, string FullTypeName, string Category, List<TimelinePropertyMemberSchema> Properties);

/// <summary>宿主类声明提供的单个时间轴槽位 Schema 描述。</summary>
public sealed record TimelineHostSlotSchema(string TargetType, string SlotId);

/// <summary>可托管时间轴的宿主类及其提供槽位的 Schema 描述。</summary>
public sealed record TimelineHostSchema(string TypeName, string FullTypeName, string? BaseHostFullTypeName, bool IsAbstract, string Summary, List<TimelineHostSlotSchema> Slots);

/// <summary>面向编辑器的时间轴 Schema 根模型。</summary>
public sealed record TimelineEditorSchema(int Version, List<TimelineTargetSchema> Targets, List<TimelineNodeSchema> Events, List<TimelineNodeSchema> Windows,
    List<TimelinePropertyTypeSchema> Properties, List<TimelineHostSchema> Hosts);

/// <summary>返回给编辑器的时间轴 Schema 状态快照。</summary>
public sealed record TimelineSchemaSnapshot(string Status, string? Message, DateTime? GeneratedAtUtc, TimelineEditorSchema? Schema);

/// <summary>基于主 Mod 真实运行时反射与 XML 文档构建并缓存时间轴 Schema，并提供槽位兼容性告警的服务。</summary>
public sealed class TimelineSchemaService
{
    /// <summary>Schema 已成功构建并可用。</summary>
    public const string StatusReady = "ready";

    private static readonly JsonElement JsonNull = JsonDocument.Parse("null").RootElement.Clone();

    private readonly Lazy<CachedSchemaState> _state;

    /// <summary>项目根目录绝对路径（可为空）。</summary>
    public string? ProjectRoot { get; }

    /// <summary>初始化时间轴 Schema 服务（首次读取时一次性构建并缓存运行时 Schema）。</summary>
    public TimelineSchemaService(string? projectRoot = null)
    {
        ProjectRoot = string.IsNullOrWhiteSpace(projectRoot) ? null : Path.GetFullPath(projectRoot);
        _state = new Lazy<CachedSchemaState>(BuildState);
    }

    /// <summary>获取当前时间轴 Schema 状态快照（始终返回就绪态）。</summary>
    public TimelineSchemaSnapshot GetSnapshot() => _state.Value.Snapshot;

    /// <summary>检查时间轴文档中事件/窗口节点与所属槽位目标类型的兼容性，仅产出告警不阻断保存。</summary>
    public void CollectSlotCompatibilityWarnings(JsonElement root, List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(warnings);
        if (!root.TryGetProperty("slots", out JsonElement slotsEl) || slotsEl.ValueKind != JsonValueKind.Array)
            return;

        CachedSchemaState state = _state.Value;
        foreach (JsonElement slot in slotsEl.EnumerateArray())
        {
            if (slot.ValueKind != JsonValueKind.Object)
                continue;

            string? slotId = ReadOptionalString(slot, "slotId");
            string? slotTargetType = ReadOptionalString(slot, "targetType");
            if (string.IsNullOrWhiteSpace(slotTargetType))
                continue;
            if (!slot.TryGetProperty("tracks", out JsonElement tracksEl) || tracksEl.ValueKind != JsonValueKind.Array)
                continue;

            string slotLabel = string.IsNullOrWhiteSpace(slotId) ? "<unnamed>" : slotId;
            foreach (JsonElement track in tracksEl.EnumerateArray())
            {
                if (track.ValueKind != JsonValueKind.Object)
                    continue;
                string? trackKind = ReadOptionalString(track, "kind");
                if (trackKind is not ("event" or "window"))
                    continue;

                bool isEvent = trackKind == "event";
                string listProp = isEvent ? "events" : "windows";
                if (!track.TryGetProperty(listProp, out JsonElement listEl) || listEl.ValueKind != JsonValueKind.Array)
                    continue;

                Dictionary<string, IndexedNodeSchema> lookup = isEvent ? state.EventsById : state.WindowsById;
                foreach (JsonElement node in listEl.EnumerateArray())
                {
                    if (node.ValueKind != JsonValueKind.Object)
                        continue;
                    string? typeId = ReadOptionalString(node, "$type");
                    if (string.IsNullOrWhiteSpace(typeId) || !lookup.TryGetValue(typeId, out IndexedNodeSchema? indexed))
                        continue;

                    // 仅当目标约束为空或 System.Object 时视为通用节点；有目标约束但未命中槽位（含 0 命中 TimelineTargets）均记告警。
                    bool isUniversal = string.IsNullOrWhiteSpace(indexed.Schema.TargetFullTypeName)
                        || string.Equals(indexed.Schema.TargetFullTypeName, "System.Object", StringComparison.Ordinal);
                    if (!isUniversal && !indexed.CompatibleTargets.Contains(slotTargetType))
                    {
                        string expectedDesc = indexed.Schema.CompatibleTargets.Count > 0
                            ? $"[{string.Join(", ", indexed.Schema.CompatibleTargets)}]"
                            : $"target '{indexed.Schema.TargetFullTypeName}' (no matching TimelineTargets key)";
                        warnings.Add($"Slot '{slotLabel}' (targetType='{slotTargetType}') uses {trackKind} '{typeId}' which requires {expectedDesc}.");
                    }
                }
            }
        }
    }

    private static CachedSchemaState BuildState()
    {
        ApotheosisBootstrap.EnsureCoreRegistriesInitialized();
        Dictionary<string, string> xmlDocs = LoadXmlSummaries();

        List<(string Key, Type TargetType, string Category)> sortedTargets = new(TimelineTargets.Types.Count);
        foreach (KeyValuePair<string, (Type Type, string Category)> kvp in TimelineTargets.Types)
            sortedTargets.Add((kvp.Key, kvp.Value.Type, kvp.Value.Category));
        sortedTargets.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));

        List<TimelineTargetSchema> targets = new(sortedTargets.Count);
        for (int i = 0; i < sortedTargets.Count; i++)
        {
            (string key, Type targetType, string category) = sortedTargets[i];
            string normalizedCategory = string.IsNullOrWhiteSpace(category) ? "Other" : category.Trim();
            targets.Add(new TimelineTargetSchema(key, targetType.Name, FormatFullTypeName(targetType), normalizedCategory));
        }

        List<TimelineNodeSchema> events = BuildNodeSchemas(JsonPolymorphicRegistry<TimelineEvent>.GetRegisteredEntries(), isEvent: true, sortedTargets, xmlDocs);
        List<TimelineNodeSchema> windows = BuildNodeSchemas(JsonPolymorphicRegistry<TimelineWindow>.GetRegisteredEntries(), isEvent: false, sortedTargets, xmlDocs);
        List<TimelinePropertyTypeSchema> properties = BuildPropertySchemas();
        List<TimelineHostSchema> hosts = BuildHostSchemas(xmlDocs);

        TimelineEditorSchema schema = new(1, targets, events, windows, properties, hosts);
        TimelineSchemaSnapshot snapshot = new(StatusReady, null, DateTime.UtcNow, schema);
        return new CachedSchemaState(snapshot, BuildNodeIndex(events), BuildNodeIndex(windows));
    }

    private static List<TimelineNodeSchema> BuildNodeSchemas(JsonPolymorphicEntry[] entries, bool isEvent, List<(string Key, Type TargetType, string Category)> targets,
        Dictionary<string, string> xmlDocs)
    {
        Array.Sort(entries, static (a, b) => string.CompareOrdinal(a.TypeId, b.TypeId));
        List<TimelineNodeSchema> results = new(entries.Length);
        NullabilityInfoContext nullability = new();

        for (int i = 0; i < entries.Length; i++)
        {
            JsonPolymorphicEntry entry = entries[i];
            Type type = entry.DerivedType;
            if (type.IsAbstract || type.IsGenericTypeDefinition)
                continue;

            ResolveTargetConstraints(type, isEvent, targets, out string? targetFullTypeName, out List<string> compatibleTargets);
            string category = ResolveNodeCategory(entry.TypeId);
            string? summary = LookupTypeSummary(xmlDocs, type);
            List<TimelineFieldSchema> fields = CollectNodeFields(type, isEvent, nullability, xmlDocs);
            results.Add(new TimelineNodeSchema(entry.TypeId, type.Name, category, targetFullTypeName, compatibleTargets, summary, fields));
        }

        return results;
    }

    private static string ResolveNodeCategory(string typeId)
    {
        if (string.IsNullOrWhiteSpace(typeId))
            return "General";

        int dot = typeId.IndexOf('.');
        if (dot <= 0)
            return "General";

        string prefix = typeId[..dot].Trim();
        if (prefix.Length == 0)
            return "General";

        return prefix.Length == 1
            ? char.ToUpperInvariant(prefix[0]).ToString()
            : char.ToUpperInvariant(prefix[0]) + prefix[1..];
    }

    private static void ResolveTargetConstraints(Type nodeType, bool isEvent, List<(string Key, Type TargetType, string Category)> targets,
        out string? primaryTargetFullTypeName, out List<string> compatibleTargets)
    {
        Type genericBaseDef = isEvent ? typeof(TimelineEvent<>) : typeof(TimelineWindow<>);
        Type genericIfaceDef = isEvent ? typeof(ITimelineEvent<>) : typeof(ITimelineWindow<>);

        List<Type> constraints = new();
        HashSet<Type> seen = new();
        bool isUniversal = false;

        for (Type? cur = nodeType.BaseType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            if (cur.IsGenericType && cur.GetGenericTypeDefinition() == genericBaseDef)
                AddConstraint(cur.GetGenericArguments()[0], constraints, seen, ref isUniversal);
        }

        foreach (Type iface in nodeType.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == genericIfaceDef)
                AddConstraint(iface.GetGenericArguments()[0], constraints, seen, ref isUniversal);
        }

        if (isUniversal || constraints.Count == 0)
        {
            primaryTargetFullTypeName = null;
            compatibleTargets = new List<string>();
            return;
        }

        primaryTargetFullTypeName = FormatFullTypeName(constraints[0]);
        compatibleTargets = new List<string>();
        for (int i = 0; i < targets.Count; i++)
        {
            (string key, Type slotType, _) = targets[i];
            for (int j = 0; j < constraints.Count; j++)
            {
                if (constraints[j].IsAssignableFrom(slotType))
                {
                    compatibleTargets.Add(key);
                    break;
                }
            }
        }
    }

    private static void AddConstraint(Type targetArg, List<Type> constraints, HashSet<Type> seen, ref bool isUniversal)
    {
        if (targetArg == typeof(object))
        {
            isUniversal = true;
            return;
        }

        if (seen.Add(targetArg))
            constraints.Add(targetArg);
    }

    private static List<TimelineFieldSchema> CollectNodeFields(Type nodeType, bool isEvent, NullabilityInfoContext nullability, Dictionary<string, string> xmlDocs)
    {
        List<Type> chain = new();
        for (Type? cur = nodeType; cur is not null && cur != typeof(object); cur = cur.BaseType)
            chain.Add(cur);
        chain.Reverse();

        object? defaultInstance = TryCreateDefaultInstance(nodeType);
        List<TimelineFieldSchema> fields = new();
        Dictionary<string, int> indexByMember = new(StringComparer.Ordinal);

        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        for (int c = 0; c < chain.Count; c++)
        {
            Type declaring = chain[c];
            if (declaring == typeof(TimelineEvent) || declaring == typeof(TimelineWindow))
                continue;

            List<MemberInfo> members = new();
            foreach (MemberInfo member in declaring.GetMembers(flags))
            {
                if (member is FieldInfo or PropertyInfo)
                    members.Add(member);
            }
            // 按元数据令牌保持类内声明顺序。
            members.Sort(static (a, b) => a.MetadataToken.CompareTo(b.MetadataToken));

            for (int m = 0; m < members.Count; m++)
            {
                MemberInfo member = members[m];
                if (member.GetCustomAttribute<JsonIgnoreAttribute>(inherit: false) is not null)
                    continue;
                JsonFieldAttribute? fieldAttr = member.GetCustomAttribute<JsonFieldAttribute>(inherit: false);
                if (fieldAttr is null)
                    continue;

                Type memberType;
                bool isRefNullable;
                if (member is FieldInfo fieldInfo)
                {
                    if (fieldInfo.IsLiteral)
                        continue;
                    memberType = fieldInfo.FieldType;
                    isRefNullable = !memberType.IsValueType && nullability.Create(fieldInfo).ReadState == NullabilityState.Nullable;
                }
                else
                {
                    PropertyInfo propInfo = (PropertyInfo)member;
                    if (propInfo.GetIndexParameters().Length > 0 || propInfo.GetMethod is null)
                        continue;
                    memberType = propInfo.PropertyType;
                    isRefNullable = !memberType.IsValueType && nullability.Create(propInfo).ReadState == NullabilityState.Nullable;
                }

                string jsonName = !string.IsNullOrWhiteSpace(fieldAttr.Name) ? fieldAttr.Name : member.Name;
                if ((isEvent && jsonName == "t") || (!isEvent && (jsonName == "start" || jsonName == "end")))
                    continue;

                MapFieldType(memberType, isRefNullable, out string valueType, out bool isNullable, out List<string>? enumValues, out Type underlying);
                ResolveDefaultValue(defaultInstance, member, valueType, isNullable, underlying, out bool hasDefault, out JsonElement? defaultValue);
                string? summary = LookupMemberSummary(xmlDocs, member);

                TimelineFieldSchema model = new(jsonName, valueType, isNullable, enumValues, hasDefault, defaultValue, summary);
                if (indexByMember.TryGetValue(member.Name, out int existingIdx))
                {
                    fields[existingIdx] = model;
                }
                else
                {
                    indexByMember.Add(member.Name, fields.Count);
                    fields.Add(model);
                }
            }
        }

        return fields;
    }

    private static object? TryCreateDefaultInstance(Type type)
    {
        // 优先选用标注 [JsonConstructor] 的构造函数（对齐 SerializationGenerator），否则回退到参数最少的 public 构造函数。
        ConstructorInfo? selected = FindJsonConstructor(type) ?? FindShortestPublicConstructor(type);
        if (selected is null)
            return null;

        ParameterInfo[] parameters = selected.GetParameters();
        object?[] args = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            ParameterInfo param = parameters[i];
            if (param.HasDefaultValue)
            {
                object? def = param.DefaultValue;
                args[i] = param.ParameterType.IsValueType && (def is null || def is DBNull)
                    ? Activator.CreateInstance(param.ParameterType)
                    : def;
            }
            else
            {
                args[i] = param.ParameterType.IsValueType ? Activator.CreateInstance(param.ParameterType) : null;
            }
        }

        try { return selected.Invoke(args); }
        catch { return null; }
    }

    private static ConstructorInfo? FindJsonConstructor(Type type)
    {
        ConstructorInfo[] allCtors = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        for (int i = 0; i < allCtors.Length; i++)
        {
            if (allCtors[i].GetCustomAttribute<JsonConstructorAttribute>(inherit: false) is not null)
                return allCtors[i];
        }
        return null;
    }

    private static ConstructorInfo? FindShortestPublicConstructor(Type type)
    {
        ConstructorInfo[] ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        if (ctors.Length == 0)
            return null;

        ConstructorInfo shortest = ctors[0];
        int minParams = shortest.GetParameters().Length;
        for (int i = 1; i < ctors.Length; i++)
        {
            int count = ctors[i].GetParameters().Length;
            if (count < minParams)
            {
                shortest = ctors[i];
                minParams = count;
            }
        }
        return shortest;
    }

    private static void MapFieldType(Type memberType, bool isRefNullable, out string valueType, out bool isNullable, out List<string>? enumValues, out Type underlying)
    {
        enumValues = null;
        Type? nullableUnderlying = Nullable.GetUnderlyingType(memberType);
        if (nullableUnderlying is not null)
        {
            isNullable = true;
            underlying = nullableUnderlying;
        }
        else
        {
            isNullable = isRefNullable;
            underlying = memberType;
        }

        if (underlying == typeof(bool)) { valueType = "bool"; return; }
        if (underlying == typeof(byte)) { valueType = "byte"; return; }
        if (underlying == typeof(short)) { valueType = "short"; return; }
        if (underlying == typeof(ushort)) { valueType = "ushort"; return; }
        if (underlying == typeof(int)) { valueType = "int"; return; }
        if (underlying == typeof(float)) { valueType = "float"; return; }
        if (underlying == typeof(double)) { valueType = "double"; return; }
        if (underlying == typeof(string)) { valueType = "string"; return; }
        if (underlying == typeof(Vector2)) { valueType = "vec2"; return; }
        if (underlying == typeof(Vector3)) { valueType = "vec3"; return; }
        if (underlying == typeof(Vector4)) { valueType = "vec4"; return; }
        if (underlying == typeof(Color)) { valueType = "color"; return; }

        if (underlying.IsEnum)
        {
            valueType = "enum";
            enumValues = new List<string>(Enum.GetNames(underlying));
            return;
        }

        valueType = "json";
    }

    private static void ResolveDefaultValue(object? instance, MemberInfo member, string valueType, bool isNullable, Type underlying,
        out bool hasDefault, out JsonElement? defaultValue)
    {
        // 非空退化 json 字段无安全通用默认值，明确标记为无默认值。
        if (valueType == "json" && !isNullable)
        {
            hasDefault = false;
            defaultValue = null;
            return;
        }

        if (instance is null)
        {
            hasDefault = false;
            defaultValue = null;
            return;
        }

        object? raw;
        try
        {
            raw = member is PropertyInfo prop ? prop.GetValue(instance) : ((FieldInfo)member).GetValue(instance);
        }
        catch
        {
            hasDefault = false;
            defaultValue = null;
            return;
        }

        if (raw is null)
        {
            if (isNullable)
            {
                hasDefault = true;
                defaultValue = JsonNull;
            }
            else
            {
                hasDefault = false;
                defaultValue = null;
            }
            return;
        }

        if (TryConvertToJsonElement(raw, valueType, underlying, out JsonElement elem))
        {
            hasDefault = true;
            defaultValue = elem;
        }
        else
        {
            hasDefault = false;
            defaultValue = null;
        }
    }

    private static bool TryConvertToJsonElement(object raw, string valueType, Type underlying, out JsonElement result)
    {
        switch (valueType)
        {
            case "bool" when raw is bool b:
                result = JsonSerializer.SerializeToElement(b);
                return true;
            case "byte" when raw is byte u8:
                result = JsonSerializer.SerializeToElement(u8);
                return true;
            case "short" when raw is short i16:
                result = JsonSerializer.SerializeToElement(i16);
                return true;
            case "ushort" when raw is ushort u16:
                result = JsonSerializer.SerializeToElement(u16);
                return true;
            case "int" when raw is int i32:
                result = JsonSerializer.SerializeToElement(i32);
                return true;
            case "float" when raw is float f && float.IsFinite(f):
                result = JsonSerializer.SerializeToElement(NormalizeZero(f));
                return true;
            case "double" when raw is double d && double.IsFinite(d):
                result = JsonSerializer.SerializeToElement(NormalizeZero(d));
                return true;
            case "string" when raw is string s:
                result = JsonSerializer.SerializeToElement(s);
                return true;
            case "vec2" when raw is Vector2 v2 && float.IsFinite(v2.X) && float.IsFinite(v2.Y):
                result = JsonSerializer.SerializeToElement(new[] { NormalizeZero(v2.X), NormalizeZero(v2.Y) });
                return true;
            case "vec3" when raw is Vector3 v3 && float.IsFinite(v3.X) && float.IsFinite(v3.Y) && float.IsFinite(v3.Z):
                result = JsonSerializer.SerializeToElement(new[] { NormalizeZero(v3.X), NormalizeZero(v3.Y), NormalizeZero(v3.Z) });
                return true;
            case "vec4" when raw is Vector4 v4 && float.IsFinite(v4.X) && float.IsFinite(v4.Y) && float.IsFinite(v4.Z) && float.IsFinite(v4.W):
                result = JsonSerializer.SerializeToElement(new[] { NormalizeZero(v4.X), NormalizeZero(v4.Y), NormalizeZero(v4.Z), NormalizeZero(v4.W) });
                return true;
            case "color" when raw is Color c:
                result = JsonSerializer.SerializeToElement(new int[] { c.R, c.G, c.B, c.A });
                return true;
            case "enum":
                string? name = Enum.GetName(underlying, raw);
                if (name is not null)
                {
                    result = JsonSerializer.SerializeToElement(name);
                    return true;
                }
                result = default;
                return false;
            default:
                result = default;
                return false;
        }
    }

    private static List<TimelinePropertyTypeSchema> BuildPropertySchemas()
    {
        HashSet<Type> candidates = new();
        foreach (Type type in PropertyBindingRegistry.GetRegisteredTypes())
            candidates.Add(type);
        foreach ((Type Type, string Category) entry in TimelineTargets.Types.Values)
            candidates.Add(entry.Type);

        List<TimelinePropertyTypeSchema> hosts = new();
        foreach (Type type in candidates)
        {
            if (type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition)
                continue;

            IReadOnlyList<IPropertyBinding> bindings = PropertyBindingRegistry.GetAllBindings(type);
            if (bindings.Count == 0)
                continue;

            List<TimelinePropertyMemberSchema> props = new(bindings.Count);
            for (int i = 0; i < bindings.Count; i++)
            {
                IPropertyBinding binding = bindings[i];
                PropertyBindingRegistry.GetBindingCapabilities(binding, out bool canRead, out bool canWrite);
                props.Add(new TimelinePropertyMemberSchema(binding.PropertyId, MapPropertyValueType(binding.ValueType), canRead, canWrite, binding.TargetType.Name));
            }

            props.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
            hosts.Add(new TimelinePropertyTypeSchema(type.Name, FormatFullTypeName(type), ResolvePropertyCategory(type), props));
        }

        hosts.Sort(static (a, b) => string.CompareOrdinal(a.FullTypeName, b.FullTypeName));
        return hosts;
    }

    private static List<TimelineHostSchema> BuildHostSchemas(Dictionary<string, string> xmlDocs)
    {
        Type?[] assemblyTypes = GetLoadableTypes(typeof(TimelineTargets).Assembly);
        HashSet<Type> hostSet = new();
        for (int i = 0; i < assemblyTypes.Length; i++)
        {
            Type? type = assemblyTypes[i];
            if (type is null || !type.IsClass || type.IsInterface || type.IsGenericTypeDefinition || IsCompilerGeneratedType(type))
                continue;

            // 凡直接或继承声明了 [TimelineProvidesSlot] 的宿主类（含抽象基类与具体子类）均纳入宿主树。
            if (HasAnyProvidedSlotAttribute(type))
                hostSet.Add(type);
        }

        List<TimelineHostSchema> hosts = new(hostSet.Count);
        foreach (Type type in hostSet)
        {
            string? baseHostFullTypeName = FindNearestBaseHostFullTypeName(type, hostSet);
            List<TimelineHostSlotSchema> slots = CollectHostSlots(type);
            string summary = LookupTypeSummary(xmlDocs, type) ?? string.Empty;
            hosts.Add(new TimelineHostSchema(type.Name, FormatFullTypeName(type), baseHostFullTypeName, type.IsAbstract, summary, slots));
        }

        hosts.Sort(static (a, b) => string.CompareOrdinal(a.FullTypeName, b.FullTypeName));
        return hosts;
    }

    private static Type?[] GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types;
        }
    }

    private static bool IsCompilerGeneratedType(Type type)
    {
        for (Type? cur = type; cur is not null; cur = cur.DeclaringType)
        {
            if (cur.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) || cur.Name.StartsWith('<'))
                return true;
        }
        return false;
    }

    private static bool IsValidProvidedSlotAttribute(TimelineProvidesSlotAttribute attr)
        => !string.IsNullOrWhiteSpace(attr.TargetType)
            && !string.IsNullOrWhiteSpace(attr.SlotId)
            && TimelineTargets.Types.ContainsKey(attr.TargetType);

    private static bool HasAnyProvidedSlotAttribute(Type type)
    {
        foreach (TimelineProvidesSlotAttribute attr in type.GetCustomAttributes<TimelineProvidesSlotAttribute>(inherit: true))
        {
            if (IsValidProvidedSlotAttribute(attr))
                return true;
        }
        return false;
    }

    private static string? FindNearestBaseHostFullTypeName(Type type, HashSet<Type> hostSet)
    {
        for (Type? cur = type.BaseType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            if (hostSet.Contains(cur))
                return FormatFullTypeName(cur);
        }
        return null;
    }

    private static List<TimelineHostSlotSchema> CollectHostSlots(Type type)
    {
        List<Type> chain = new();
        for (Type? cur = type; cur is not null && cur != typeof(object); cur = cur.BaseType)
            chain.Add(cur);
        chain.Reverse();

        // 按根基类到当前类顺序合并，子类同名 SlotId 覆盖基类；最终按 SlotId 序保持确定性输出。
        Dictionary<string, TimelineHostSlotSchema> bySlotId = new(StringComparer.Ordinal);
        List<TimelineProvidesSlotAttribute> declared = new();
        for (int c = 0; c < chain.Count; c++)
        {
            declared.Clear();
            foreach (TimelineProvidesSlotAttribute attr in chain[c].GetCustomAttributes<TimelineProvidesSlotAttribute>(inherit: false))
            {
                // 忽略空白或未在 TimelineTargets.Types 中注册的无效条目，避免单处拼写错误破坏整个 Schema 缓存。
                if (IsValidProvidedSlotAttribute(attr))
                    declared.Add(attr);
            }
            declared.Sort(static (a, b) =>
            {
                int cmp = string.CompareOrdinal(a.SlotId, b.SlotId);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.TargetType, b.TargetType);
            });

            for (int i = 0; i < declared.Count; i++)
            {
                TimelineProvidesSlotAttribute attr = declared[i];
                bySlotId[attr.SlotId] = new TimelineHostSlotSchema(attr.TargetType, attr.SlotId);
            }
        }

        List<TimelineHostSlotSchema> slots = new(bySlotId.Count);
        foreach (TimelineHostSlotSchema slot in bySlotId.Values)
            slots.Add(slot);
        slots.Sort(static (a, b) => string.CompareOrdinal(a.SlotId, b.SlotId));
        return slots;
    }

    private static string ResolvePropertyCategory(Type type)
    {
        string? ns = type.Namespace?.Trim('.');
        if (string.IsNullOrWhiteSpace(ns)
            || string.Equals(ns, "Apotheosis.Runtime", StringComparison.Ordinal)
            || string.Equals(ns, "Apotheosis", StringComparison.Ordinal))
        {
            return "Other";
        }

        const string runtimePrefix = "Apotheosis.Runtime.";
        const string rootPrefix = "Apotheosis.";
        string trimmed = ns.StartsWith(runtimePrefix, StringComparison.Ordinal)
            ? ns[runtimePrefix.Length..]
            : ns.StartsWith(rootPrefix, StringComparison.Ordinal)
                ? ns[rootPrefix.Length..]
                : ns;
        trimmed = trimmed.Trim('.');
        return trimmed.Length == 0 ? "Other" : trimmed.Replace('.', '/');
    }

    private static string MapPropertyValueType(Type type)
    {
        Type underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (ValueCodecRegistry.TryGetByType(underlying, out IValueCodec? codec))
            return codec.TypeId;
        return underlying.Name;
    }

    private static Dictionary<string, IndexedNodeSchema> BuildNodeIndex(List<TimelineNodeSchema> nodes)
    {
        Dictionary<string, IndexedNodeSchema> map = new(nodes.Count, StringComparer.Ordinal);
        for (int i = 0; i < nodes.Count; i++)
        {
            TimelineNodeSchema node = nodes[i];
            if (string.IsNullOrWhiteSpace(node.TypeId) || map.ContainsKey(node.TypeId))
                continue;

            HashSet<string> compatible = new(node.CompatibleTargets, StringComparer.Ordinal);
            map.Add(node.TypeId, new IndexedNodeSchema(node, compatible));
        }
        return map;
    }

    private static Dictionary<string, string> LoadXmlSummaries()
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
                if (string.IsNullOrWhiteSpace(name))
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
            // XML 文档缺失或损坏时优雅降级为无摘要，不影响 Schema 可用性。
        }

        return summaries;
    }

    private static string? ResolveXmlDocPath()
    {
        string assemblyLocation = typeof(ApotheosisBootstrap).Assembly.Location;
        if (!string.IsNullOrWhiteSpace(assemblyLocation))
        {
            string besideAssembly = Path.ChangeExtension(assemblyLocation, ".xml");
            if (File.Exists(besideAssembly))
                return besideAssembly;
        }

        string inBaseDir = Path.Combine(AppContext.BaseDirectory, "Apotheosis.xml");
        return File.Exists(inBaseDir) ? inBaseDir : null;
    }

    private static string? LookupTypeSummary(Dictionary<string, string> xmlDocs, Type type)
        => xmlDocs.TryGetValue("T:" + FormatXmlDocTypeName(type), out string? summary) ? summary : null;

    private static string? LookupMemberSummary(Dictionary<string, string> xmlDocs, MemberInfo member)
    {
        Type? declaring = member.DeclaringType;
        if (declaring is null)
            return null;

        char prefix = member is PropertyInfo ? 'P' : 'F';
        string key = $"{prefix}:{FormatXmlDocTypeName(declaring)}.{member.Name}";
        return xmlDocs.TryGetValue(key, out string? summary) ? summary : null;
    }

    private static string FormatXmlDocTypeName(Type type)
    {
        Type target = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        string full = target.FullName ?? target.Name;
        return full.Replace('+', '.');
    }

    private static string FormatFullTypeName(Type type)
    {
        string full = type.FullName ?? type.Name;
        return full.Replace('+', '.');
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
                else if (string.Equals(local, "paramref", StringComparison.Ordinal) || string.Equals(local, "typeparamref", StringComparison.Ordinal))
                {
                    string? name = child.Attribute("name")?.Value;
                    if (!string.IsNullOrWhiteSpace(name))
                        sb.Append(name);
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

    private static float NormalizeZero(float value) => value == 0f ? 0f : value;
    private static double NormalizeZero(double value) => value == 0d ? 0d : value;

    private static string? ReadOptionalString(JsonElement obj, string name)
        => obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private sealed record IndexedNodeSchema(TimelineNodeSchema Schema, HashSet<string> CompatibleTargets);

    private sealed record CachedSchemaState(TimelineSchemaSnapshot Snapshot, Dictionary<string, IndexedNodeSchema> EventsById,
        Dictionary<string, IndexedNodeSchema> WindowsById);
}
