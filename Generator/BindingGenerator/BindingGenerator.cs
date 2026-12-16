using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using System.Threading;
using Apotheosis.Generator.AssetPathGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Apotheosis.Generator.BindingGenerator;

/// <summary>为标注 [Bindable] 的实例成员生成强类型绑定及全局注册入口。</summary>
[Generator(LanguageNames.CSharp)]
public sealed class BindingGenerator : IIncrementalGenerator
{
    private const string AttributeName = "Apotheosis.Runtime.Foundation.Binding.BindableAttribute";
    private static readonly SymbolDisplayFormat ValueFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var candidates = context.SyntaxProvider.ForAttributeWithMetadataName(AttributeName,
            static (node, _) => node is PropertyDeclarationSyntax or VariableDeclaratorSyntax or IndexerDeclarationSyntax,
            static (ctx, ct) => Inspect(ctx.TargetSymbol, ctx.Attributes[0], ctx.TargetNode.GetLocation(), ct));

        // 位置记录的 [property: Bindable] 位于参数语法上，但特性属于合成属性。
        var positional = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is ParameterSyntax { AttributeLists.Count: > 0, Parent.Parent: RecordDeclarationSyntax },
            static (ctx, ct) => InspectRecordProperty(ctx, ct))
            .Where(static candidate => candidate.HasValue)
            .Select(static (candidate, _) => candidate!.Value);
        context.RegisterSourceOutput(candidates.Collect().Combine(positional.Collect()), static (output, items) => Generate(output, items.Left.AddRange(items.Right)));
    }

    private static BindingCandidate? InspectRecordProperty(GeneratorSyntaxContext context, CancellationToken ct)
    {
        ParameterSyntax parameter = (ParameterSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(parameter, ct) is not IParameterSymbol symbol)
            return null;

        foreach (ISymbol member in symbol.ContainingType.GetMembers(symbol.Name))
        {
            if (member is not IPropertySymbol)
                continue;

            foreach (AttributeData attribute in member.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() == AttributeName && attribute.ApplicationSyntaxReference is { } reference
                    && reference.SyntaxTree == parameter.SyntaxTree && parameter.Span.Contains(reference.Span))
                    return Inspect(member, attribute, parameter.GetLocation(), ct);
            }
        }
        return null;
    }

    private static BindingCandidate Inspect(ISymbol member, AttributeData attribute, Location location, CancellationToken ct)
    {
        INamedTypeSymbol target = member.ContainingType;
        var issues = ImmutableArray.CreateBuilder<BindingIssue>();
        bool hasGetter = false;
        bool hasSetter = false;
        ITypeSymbol valueType;
        if (member is IPropertySymbol property)
        {
            valueType = property.Type;
            if (property.IsIndexer || property.ReturnsByRef || property.ReturnsByRefReadonly)
                issues.Add(new BindingIssue(BindingDiagnostics.Unsupported, "不支持索引器或 ref 返回属性"));

            if (IsExternallyAccessible(property))
            {
                hasGetter = property.GetMethod is not null && IsExternallyAccessible(property.GetMethod);
                hasSetter = property.SetMethod is { IsInitOnly: false } setter && IsExternallyAccessible(setter);
            }
        }
        else
        {
            IFieldSymbol field = (IFieldSymbol)member;
            valueType = field.Type;
            hasGetter = !field.IsConst && IsExternallyAccessible(field);
            hasSetter = hasGetter && !field.IsReadOnly;
        }

        // Roslyn 同时将 const 标记为 static；常量按无可用访问能力诊断。
        if (member.IsStatic && member is not IFieldSymbol { IsConst: true })
            issues.Add(new BindingIssue(BindingDiagnostics.StaticMember, string.Empty));
        else if (!hasGetter && !hasSetter)
            issues.Add(new BindingIssue(BindingDiagnostics.Inaccessible, string.Empty));

        if (valueType.IsRefLikeType || valueType.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
            issues.Add(new BindingIssue(BindingDiagnostics.Unsupported, "值类型不能作为绑定泛型参数"));
        if (target.TypeKind != TypeKind.Class)
            issues.Add(new BindingIssue(BindingDiagnostics.NotClass, target.Name));

        Stack<BindingHost> hosts = new();
        for (INamedTypeSymbol? type = target; type is not null; type = type.ContainingType)
        {
            if (type.Arity != 0 || type.IsFileLocal)
                issues.Add(new BindingIssue(BindingDiagnostics.Unsupported, "不支持泛型或文件局部宿主及外层类型"));

            foreach (SyntaxReference reference in type.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax(ct) is TypeDeclarationSyntax declaration && !declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
                {
                    issues.Add(new BindingIssue(BindingDiagnostics.NotPartial, type.Name));
                    break;
                }
            }

            string keyword = (type.TypeKind, type.IsRecord) switch
            {
                (TypeKind.Struct, true) => "record struct",
                (TypeKind.Struct, false) => "struct",
                (TypeKind.Interface, _) => "interface",
                (_, true) => "record class",
                _ => "class",
            };
            hosts.Push(new BindingHost(keyword, type.Name, type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), IsExternallyAccessible(type)));
        }

        string? id = attribute.ConstructorArguments.Length == 0 ? member.Name : attribute.ConstructorArguments[0].Value as string;
        foreach (KeyValuePair<string, TypedConstant> argument in attribute.NamedArguments)
        {
            if (argument.Key == "Id")
                id = argument.Value.Value as string;
        }
        if (string.IsNullOrWhiteSpace(id))
            issues.Add(new BindingIssue(BindingDiagnostics.InvalidId, string.Empty));

        BindingKind kind = (hasGetter, hasSetter) switch
        {
            (true, true) => BindingKind.Binding,
            (true, false) => BindingKind.Reader,
            _ => BindingKind.Writer,
        };
        string ns = target.ContainingNamespace.IsGlobalNamespace ? string.Empty : target.ContainingNamespace.ToDisplayString();
        bool isPublic = member.DeclaredAccessibility == Accessibility.Public;
        return new BindingCandidate(ns, new EquatableArray<BindingHost>(hosts.ToImmutableArray()), HasBoundBase(target), member.Name, id ?? member.Name,
            valueType.ToDisplayString(ValueFormat), kind, isPublic, new EquatableArray<BindingIssue>(issues.ToImmutable()), location);
    }

    private static bool IsExternallyAccessible(ISymbol symbol)
        => symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal;

    private static bool HasBoundBase(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? parent = type.BaseType; parent is not null && parent.SpecialType != SpecialType.System_Object; parent = parent.BaseType)
        {
            if (parent.GetTypeMembers("Bindings").Length != 0 && parent.GetMembers("GetBindings").Length != 0)
                return true;

            foreach (ISymbol member in parent.GetMembers())
            {
                foreach (AttributeData attribute in member.GetAttributes())
                {
                    if (attribute.AttributeClass?.ToDisplayString() == AttributeName)
                        return true;
                }
            }
        }
        return false;
    }

    private static void Generate(SourceProductionContext output, ImmutableArray<BindingCandidate> items)
    {
        if (items.IsDefaultOrEmpty)
            return;

        SortedDictionary<string, List<BindingCandidate>> groups = new(StringComparer.Ordinal);
        foreach (BindingCandidate item in items)
        {
            foreach (BindingIssue issue in item.Issues)
                output.ReportDiagnostic(item.CreateDiagnostic(issue));
            if (item.Issues.Length != 0)
                continue;

            if (!groups.TryGetValue(item.TargetType, out List<BindingCandidate>? members))
            {
                members = new List<BindingCandidate>();
                groups.Add(item.TargetType, members);
            }
            members.Add(item);
        }

        if (groups.Count == 0)
            return;

        List<string> registrations = new(groups.Count);
        foreach (List<BindingCandidate> members in groups.Values)
        {
            members.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
            HashSet<string> ids = new(StringComparer.Ordinal);
            List<BindingCandidate> unique = new(members.Count);
            foreach (BindingCandidate member in members)
            {
                if (ids.Add(member.PropertyId))
                    unique.Add(member);
                else
                    output.ReportDiagnostic(member.CreateDiagnostic(new BindingIssue(BindingDiagnostics.DuplicateId, member.PropertyId)));
            }

            string hint = unique[0].TargetType.Substring("global::".Length).Replace("@", string.Empty) + ".Binding.g.cs";
            string source = BindingCodeEmitter.Emit(unique, registrations);
            output.AddSource(hint, SourceText.From(source, Encoding.UTF8));
        }
        output.AddSource("PropertyBindingRegistry.g.cs", SourceText.From(BindingCodeEmitter.EmitRegistry(registrations), Encoding.UTF8));
    }
}
