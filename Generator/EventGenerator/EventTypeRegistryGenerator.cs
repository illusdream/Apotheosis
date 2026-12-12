using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Apotheosis.Generator.AssetPathGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Apotheosis.Generator.EventGenerator;

/// <summary>
/// 基于 Runtime/Events/EventRegistry.txt 与 [Event] 特性，生成编译期稳定事件 ID 注册表 EventTypeRegistry.g.cs。
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class EventTypeRegistryGenerator : IIncrementalGenerator
{
    private const string EventsNamespace = "Apotheosis.Runtime.Events";
    private const string EventAttributeMetadataName = EventsNamespace + ".EventAttribute";
    private const string Category = "Apotheosis.EventGenerator";

    private static readonly SymbolDisplayFormat FullNameFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces);

    private static readonly SymbolDisplayFormat DisplayNameFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes);

    private static readonly DiagnosticDescriptor InvalidEventType = new(
        id: "APOT401",
        title: "无效的事件类型",
        messageFormat: "标记了 [Event] 的类型“{0}”无效：{1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnregisteredEventType = new(
        id: "APOT402",
        title: "事件类型未在 EventRegistry.txt 中登记",
        messageFormat: "事件类型“{0}”未登记在 Runtime/Events/EventRegistry.txt 中，请重新构建以触发 PrepareEvents 同步。",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidRegistryFile = new(
        id: "APOT403",
        title: "EventRegistry.txt 缺失或内容非法",
        messageFormat: "Runtime/Events/EventRegistry.txt 校验失败：{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MissingRegisteredEventType = new(
        id: "APOT404",
        title: "EventRegistry.txt 中的活跃事件类型无效",
        messageFormat: "EventRegistry.txt 中登记的事件 ID {0}（{1}）在当前编译中不存在、不是 struct 或未标记 [Event]，请将其标记为 DISCARDED 或修正类型名。",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private readonly record struct EventCandidate
    {
        public string FullName { get; }
        public string FullyQualifiedName { get; }
        public string DisplayName { get; }
        public string? InvalidReason { get; }
        private string Path { get; }
        private TextSpan Span { get; }
        private LinePositionSpan Lines { get; }

        public bool IsValid
        {
            get
            {
                return InvalidReason is null;
            }
        }

        public EventCandidate(
            string fullName,
            string fullyQualifiedName,
            string displayName,
            string? invalidReason,
            Location location)
        {
            FullName = fullName;
            FullyQualifiedName = fullyQualifiedName;
            DisplayName = displayName;
            InvalidReason = invalidReason;

            FileLinePositionSpan lines = location.GetLineSpan();
            Path = lines.Path;
            Span = location.SourceSpan;
            Lines = lines.Span;
        }

        public Location GetLocation()
        {
            if (string.IsNullOrEmpty(Path))
            {
                return Location.None;
            }

            return Location.Create(Path, Span, Lines);
        }
    }

    private readonly record struct ActiveEventBinding
    {
        public ushort Id { get; }
        public string FullyQualifiedName { get; }
        public string DisplayName { get; }

        public ActiveEventBinding(ushort id, string fullyQualifiedName, string displayName)
        {
            Id = id;
            FullyQualifiedName = fullyQualifiedName;
            DisplayName = displayName;
        }
    }

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var ownsEventAttribute = context.CompilationProvider.Select(static (compilation, _) =>
            compilation.GetTypeByMetadataName(EventAttributeMetadataName) is { } attrType
            && SymbolEqualityComparer.Default.Equals(attrType.ContainingAssembly, compilation.Assembly));

        var candidates = context.SyntaxProvider.ForAttributeWithMetadataName(
                fullyQualifiedMetadataName: EventAttributeMetadataName,
                predicate: static (node, _) => node is TypeDeclarationSyntax,
                transform: static (ctx, _) => InspectCandidate(ctx))
            .Where(static item => item.HasValue)
            .Select(static (item, _) => item!.Value)
            .Collect()
            .Select(static (items, _) => NormalizeCandidates(items))
            .WithTrackingName("EventCandidates");

        var registries = context.AdditionalTextsProvider
            .Where(static file => EventRegistryParser.IsEventRegistryPath(file.Path))
            .Select(static (file, ct) => EventRegistryParser.Parse(file.Path, file.GetText(ct)))
            .Collect()
            .Select(static (items, _) => new EquatableArray<ParsedEventRegistry>(items))
            .WithTrackingName("EventRegistries");

        var combined = ownsEventAttribute.Combine(candidates).Combine(registries);
        context.RegisterSourceOutput(combined, static (output, input) =>
        {
            bool owns = input.Left.Left;
            EquatableArray<EventCandidate> eventCandidates = input.Left.Right;
            EquatableArray<ParsedEventRegistry> parsedRegistries = input.Right;
            Generate(output, owns, eventCandidates, parsedRegistries);
        });
    }

    private static EventCandidate? InspectCandidate(GeneratorAttributeSyntaxContext context)
    {
        if (context.TargetSymbol is not INamedTypeSymbol type)
        {
            return null;
        }

        Compilation compilation = context.SemanticModel.Compilation;
        INamedTypeSymbol? attrSymbol = compilation.GetTypeByMetadataName(EventAttributeMetadataName);
        if (attrSymbol is null || !SymbolEqualityComparer.Default.Equals(attrSymbol.ContainingAssembly, compilation.Assembly))
        {
            return null;
        }

        Location location = context.TargetNode is BaseTypeDeclarationSyntax typeDecl
            ? typeDecl.Identifier.GetLocation()
            : context.TargetNode.GetLocation();

        string fullName = type.ToDisplayString(FullNameFormat);
        string fullyQualifiedName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string displayName = type.ToDisplayString(DisplayNameFormat);

        string? invalidReason = ValidateEventType(compilation, type, location.GetLineSpan().Path);
        return new EventCandidate(fullName, fullyQualifiedName, displayName, invalidReason, location);
    }

    private static string? ValidateEventType(Compilation compilation, INamedTypeSymbol type, string? sourceFilePath)
    {
        if (IsInDebugToolDirectory(sourceFilePath))
        {
            return "DebugTool/ 目录仅在 Development 配置编译，禁止在其中定义稳定 [Event] 事件类型。";
        }

        if (type.TypeKind != TypeKind.Struct)
        {
            return "仅允许在 struct 类型上标记 [Event]。";
        }

        if (type.IsRefLikeType)
        {
            return "事件结构体不能是 ref struct。";
        }

        if (type.IsGenericType)
        {
            return "事件结构体不能是泛型类型。";
        }

        for (INamedTypeSymbol? owner = type; owner is not null; owner = owner.ContainingType)
        {
            if (owner.IsFileLocal)
            {
                return "事件结构体及其外层类型不能使用 file 修饰符。";
            }

            if (owner.IsGenericType)
            {
                return "事件结构体不能嵌套在泛型类型内。";
            }
        }

        if (!compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
        {
            return "事件结构体必须在当前程序集内可访问，请检查该类型及其外层类型的可访问性。";
        }

        return null;
    }

    private static bool IsInDebugToolDirectory(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return false;
        }

        string normalized = filePath!.Replace('\\', '/');
        return normalized.StartsWith("DebugTool/", StringComparison.OrdinalIgnoreCase)
            || normalized.IndexOf("/DebugTool/", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static EquatableArray<EventCandidate> NormalizeCandidates(ImmutableArray<EventCandidate> items)
    {
        if (items.IsDefaultOrEmpty)
        {
            return EquatableArray<EventCandidate>.Empty;
        }

        var deduped = new List<EventCandidate>(items.Length);
        var seenValid = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < items.Length; i++)
        {
            EventCandidate candidate = items[i];
            if (candidate.IsValid)
            {
                if (seenValid.Add(candidate.FullName))
                {
                    deduped.Add(candidate);
                }
            }
            else
            {
                deduped.Add(candidate);
            }
        }

        deduped.Sort(static (left, right) =>
        {
            int cmp = StringComparer.Ordinal.Compare(left.FullName, right.FullName);
            if (cmp != 0)
            {
                return cmp;
            }

            return left.IsValid.CompareTo(right.IsValid);
        });

        return new EquatableArray<EventCandidate>(deduped.ToImmutableArray());
    }

    private static void Generate(
        SourceProductionContext output,
        bool ownsEventAttribute,
        EquatableArray<EventCandidate> candidates,
        EquatableArray<ParsedEventRegistry> registries)
    {
        if (!ownsEventAttribute)
        {
            return;
        }

        var validCandidatesByName = new Dictionary<string, EventCandidate>(StringComparer.Ordinal);
        var invalidCandidateNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (EventCandidate candidate in candidates)
        {
            if (!candidate.IsValid)
            {
                invalidCandidateNames.Add(candidate.FullName);
                output.ReportDiagnostic(Diagnostic.Create(
                    InvalidEventType,
                    candidate.GetLocation(),
                    candidate.FullName,
                    candidate.InvalidReason));
                continue;
            }

            validCandidatesByName[candidate.FullName] = candidate;
        }

        if (registries.Length == 0)
        {
            output.ReportDiagnostic(Diagnostic.Create(
                InvalidRegistryFile,
                Location.None,
                "未在 AdditionalFiles 中找到 Runtime/Events/EventRegistry.txt。"));
            output.AddSource("EventTypeRegistry.g.cs", SourceText.From(EmitRegistry(0, new List<ActiveEventBinding>()), Encoding.UTF8));
            return;
        }

        if (registries.Length > 1)
        {
            output.ReportDiagnostic(Diagnostic.Create(
                InvalidRegistryFile,
                Location.None,
                "检测到多个 Runtime/Events/EventRegistry.txt 文件。"));
            output.AddSource("EventTypeRegistry.g.cs", SourceText.From(EmitRegistry(0, new List<ActiveEventBinding>()), Encoding.UTF8));
            return;
        }

        ParsedEventRegistry registry = registries[0];
        if (registry.Errors.Length > 0)
        {
            foreach (RegistryError error in registry.Errors)
            {
                Location errorLocation = EventRegistryParser.CreateLocation(registry.FilePath, error.Span, error.LineSpan);
                output.ReportDiagnostic(Diagnostic.Create(InvalidRegistryFile, errorLocation, error.Message));
            }

            output.AddSource("EventTypeRegistry.g.cs", SourceText.From(EmitRegistry(0, new List<ActiveEventBinding>()), Encoding.UTF8));
            return;
        }

        var registeredActiveNames = new HashSet<string>(StringComparer.Ordinal);
        var bindings = new List<ActiveEventBinding>();

        foreach (RegistryEntry entry in registry.Entries)
        {
            if (entry.IsDiscarded)
            {
                continue;
            }

            registeredActiveNames.Add(entry.Value);
            if (validCandidatesByName.TryGetValue(entry.Value, out EventCandidate candidate))
            {
                bindings.Add(new ActiveEventBinding(entry.Id, candidate.FullyQualifiedName, candidate.DisplayName));
            }
            else if (!invalidCandidateNames.Contains(entry.Value))
            {
                Location entryLocation = EventRegistryParser.CreateLocation(registry.FilePath, entry.Span, entry.LineSpan);
                output.ReportDiagnostic(Diagnostic.Create(
                    MissingRegisteredEventType,
                    entryLocation,
                    entry.Id,
                    entry.Value));
            }
        }

        foreach (KeyValuePair<string, EventCandidate> pair in validCandidatesByName)
        {
            if (!registeredActiveNames.Contains(pair.Key))
            {
                output.ReportDiagnostic(Diagnostic.Create(
                    UnregisteredEventType,
                    pair.Value.GetLocation(),
                    pair.Key));
            }
        }

        bindings.Sort(static (left, right) => left.Id.CompareTo(right.Id));
        string source = EmitRegistry(registry.MaxEventCount, bindings);
        output.AddSource("EventTypeRegistry.g.cs", SourceText.From(source, Encoding.UTF8));
    }

    private static string EmitRegistry(ushort maxEventCount, List<ActiveEventBinding> bindings)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Diagnostics.CodeAnalysis;");
        sb.AppendLine("using System.Runtime.CompilerServices;");
        sb.AppendLine();
        sb.AppendLine($"namespace {EventsNamespace}");
        sb.AppendLine("{");
        sb.AppendLine("    /// <summary>");
        sb.AppendLine("    /// 编译期生成的稳定事件 ID 与名称注册表。");
        sb.AppendLine("    /// </summary>");
        sb.AppendLine("    public static class EventTypeRegistry");
        sb.AppendLine("    {");
        sb.AppendLine("        /// <summary>");
        sb.AppendLine("        /// 已分配的最大事件 ID（1-based，永不回退）。");
        sb.AppendLine("        /// </summary>");
        sb.AppendLine($"        public const ushort MaxEventCount = {maxEventCount.ToString(CultureInfo.InvariantCulture)};");
        sb.AppendLine();
        sb.AppendLine("        private static class Cache<TEvent> where TEvent : struct");
        sb.AppendLine("        {");
        sb.AppendLine("#pragma warning disable CS0649");
        sb.AppendLine("            public static ushort Id;");
        sb.AppendLine("#pragma warning restore CS0649");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static readonly string?[] Names;");
        sb.AppendLine();
        sb.AppendLine("        static EventTypeRegistry()");
        sb.AppendLine("        {");
        if (maxEventCount == 0)
        {
            sb.AppendLine("            Names = global::System.Array.Empty<string?>();");
        }
        else
        {
            sb.AppendLine("            Names = new string?[MaxEventCount + 1];");
            for (int i = 0; i < bindings.Count; i++)
            {
                ActiveEventBinding binding = bindings[i];
                string idText = binding.Id.ToString(CultureInfo.InvariantCulture);
                string escapedName = EscapeStringLiteral(binding.DisplayName);
                sb.AppendLine($"            Cache<{binding.FullyQualifiedName}>.Id = {idText};");
                sb.AppendLine($"            Names[{idText}] = \"{escapedName}\";");
            }
        }

        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>");
        sb.AppendLine("        /// 获取事件结构体对应的稳定事件 ID；未注册类型返回 0。");
        sb.AppendLine("        /// </summary>");
        sb.AppendLine("        [MethodImpl(MethodImplOptions.AggressiveInlining)]");
        sb.AppendLine("        public static ushort GetId<TEvent>() where TEvent : struct");
        sb.AppendLine("        {");
        sb.AppendLine("            return Cache<TEvent>.Id;");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>");
        sb.AppendLine("        /// 判断事件结构体是否已在注册表中登记。");
        sb.AppendLine("        /// </summary>");
        sb.AppendLine("        [MethodImpl(MethodImplOptions.AggressiveInlining)]");
        sb.AppendLine("        public static bool IsRegistered<TEvent>() where TEvent : struct");
        sb.AppendLine("        {");
        sb.AppendLine("            return Cache<TEvent>.Id != 0;");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>");
        sb.AppendLine("        /// 按事件 ID 查询可读名称，用于日志与调试输出。");
        sb.AppendLine("        /// </summary>");
        sb.AppendLine("        [MethodImpl(MethodImplOptions.AggressiveInlining)]");
        sb.AppendLine("        public static bool TryGetName(ushort eventId, [NotNullWhen(true)] out string? name)");
        sb.AppendLine("        {");
        sb.AppendLine("            if (eventId > 0 && eventId < Names.Length)");
        sb.AppendLine("            {");
        sb.AppendLine("                name = Names[eventId];");
        sb.AppendLine("                return name is not null;");
        sb.AppendLine("            }");
        sb.AppendLine();
        sb.AppendLine("            name = null;");
        sb.AppendLine("            return false;");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.Replace("\r\n", "\n").ToString();
    }

    private static string EscapeStringLiteral(string value)
    {
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
