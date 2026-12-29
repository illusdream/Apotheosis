using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Apotheosis.Runtime.Audio;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Projectiles;
using Apotheosis.Runtime.Timeline;
using Apotheosis.Runtime.Timeline.Serialization;
using Microsoft.Xna.Framework;

namespace ApotheosisEditor.Backend;

/// <summary>顶层全局轨道目标的 Schema 描述。</summary>
public sealed record TimelineGlobalTargetSchema(string TypeName, string FullTypeName);

/// <summary>单个 <see cref="TimelineInput"/> 暴露成员的 Schema 描述。</summary>
public sealed record TimelineInputMemberSchema(string Key, string LeafTypeName, string LeafFullTypeName, bool IsAnimationRuntime, string? Summary);

/// <summary>已注册 <see cref="TimelineInput"/> 类型的 Schema 描述。</summary>
public sealed record TimelineInputSchema(string TypeId, string DefaultId, string? BaseTypeId, bool ResetOnComplete, string TypeName, string FullTypeName, string? Summary,
    List<TimelineInputMemberSchema> Members);

/// <summary>时间轴事件或窗口节点上的可序列化字段 Schema 描述。</summary>
public sealed record TimelineFieldSchema(string Name, string ValueType, bool Nullable, List<string>? EnumValues, bool HasDefault, JsonElement? DefaultValue, string? Summary);

/// <summary>时间轴多态事件或窗口节点的 Schema 描述。</summary>
public sealed record TimelineNodeSchema(string TypeId, string TypeName, string Category, bool IsGlobalCompatible, List<string> CompatibleMembers, List<string> TargetTypeNames,
    string? Summary, List<TimelineFieldSchema> Fields);

/// <summary>宿主类型上单个可绑定属性的 Schema 描述。</summary>
public sealed record TimelinePropertyMemberSchema(string Name, string ValueType, bool CanRead, bool CanWrite, string DeclaringType);

/// <summary>单个宿主类型的可绑定属性集合 Schema 描述。</summary>
public sealed record TimelinePropertyTypeSchema(string TypeName, string FullTypeName, string Category, List<TimelinePropertyMemberSchema> Properties);

/// <summary>面向编辑器的时间轴 Schema 根模型。</summary>
public sealed record TimelineEditorSchema(TimelineGlobalTargetSchema GlobalTarget, List<TimelineInputSchema> Inputs, List<TimelineNodeSchema> Events,
    List<TimelineNodeSchema> Windows, List<TimelinePropertyTypeSchema> Properties);

/// <summary>返回给编辑器的时间轴 Schema 状态快照。</summary>
public sealed record TimelineSchemaSnapshot(string Status, string? Message, DateTime? GeneratedAtUtc, TimelineEditorSchema? Schema);

/// <summary>基于主 Mod 真实运行时反射与 XML 文档构建并缓存时间轴 Schema，并提供输入与轨道兼容性告警的服务。</summary>
public sealed class TimelineSchemaService
{
    /// <summary>Schema 已成功构建并可用。</summary>
    public const string StatusReady = "ready";

    private static readonly JsonElement JsonNull = JsonDocument.Parse("null").RootElement.Clone();

    private readonly Lazy<CachedSchemaState> _state;

    /// <summary>初始化时间轴 Schema 服务（首次读取时一次性构建并缓存运行时 Schema）。</summary>
    public TimelineSchemaService()
    {
        _state = new Lazy<CachedSchemaState>(BuildState);
    }

    /// <summary>获取当前时间轴 Schema 状态快照（始终返回就绪态）。</summary>
    public TimelineSchemaSnapshot GetSnapshot() => _state.Value.Snapshot;

    /// <summary>检查时间轴文档的全局轨道、输入声明与成员目标兼容性，仅产出告警不阻断保存。</summary>
    public List<string> CollectCompatibilityWarnings(TimelineData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        List<string> warnings = new();
        CollectCompatibilityWarnings(data, warnings);
        return warnings;
    }

