using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Apotheosis.Generator.AssetPathGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Apotheosis.Generator.SigilGenerator;

/// <summary>
/// 为具体法阵环层级生成标识符与单例注册表。
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class SigilRingLevelGenerator : IIncrementalGenerator
{
    private const string TopologyNamespace = "Apotheosis.Runtime.Sigils.Topology";
    private const string Category = "Apotheosis.SigilGenerator";

    private static readonly DiagnosticDescriptor MissingConstructor = new("APOT301", "环层级缺少无参构造函数",
        "环层级“{0}”需要 public 或 internal 无参构造函数。", Category, DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor ConflictingName = new("APOT302", "环层级标识符冲突",
        "环层级“{0}”的枚举标识符“{1}”与其他层级或枚举保留名称冲突。", Category, DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor InaccessibleType = new("APOT303", "注册表无法访问环层级",
        "注册表无法引用环层级“{0}”，请检查该类及其外层类型的可访问性。", Category, DiagnosticSeverity.Error, true);

    private readonly record struct Candidate
    {
        public string Name { get; }
        public string TypeName { get; }
        public bool Accessible { get; }
        public bool HasConstructor { get; }
        private string Path { get; }
        private TextSpan Span { get; }
        private LinePositionSpan Lines { get; }

        public Candidate(string name, string typeName, bool accessible, bool hasConstructor, Location location)
        {
            Name = name;
            TypeName = typeName;
            Accessible = accessible;
            HasConstructor = hasConstructor;

            FileLinePositionSpan lines = location.GetLineSpan();
            Path = lines.Path;
            Span = location.SourceSpan;
            Lines = lines.Span;
        }

        public Location GetLocation() => Location.Create(Path, Span, Lines);
    }

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var candidates = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax,
                static (syntax, token) => Inspect(syntax, token))
            .Where(static candidate => candidate.HasValue)
            .Select(static (candidate, _) => candidate!.Value)
            .Collect()
            .Select(static (items, _) => new EquatableArray<Candidate>(items.OrderBy(static item => item.Name, StringComparer.Ordinal)
                .ThenBy(static item => item.TypeName, StringComparer.Ordinal).ToImmutableArray()))
            .WithTrackingName("SigilRingLevelCandidates");

        var ownsRingLevel = context.CompilationProvider.Select(static (compilation, _) =>
            compilation.GetTypeByMetadataName(TopologyNamespace + ".SigilRingLevel") is { } baseType && SymbolEqualityComparer.Default.Equals(baseType.ContainingAssembly, compilation.Assembly));
        context.RegisterSourceOutput(ownsRingLevel.Combine(candidates), static (output, inputs) => Generate(output, inputs.Left, inputs.Right));
    }

    private static Candidate? Inspect(GeneratorSyntaxContext context, CancellationToken token)
    {
        var declaration = (ClassDeclarationSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(declaration, token) is not INamedTypeSymbol type || type.IsAbstract || type.IsGenericType)
            return null;

        // partial 类型的各部分共享同一符号，仅在首个声明处登记。
        SyntaxReference first = type.DeclaringSyntaxReferences[0];
        if (first.SyntaxTree != declaration.SyntaxTree || first.Span != declaration.Span)
            return null;

        Compilation compilation = context.SemanticModel.Compilation;
        INamedTypeSymbol? ringLevel = compilation.GetTypeByMetadataName(TopologyNamespace + ".SigilRingLevel");
        if (ringLevel is null || !SymbolEqualityComparer.Default.Equals(ringLevel.ContainingAssembly, compilation.Assembly))
            return null;

        for (INamedTypeSymbol? ancestor = type.BaseType; ancestor is not null; ancestor = ancestor.BaseType)
        {
            if (!SymbolEqualityComparer.Default.Equals(ancestor, ringLevel))
                continue;

            bool accessible = compilation.IsSymbolAccessibleWithin(type, compilation.Assembly);
            for (INamedTypeSymbol? owner = type; owner is not null; owner = owner.ContainingType)
            {
                if (owner.IsFileLocal)
                    accessible = false;
            }

            bool hasConstructor = type.InstanceConstructors.Any(ctor => ctor.Parameters.Length == 0 && compilation.IsSymbolAccessibleWithin(ctor, compilation.Assembly));
            return new Candidate(type.Name, type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), accessible, hasConstructor, declaration.Identifier.GetLocation());
        }

        return null;
    }

    private static void Generate(SourceProductionContext output, bool ownsRingLevel, EquatableArray<Candidate> candidates)
    {
        if (!ownsRingLevel)
            return;

        var levels = new List<Candidate>();
        foreach (var group in candidates.GroupBy(static candidate => candidate.Name, StringComparer.Ordinal))
        {
            bool conflict = group.Count() > 1 || group.Key is "None" or "SigilRingLevelId" or "value__";
            foreach (Candidate candidate in group)
            {
                if (conflict)
                    output.ReportDiagnostic(Diagnostic.Create(ConflictingName, candidate.GetLocation(), candidate.TypeName, candidate.Name));

                if (!candidate.Accessible)
                    output.ReportDiagnostic(Diagnostic.Create(InaccessibleType, candidate.GetLocation(), candidate.TypeName));
                else if (!candidate.HasConstructor)
                    output.ReportDiagnostic(Diagnostic.Create(MissingConstructor, candidate.GetLocation(), candidate.TypeName));

                if (!conflict && candidate.Accessible && candidate.HasConstructor)
                    levels.Add(candidate);
            }
        }

        output.AddSource("SigilRingLevels.g.cs", SourceText.From(EmitRegistry(levels), Encoding.UTF8));
    }

    private static string EmitRegistry(List<Candidate> levels)
    {
        var source = new StringBuilder();
        source.AppendLine($$"""
            // <auto-generated/>
            #nullable enable

            namespace {{TopologyNamespace}}
            {
                public enum SigilRingLevelId
                {
                    None = 0,
            """);
        for (int i = 0; i < levels.Count; i++)
        {
            string value = (i + 1).ToString(CultureInfo.InvariantCulture);
            source.AppendLine($"        @{levels[i].Name} = {value},");
        }

        source.AppendLine("""
                }

                public static class SigilRingLevelRegistry
                {
                    public static global::System.Collections.Generic.IReadOnlyList<SigilRingLevelId> AllIds { get; } = global::System.Array.AsReadOnly<SigilRingLevelId>(
                    [
            """);
        foreach (Candidate level in levels)
            source.AppendLine($"            SigilRingLevelId.@{level.Name},");

        source.AppendLine("""
                    ]);

                    private static readonly SigilRingLevel?[] Levels =
                    [
                        null,
            """);
        foreach (Candidate level in levels)
            source.AppendLine($"            new {level.TypeName}(),");

        source.AppendLine("""
                    ];

                    private static readonly string[] Names =
                    [
                        string.Empty,
            """);
        foreach (Candidate level in levels)
            source.AppendLine($"            nameof(SigilRingLevelId.@{level.Name}),");

        source.AppendLine("""
                    ];

                    public static SigilRingLevel? Get(SigilRingLevelId id)
                    {
                        int index = (int)id;
                        return index >= 0 && index < Levels.Length ? Levels[index] : null;
                    }

                    public static bool TryGet(SigilRingLevelId id, [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SigilRingLevel? level)
                    {
                        level = Get(id);
                        return level is not null;
                    }

                    public static string GetName(SigilRingLevelId id)
                    {
                        int index = (int)id;
                        return index >= 0 && index < Names.Length ? Names[index] : string.Empty;
                    }

                    public static bool TryParse(string? name, out SigilRingLevelId id)
                    {
                        int index = global::System.Array.BinarySearch(Names, name, global::System.StringComparer.Ordinal);
                        id = index > 0 ? (SigilRingLevelId)index : SigilRingLevelId.None;
                        return index > 0;
                    }
                }
            }
            """);
        return source.Replace("\r\n", "\n").ToString();
    }
}
