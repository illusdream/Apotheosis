using Apotheosis.Generator.AssetPathGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Apotheosis.Generator.BindingGenerator;

internal enum BindingKind
{
    Reader,
    Writer,
    Binding,
}

internal record struct BindingHost(string Keyword, string Name, string FullName, bool Accessible);

internal record struct BindingIssue(DiagnosticDescriptor Rule, string Detail);

// 增量管线只保留可比较的数据，不持有语法树或编译对象。
internal readonly record struct BindingCandidate
{
    public string Namespace { get; }
    public EquatableArray<BindingHost> Hosts { get; }
    public string TargetType => Hosts[Hosts.Length - 1].FullName;
    public bool HidesBase { get; }
    public string Name { get; }
    public string PropertyId { get; }
    public string ValueType { get; }
    public BindingKind Kind { get; }
    public bool IsPublic { get; }
    public EquatableArray<BindingIssue> Issues { get; }
    private string Path { get; }
    private TextSpan Span { get; }
    private LinePositionSpan Lines { get; }

    public BindingCandidate(string ns, EquatableArray<BindingHost> hosts, bool hidesBase, string name, string propertyId, string valueType, BindingKind kind, bool isPublic,
        EquatableArray<BindingIssue> issues, Location location)
    {
        Namespace = ns;
        Hosts = hosts;
        HidesBase = hidesBase;
        Name = name;
        PropertyId = propertyId;
        ValueType = valueType;
        Kind = kind;
        IsPublic = isPublic;
        Issues = issues;
        FileLinePositionSpan lines = location.GetLineSpan();
        Path = lines.Path;
        Span = location.SourceSpan;
        Lines = lines.Span;
    }

    public Diagnostic CreateDiagnostic(BindingIssue issue) => Diagnostic.Create(issue.Rule, Location.Create(Path, Span, Lines), Name, issue.Detail);
}