    /// <summary>检查时间轴文档的全局轨道、输入声明与成员目标兼容性并追加至告警列表。</summary>
    public void CollectCompatibilityWarnings(TimelineData data, List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(warnings);

        // 确保注册表与 Schema 状态已就绪。
        _ = _state.Value;

        if (data.Tracks is not null)
        {
            for (int i = 0; i < data.Tracks.Count; i++)
            {
                TimelineTrackData? track = data.Tracks[i];
                if (track is null)
                {
                    warnings.Add($"Global track at index {i} is null.");
                    continue;
                }

                string trackLabel = FormatTrackLabel(track, i);
                if (track.Target is not null)
                    warnings.Add($"Global track '{trackLabel}' specifies redundant 'target' ('{track.Target}'); top-level tracks always target '{nameof(TimelineContext)}'.");

                if (track is TimelineAnimationTrackData)
                {
                    warnings.Add($"Global track '{trackLabel}' cannot be an Animation track (global target is '{nameof(TimelineContext)}').");
                    continue;
                }

                ValidateTrackNodeCompatibility(track, typeof(TimelineContext), $"Global track '{trackLabel}'", warnings);
            }
        }

        if (data.Inputs is null)
            return;

        HashSet<string> seenInputIds = new(StringComparer.Ordinal);
        for (int i = 0; i < data.Inputs.Count; i++)
        {
            TimelineInputData? input = data.Inputs[i];
            if (input is null)
            {
                warnings.Add($"Input at index {i} is null.");
                continue;
            }

            string rawId = input.Id ?? string.Empty;
            string inputLabel = !string.IsNullOrWhiteSpace(rawId) ? rawId : $"<input#{i}>";
            if (string.IsNullOrWhiteSpace(rawId))
            {
                warnings.Add($"Input at index {i} has an empty id.");
            }
            else
            {
                if (HasEdgeWhitespace(rawId))
                    warnings.Add($"Input id '{rawId}' at index {i} contains leading or trailing whitespace.");
                if (!seenInputIds.Add(rawId))
                    warnings.Add($"Duplicate input id '{rawId}' at index {i}.");
            }

            string rawType = input.Type ?? string.Empty;
            if (string.IsNullOrWhiteSpace(rawType))
            {
                warnings.Add($"Input '{inputLabel}' has an empty type.");
                continue;
            }

            if (!TimelineInputRegistry.TryGet(rawType, out TimelineInputDescriptor? desc))
            {
                string wsHint = HasEdgeWhitespace(rawType) ? " (contains leading/trailing whitespace)" : string.Empty;
                warnings.Add($"Input '{inputLabel}' references unregistered input type '{rawType}'{wsHint}.");
                continue;
            }

            if (input.Tracks is null)
                continue;

            for (int j = 0; j < input.Tracks.Count; j++)
            {
                TimelineTrackData? track = input.Tracks[j];
                if (track is null)
                {
                    warnings.Add($"Input '{inputLabel}' contains a null track at index {j}.");
                    continue;
                }

                string trackLabel = FormatTrackLabel(track, j);
                string rawTarget = track.Target ?? string.Empty;
                if (string.IsNullOrWhiteSpace(rawTarget))
                {
                    warnings.Add($"Track '{trackLabel}' in input '{inputLabel}' ({desc.TypeId}) must specify a non-empty target member.");
                    continue;
                }

                if (!desc.TryGetMember(rawTarget, out TimelineMemberDescriptor? member))
                {
                    string wsHint = HasEdgeWhitespace(rawTarget) ? " (contains leading/trailing whitespace)" : string.Empty;
                    warnings.Add($"Track '{trackLabel}' in input '{inputLabel}' ({desc.TypeId}) references unknown member '{rawTarget}'{wsHint}.");
                    continue;
                }

                string scopeLabel = $"Input '{inputLabel}.{member.Key}' ({desc.TypeId}) track '{trackLabel}'";
                if (track is TimelineAnimationTrackData animTrack)
                {
                    if (!member.IsAnimationRuntime)
                        warnings.Add($"{scopeLabel} is an Animation track but member '{member.Key}' has leaf type '{member.LeafType.Name}' (requires AnimationRuntime).");
                    ValidateAnimationTrackData(animTrack, scopeLabel, warnings);
                    continue;
                }

                ValidateTrackNodeCompatibility(track, member.LeafType, scopeLabel, warnings);
            }
        }
    }

    private static bool HasEdgeWhitespace(string value)
        => value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]));

    private static void ValidateAnimationTrackData(TimelineAnimationTrackData animTrack, string scopeLabel, List<string> warnings)
    {
        if (!float.IsFinite(animTrack.FadeIn) || animTrack.FadeIn < 0f)
            warnings.Add($"{scopeLabel} has invalid fadeIn ({animTrack.FadeIn}); must be a non-negative finite number.");
        if (!float.IsFinite(animTrack.FadeOut) || animTrack.FadeOut < 0f)
            warnings.Add($"{scopeLabel} has invalid fadeOut ({animTrack.FadeOut}); must be a non-negative finite number.");

        if (animTrack.MaskProperties is { Count: > 0 })
        {
            for (int i = 0; i < animTrack.MaskProperties.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(animTrack.MaskProperties[i]))
                    warnings.Add($"{scopeLabel} contains an empty mask property at index {i}.");
            }
        }

        if (animTrack.Clips is null)
            return;

        for (int i = 0; i < animTrack.Clips.Count; i++)
        {
            TimelineAnimationClipData? clip = animTrack.Clips[i];
            if (clip is null)
            {
                warnings.Add($"{scopeLabel} contains a null animation clip at index {i}.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(clip.ClipPath))
                warnings.Add($"{scopeLabel} clip #{i} has an empty 'clip' path.");
            if (!float.IsFinite(clip.StartTime))
                warnings.Add($"{scopeLabel} clip #{i} has non-finite start ({clip.StartTime}).");
            if (!float.IsFinite(clip.Duration) || clip.Duration < 0f)
                warnings.Add($"{scopeLabel} clip #{i} has invalid duration ({clip.Duration}); must be >= 0.");
            if (!float.IsFinite(clip.ClipIn))
                warnings.Add($"{scopeLabel} clip #{i} has non-finite clipIn ({clip.ClipIn}).");
            if (!float.IsFinite(clip.Speed))
                warnings.Add($"{scopeLabel} clip #{i} has non-finite speed ({clip.Speed}).");
            if (!float.IsFinite(clip.Weight) || clip.Weight < 0f)
                warnings.Add($"{scopeLabel} clip #{i} has invalid weight ({clip.Weight}); must be >= 0.");
        }
    }

    private static void ValidateTrackNodeCompatibility(TimelineTrackData track, Type leafType, string scopeLabel, List<string> warnings)
    {
        if (track is TimelineEventTrackData eventTrack && eventTrack.Events is not null)
        {
            Type requiredIface = typeof(ITimelineEvent<>).MakeGenericType(leafType);
            for (int i = 0; i < eventTrack.Events.Count; i++)
            {
                TimelineEvent? evt = eventTrack.Events[i];
                if (evt is null)
                    continue;

                if (!requiredIface.IsAssignableFrom(evt.GetType()))
                {
                    warnings.Add($"{scopeLabel} uses event '{evt.GetType().Name}' which is incompatible with target type '{leafType.Name}'.");
                }
            }
        }
        else if (track is TimelineWindowTrackData windowTrack && windowTrack.Windows is not null)
        {
            Type requiredIface = typeof(ITimelineWindow<>).MakeGenericType(leafType);
            for (int i = 0; i < windowTrack.Windows.Count; i++)
            {
                TimelineWindow? win = windowTrack.Windows[i];
                if (win is null)
                    continue;

                if (!requiredIface.IsAssignableFrom(win.GetType()))
                {
                    warnings.Add($"{scopeLabel} uses window '{win.GetType().Name}' which is incompatible with target type '{leafType.Name}'.");
                }
            }
        }
    }

    private static string FormatTrackLabel(TimelineTrackData track, int index)
        => string.IsNullOrWhiteSpace(track.Name) ? $"#{index}" : track.Name.Trim();

    private static CachedSchemaState BuildState()
    {
        ApotheosisBootstrap.EnsureCoreRegistriesInitialized();
        Dictionary<string, string> xmlDocs = LoadXmlSummaries();

        IReadOnlyList<TimelineInputDescriptor> descriptors = TimelineInputRegistry.GetAll();
        List<TimelineInputSchema> inputs = new(descriptors.Count);
        List<(string MemberId, Type LeafType)> allMembers = new();

        for (int i = 0; i < descriptors.Count; i++)
        {
            TimelineInputDescriptor desc = descriptors[i];
            List<TimelineInputMemberSchema> members = new(desc.Members.Count);
            foreach (KeyValuePair<string, TimelineMemberDescriptor> pair in desc.Members)
            {
                TimelineMemberDescriptor member = pair.Value;
                string? memberSummary = LookupTargetMemberSummary(xmlDocs, desc.RootType, member.Key);
                members.Add(new TimelineInputMemberSchema(
                    member.Key,
                    FormatShortTypeName(member.LeafType),
                    FormatFullTypeName(member.LeafType),
                    member.IsAnimationRuntime,
                    memberSummary));
                allMembers.Add(($"{desc.TypeId}:{member.Key}", member.LeafType));
            }

            string? typeSummary = LookupTypeSummary(xmlDocs, desc.RootType);
            inputs.Add(new TimelineInputSchema(
                desc.TypeId,
                desc.DefaultId,
                desc.BaseTypeId,
                desc.ResetOnComplete,
                desc.RootType.Name,
                FormatFullTypeName(desc.RootType),
                typeSummary,
                members));
        }

        TimelineGlobalTargetSchema globalTarget = new(nameof(TimelineContext), FormatFullTypeName(typeof(TimelineContext)));
        List<TimelineNodeSchema> events = BuildNodeSchemas(JsonPolymorphicRegistry<TimelineEvent>.GetRegisteredEntries(), isEvent: true, allMembers, xmlDocs);
        List<TimelineNodeSchema> windows = BuildNodeSchemas(JsonPolymorphicRegistry<TimelineWindow>.GetRegisteredEntries(), isEvent: false, allMembers, xmlDocs);
        List<TimelinePropertyTypeSchema> properties = BuildPropertySchemas();

        TimelineEditorSchema schema = new(globalTarget, inputs, events, windows, properties);
        TimelineSchemaSnapshot snapshot = new(StatusReady, null, DateTime.UtcNow, schema);
        return new CachedSchemaState(snapshot);
    }

    private static List<TimelineNodeSchema> BuildNodeSchemas(JsonPolymorphicEntry[] entries, bool isEvent, List<(string MemberId, Type LeafType)> allMembers,
        Dictionary<string, string> xmlDocs)
    {
        Array.Sort(entries, static (a, b) => string.CompareOrdinal(a.TypeId, b.TypeId));
        List<TimelineNodeSchema> results = new(entries.Length);
        NullabilityInfoContext nullability = new();

        Type globalIface = isEvent ? typeof(ITimelineEvent<TimelineContext>) : typeof(ITimelineWindow<TimelineContext>);
        Type genericIfaceDef = isEvent ? typeof(ITimelineEvent<>) : typeof(ITimelineWindow<>);

        // 预先闭合所有叶目标的逆变事件/窗口接口，兼容引用类型继承逆变与值类型精确匹配（与运行时 CompileInto 100% 同口径）。
        Type[] memberIfaces = new Type[allMembers.Count];
        for (int i = 0; i < allMembers.Count; i++)
            memberIfaces[i] = genericIfaceDef.MakeGenericType(allMembers[i].LeafType);

        for (int i = 0; i < entries.Length; i++)
        {
            JsonPolymorphicEntry entry = entries[i];
            Type type = entry.DerivedType;
            if (type.IsAbstract || type.IsGenericTypeDefinition)
                continue;

            bool isGlobalCompatible = globalIface.IsAssignableFrom(type);
            List<string> compatibleMembers = new();
            for (int m = 0; m < allMembers.Count; m++)
            {
                if (memberIfaces[m].IsAssignableFrom(type))
                    compatibleMembers.Add(allMembers[m].MemberId);
            }

            List<string> targetTypeNames = CollectTargetTypeNames(type, isEvent);
            string category = ResolveNodeCategory(entry.TypeId);
            string? summary = LookupTypeSummary(xmlDocs, type);
            List<TimelineFieldSchema> fields = CollectNodeFields(type, isEvent, nullability, xmlDocs);
            results.Add(new TimelineNodeSchema(entry.TypeId, type.Name, category, isGlobalCompatible, compatibleMembers, targetTypeNames, summary, fields));
        }

        return results;
    }

    private static List<string> CollectTargetTypeNames(Type nodeType, bool isEvent)
    {
        Type genericBaseDef = isEvent ? typeof(TimelineEvent<>) : typeof(TimelineWindow<>);
        Type genericIfaceDef = isEvent ? typeof(ITimelineEvent<>) : typeof(ITimelineWindow<>);

        List<string> names = new();
        HashSet<Type> seen = new();

        for (Type? cur = nodeType.BaseType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            if (cur.IsGenericType && cur.GetGenericTypeDefinition() == genericBaseDef)
            {
                Type arg = cur.GetGenericArguments()[0];
                if (seen.Add(arg))
                    names.Add(FormatShortTypeName(arg));
            }
        }

        foreach (Type iface in nodeType.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == genericIfaceDef)
            {
                Type arg = iface.GetGenericArguments()[0];
                if (seen.Add(arg))
                    names.Add(FormatShortTypeName(arg));
            }
        }

        return names;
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
                if (valueType == "vec2" && member.GetCustomAttribute<Direction2DAttribute>(inherit: true) is not null)
                    valueType = "dir2";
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
        if (underlying == typeof(SoundRef)) { valueType = "soundRef"; return; }
        if (underlying == typeof(ProjectileRef)) { valueType = "projectileRef"; return; }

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
            case "vec2" or "dir2" when raw is Vector2 v2 && float.IsFinite(v2.X) && float.IsFinite(v2.Y):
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
            case "soundRef" when raw is SoundRef sr:
                result = JsonSerializer.SerializeToElement(sr.Value);
                return true;
            case "projectileRef" when raw is ProjectileRef pr:
                result = JsonSerializer.SerializeToElement(pr.Value);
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

    private static string? LookupTargetMemberSummary(Dictionary<string, string> xmlDocs, Type rootType, string key)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        // 沿子类向基类查找，优先取子类覆写上的摘要，缺失时回退基类声明摘要。
        for (Type? cur = rootType; cur is not null && cur != typeof(TimelineInput); cur = cur.BaseType)
        {
            foreach (PropertyInfo prop in cur.GetProperties(flags))
            {
                if (prop.GetCustomAttribute<TimelineTargetAttribute>(inherit: false) is { } attr && string.Equals(attr.Key, key, StringComparison.Ordinal))
                {
                    if (LookupMemberSummary(xmlDocs, prop) is { } summary)
                        return summary;
                }
            }

            foreach (MethodInfo method in cur.GetMethods(flags))
            {
                if (method.GetCustomAttribute<TimelineTargetAttribute>(inherit: false) is { } attr && string.Equals(attr.Key, key, StringComparison.Ordinal))
                {
                    if (LookupMethodSummary(xmlDocs, method) is { } summary)
                        return summary;
                }
            }
        }
        return null;
    }

    private static string? LookupMemberSummary(Dictionary<string, string> xmlDocs, MemberInfo member)
    {
        Type? declaring = member.DeclaringType;
        if (declaring is null)
            return null;

        char prefix = member is PropertyInfo ? 'P' : 'F';
        string key = $"{prefix}:{FormatXmlDocTypeName(declaring)}.{member.Name}";
        return xmlDocs.TryGetValue(key, out string? summary) ? summary : null;
    }

    private static string? LookupMethodSummary(Dictionary<string, string> xmlDocs, MethodInfo method)
    {
        Type? declaring = method.DeclaringType;
        if (declaring is null)
            return null;

        ParameterInfo[] parameters = method.GetParameters();
        string baseId = $"M:{FormatXmlDocTypeName(declaring)}.{method.Name}";
        if (parameters.Length == 0)
            return xmlDocs.TryGetValue(baseId, out string? noParamSummary) ? noParamSummary : null;

        StringBuilder sb = new(baseId);
        sb.Append('(');
        for (int i = 0; i < parameters.Length; i++)
        {
            if (i > 0) sb.Append(',');
            Type pType = parameters[i].ParameterType;
            bool isByRef = pType.IsByRef;
            Type elem = isByRef ? pType.GetElementType()! : pType;
            sb.Append(FormatXmlDocParamType(elem));
            if (isByRef) sb.Append('@');
        }
        sb.Append(')');
        return xmlDocs.TryGetValue(sb.ToString(), out string? summary) ? summary : null;
    }

    private static string FormatXmlDocParamType(Type type)
    {
        if (type.IsArray)
            return FormatXmlDocParamType(type.GetElementType()!) + "[]";
        if (type.IsGenericType)
        {
            Type def = type.GetGenericTypeDefinition();
            string defName = FormatXmlDocTypeName(def);
            int tick = defName.IndexOf('`');
            if (tick >= 0) defName = defName[..tick];
            Type[] args = type.GetGenericArguments();
            StringBuilder sb = new(defName);
            sb.Append('{');
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(FormatXmlDocParamType(args[i]));
            }
            sb.Append('}');
            return sb.ToString();
        }
        return FormatXmlDocTypeName(type);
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

    private static string FormatShortTypeName(Type type)
    {
        if (!type.IsGenericType)
            return type.Name;

        string name = type.Name;
        int tick = name.IndexOf('`');
        if (tick >= 0) name = name[..tick];
        Type[] args = type.GetGenericArguments();
        StringBuilder sb = new(name);
        sb.Append('<');
        for (int i = 0; i < args.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(FormatShortTypeName(args[i]));
        }
        sb.Append('>');
        return sb.ToString();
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

    private sealed record CachedSchemaState(TimelineSchemaSnapshot Snapshot);
}
