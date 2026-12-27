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

namespace Apotheosis.Generator.TimelineSlotGenerator;

/// <summary>解析 TimelineTargets.Types 并生成零反射槽位编译与运行时强类型绑定扩展。</summary>
[Generator(LanguageNames.CSharp)]
public sealed class TimelineSlotGenerator : IIncrementalGenerator
{
    private const string HostingNamespace = "Apotheosis.Runtime.Animation.Hosting";
    private const string TargetTypeShortName = "TimelineTargets";
    private const string TargetTypeMetadataName = HostingNamespace + "." + TargetTypeShortName;
    private const string TargetFieldName = "Types";
    private const string Category = "Apotheosis.TimelineSlotGenerator";

    private const string AggressiveInliningAttr = "[MethodImpl(MethodImplOptions.AggressiveInlining)]";

    private static readonly DiagnosticDescriptor InvalidEntry = new("APOT701", "时间轴目标表条目格式无效",
        "TimelineTargets.Types 中的条目格式无效：{0}", Category, DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor InvalidTargetTypeId = new("APOT702", "时间轴 targetType 标识非法",
        "TimelineTargets.Types 中的 targetType 键“{0}”非法：必须非空、仅含字母/数字/_/./且转 PascalCase 后为合法 C# 标识符", Category, DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor InvalidTargetType = new("APOT703", "时间轴目标类型非法",
        "TimelineTargets.Types 中键“{0}”对应的目标类型“{1}”无效：必须为公开可访问的非静态封闭引用类型", Category, DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor DuplicateKey = new("APOT704", "时间轴 targetType 键重复",
        "TimelineTargets.Types 中存在重复的 targetType 键“{0}”", Category, DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor NameCollision = new("APOT705", "时间轴生成成员名冲突",
        "TimelineTargets.Types 中的键“{0}”与“{1}”均转换为 PascalCase 名称“{2}”，导致常量或绑定方法名冲突", Category, DiagnosticSeverity.Error, true);

    private record struct TimelineSlotEntry(string Key, string PascalName, string TypeFullName);

    // 纯代码生成模型（不含 Location），避免插入空行或注释触发 TimelineTargets.g.cs 重生成。
    private record struct TimelineSlotModel(EquatableArray<TimelineSlotEntry> Entries);

    private record struct TimelineSlotIssue(DiagnosticDescriptor Rule, string Arg0, string Arg1, string Arg2, string Path, TextSpan Span, LinePositionSpan Lines)
    {
        public Diagnostic CreateDiagnostic()
        {
            Location location = string.IsNullOrEmpty(Path) ? Location.None : Location.Create(Path, Span, Lines);
            if (Rule.Id == "APOT705")
                return Diagnostic.Create(Rule, location, Arg0, Arg1, Arg2);
            if (Rule.Id == "APOT703")
                return Diagnostic.Create(Rule, location, Arg0, Arg1);
            return Diagnostic.Create(Rule, location, Arg0);
        }
    }

    private record struct TimelineSlotInspection(TimelineSlotModel Model, EquatableArray<TimelineSlotIssue> Diagnostics);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var parsed = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => IsCandidateField(node),
            static (ctx, ct) => InspectField(ctx, ct))
            .Where(static item => item.HasValue)
            .Select(static (item, _) => item!.Value);

        context.RegisterSourceOutput(parsed.Select(static (item, _) => item.Diagnostics),
            static (output, diagnostics) => ReportDiagnostics(output, diagnostics));

        context.RegisterSourceOutput(parsed.Select(static (item, _) => item.Model),
            static (output, model) => output.AddSource("TimelineTargets.g.cs", SourceText.From(Emit(model), Encoding.UTF8)));
    }

    private static bool IsCandidateField(SyntaxNode node)
        => node is VariableDeclaratorSyntax
        {
            Identifier.ValueText: TargetFieldName,
            Parent: VariableDeclarationSyntax
            {
                Parent: FieldDeclarationSyntax
                {
                    Parent: ClassDeclarationSyntax { Identifier.ValueText: TargetTypeShortName }
                }
            }
        };

    private static TimelineSlotInspection? InspectField(GeneratorSyntaxContext context, CancellationToken ct)
    {
        VariableDeclaratorSyntax declarator = (VariableDeclaratorSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(declarator, ct) is not IFieldSymbol field)
            return null;
        if (!field.IsStatic || !field.IsReadOnly)
            return null;
        if (field.ContainingType.ToDisplayString() != TargetTypeMetadataName)
            return null;

        Compilation compilation = context.SemanticModel.Compilation;
        if (!SymbolEqualityComparer.Default.Equals(field.ContainingAssembly, compilation.Assembly))
            return null;
        if (!IsSupportedDictionaryType(field.Type, out bool isTupleValue))
            return null;

        var entries = ImmutableArray.CreateBuilder<TimelineSlotEntry>();
        var issues = ImmutableArray.CreateBuilder<TimelineSlotIssue>();
        ExpressionSyntax? initValue = UnwrapParentheses(declarator.Initializer?.Value);
        if (initValue is not BaseObjectCreationExpressionSyntax creation)
        {
            Location loc = declarator.Initializer?.GetLocation() ?? declarator.GetLocation();
            issues.Add(CreateIssue(InvalidEntry, "字段 Types 必须使用集合或索引器初始化器创建字典", loc));
            return new TimelineSlotInspection(new TimelineSlotModel(EquatableArray<TimelineSlotEntry>.Empty), new EquatableArray<TimelineSlotIssue>(issues.ToImmutable()));
        }

        InitializerExpressionSyntax? initializer = creation.Initializer;
        if (initializer is null)
            return new TimelineSlotInspection(new TimelineSlotModel(EquatableArray<TimelineSlotEntry>.Empty), EquatableArray<TimelineSlotIssue>.Empty);

        HashSet<string> seenKeys = new(StringComparer.Ordinal);
        Dictionary<string, string> seenPascalNames = new(StringComparer.Ordinal)
        {
            // 预置 TimelineTargets 已有成员与类型名，避免生成重名常量触发编译错误。
            ["Types"] = "TimelineTargets.Types",
            ["GetSlotId"] = "TimelineTargets.GetSlotId",
            ["TimelineTargets"] = "TimelineTargets",
        };

        foreach (ExpressionSyntax expr in initializer.Expressions)
        {
            if (!TryExtractEntryExpressions(expr, out ExpressionSyntax? keyExpr, out ExpressionSyntax? valueExpr) || keyExpr is null || valueExpr is null)
            {
                string expectedSyntax = isTupleValue
                    ? "仅支持 [\"key\"] = (typeof(T), \"Category\") 或 { \"key\", (typeof(T), \"Category\") } 语法"
                    : "仅支持 [\"key\"] = typeof(T) 或 { \"key\", typeof(T) } 语法";
                issues.Add(CreateIssue(InvalidEntry, expectedSyntax, expr.GetLocation()));
                continue;
            }

            keyExpr = UnwrapParentheses(keyExpr)!;
            valueExpr = UnwrapParentheses(valueExpr)!;

            Optional<object?> keyConst = context.SemanticModel.GetConstantValue(keyExpr, ct);
            if (!keyConst.HasValue || keyConst.Value is not string key)
            {
                issues.Add(CreateIssue(InvalidEntry, "键必须是编译期字符串常量", keyExpr.GetLocation()));
                continue;
            }

            if (!TryExtractTargetTypeOf(valueExpr, isTupleValue, out TypeOfExpressionSyntax? typeOfExpr) || typeOfExpr is null)
            {
                string expectedValue = isTupleValue ? "(typeof(...), category) 元组表达式" : "typeof(...) 表达式";
                issues.Add(CreateIssue(InvalidEntry, $"键“{key}”的值必须是 {expectedValue}", valueExpr.GetLocation()));
                continue;
            }

            if (!TryToPascalCase(key, out string pascalName))
            {
                issues.Add(CreateIssue(InvalidTargetTypeId, key, keyExpr.GetLocation()));
                continue;
            }

            ITypeSymbol? targetType = context.SemanticModel.GetTypeInfo(typeOfExpr.Type, ct).Type;
            if (targetType is null || !IsValidTargetType(targetType, compilation))
            {
                string typeDisplay = targetType is null ? typeOfExpr.Type.ToString() : targetType.ToDisplayString();
                issues.Add(CreateIssue(InvalidTargetType, key, typeDisplay, typeOfExpr.GetLocation()));
                continue;
            }

            if (!seenKeys.Add(key))
            {
                issues.Add(CreateIssue(DuplicateKey, key, keyExpr.GetLocation()));
                continue;
            }

            if (seenPascalNames.TryGetValue(pascalName, out string? existingKey))
            {
                issues.Add(CreateIssue(NameCollision, key, existingKey, pascalName, keyExpr.GetLocation()));
                continue;
            }

            seenPascalNames.Add(pascalName, key);
            entries.Add(new TimelineSlotEntry(key, pascalName, targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
        }

        return new TimelineSlotInspection(
            new TimelineSlotModel(new EquatableArray<TimelineSlotEntry>(entries.ToImmutable())),
            new EquatableArray<TimelineSlotIssue>(issues.ToImmutable()));
    }

    private static bool IsSupportedDictionaryType(ITypeSymbol type, out bool isTupleValue)
    {
        isTupleValue = false;
        if (type is not INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 2 } named)
            return false;

        string defName = named.OriginalDefinition.ToDisplayString();
        if (defName != "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>"
            && defName != "System.Collections.Generic.Dictionary<TKey, TValue>")
            return false;

        if (named.TypeArguments[0].SpecialType != SpecialType.System_String)
            return false;

        ITypeSymbol valueType = named.TypeArguments[1];
        if (valueType.ToDisplayString() == "System.Type")
            return true;

        // 兼容命名或匿名二元组 (Type, string) / (Type Type, string Category) 及显式 ValueTuple<Type, string>。
        if (valueType is INamedTypeSymbol { IsTupleType: true, TupleElements.Length: 2 } tuple
            && tuple.TupleElements[0].Type.ToDisplayString() == "System.Type"
            && tuple.TupleElements[1].Type.SpecialType == SpecialType.System_String)
        {
            isTupleValue = true;
            return true;
        }

        if (valueType is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 2 } valueTuple
            && valueTuple.OriginalDefinition.ToDisplayString() == "System.ValueTuple<T1, T2>"
            && valueTuple.TypeArguments[0].ToDisplayString() == "System.Type"
            && valueTuple.TypeArguments[1].SpecialType == SpecialType.System_String)
        {
            isTupleValue = true;
            return true;
        }

        return false;
    }

    private static bool TryExtractTargetTypeOf(ExpressionSyntax valueExpr, bool isTupleValue, out TypeOfExpressionSyntax? typeOfExpr)
    {
        if (!isTupleValue)
        {
            typeOfExpr = valueExpr as TypeOfExpressionSyntax;
            return typeOfExpr is not null;
        }

        if (valueExpr is TupleExpressionSyntax { Arguments.Count: 2 } tupleExpr)
        {
            ExpressionSyntax? firstExpr = UnwrapParentheses(tupleExpr.Arguments[0].Expression);
            typeOfExpr = firstExpr as TypeOfExpressionSyntax;
            return typeOfExpr is not null;
        }

        typeOfExpr = null;
        return false;
    }

    private static ExpressionSyntax? UnwrapParentheses(ExpressionSyntax? expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
            expression = parenthesized.Expression;
        return expression;
    }

    private static bool TryExtractEntryExpressions(ExpressionSyntax expr, out ExpressionSyntax? keyExpr, out ExpressionSyntax? valueExpr)
    {
        // 支持索引器初始化器 ["key"] = typeof(T) 与集合初始化器 { "key", typeof(T) }。
        if (expr is AssignmentExpressionSyntax assign
            && assign.IsKind(SyntaxKind.SimpleAssignmentExpression)
            && assign.Left is ImplicitElementAccessSyntax { ArgumentList.Arguments.Count: 1 } access)
        {
            keyExpr = access.ArgumentList.Arguments[0].Expression;
            valueExpr = assign.Right;
            return true;
        }

        if (expr is InitializerExpressionSyntax complex
            && complex.IsKind(SyntaxKind.ComplexElementInitializerExpression)
            && complex.Expressions.Count == 2)
        {
            keyExpr = complex.Expressions[0];
            valueExpr = complex.Expressions[1];
            return true;
        }

        keyExpr = null;
        valueExpr = null;
        return false;
    }

    private static bool TryToPascalCase(string key, out string pascalName)
    {
        pascalName = string.Empty;
        if (string.IsNullOrEmpty(key))
            return false;

        StringBuilder sb = new(key.Length);
        bool capitalizeNext = true;
        for (int i = 0; i < key.Length; i++)
        {
            char c = key[i];
            if (c == '_' || c == '.')
            {
                capitalizeNext = true;
                continue;
            }

            bool isAsciiLetter = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
            bool isAsciiDigit = c >= '0' && c <= '9';
            if (!isAsciiLetter && !isAsciiDigit)
                return false;

            sb.Append(capitalizeNext ? char.ToUpperInvariant(c) : c);
            capitalizeNext = false;
        }

        if (sb.Length == 0)
            return false;

        string candidate = sb.ToString();
        if (!SyntaxFacts.IsValidIdentifier(candidate) || SyntaxFacts.GetKeywordKind(candidate) != SyntaxKind.None)
            return false;

        pascalName = candidate;
        return true;
    }

    private static bool IsValidTargetType(ITypeSymbol type, Compilation compilation)
    {
        if (type.TypeKind is TypeKind.Error or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.TypeParameter or TypeKind.Dynamic)
            return false;
        if (!type.IsReferenceType || type.IsStatic)
            return false;
        if (!compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
            return false;

        return IsPublicClosedType(type);
    }

    private static bool IsPublicClosedType(ITypeSymbol type)
    {
        if (type.TypeKind is TypeKind.Error or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.TypeParameter or TypeKind.Dynamic)
            return false;

        if (type is IArrayTypeSymbol arrayType)
            return IsPublicClosedType(arrayType.ElementType);

        if (type is not INamedTypeSymbol named)
            return false;

        if (named.IsUnboundGenericType)
            return false;

        for (INamedTypeSymbol? owner = named; owner is not null; owner = owner.ContainingType)
        {
            if (owner.DeclaredAccessibility != Accessibility.Public || owner.IsFileLocal)
                return false;

            ImmutableArray<ITypeSymbol> typeArgs = owner.TypeArguments;
            for (int i = 0; i < typeArgs.Length; i++)
            {
                if (!IsPublicClosedType(typeArgs[i]))
                    return false;
            }
        }

        return true;
    }

    private static TimelineSlotIssue CreateIssue(DiagnosticDescriptor rule, string arg0, Location location)
        => CreateIssue(rule, arg0, string.Empty, string.Empty, location);

    private static TimelineSlotIssue CreateIssue(DiagnosticDescriptor rule, string arg0, string arg1, Location location)
        => CreateIssue(rule, arg0, arg1, string.Empty, location);

    private static TimelineSlotIssue CreateIssue(DiagnosticDescriptor rule, string arg0, string arg1, string arg2, Location location)
    {
        FileLinePositionSpan lines = location.GetLineSpan();
        return new TimelineSlotIssue(rule, arg0, arg1, arg2, lines.Path, location.SourceSpan, lines.Span);
    }

    private static void ReportDiagnostics(SourceProductionContext output, EquatableArray<TimelineSlotIssue> diagnostics)
    {
        for (int i = 0; i < diagnostics.Length; i++)
            output.ReportDiagnostic(diagnostics[i].CreateDiagnostic());
    }

    private static string Emit(TimelineSlotModel model)
    {
        StringBuilder sb = new(4096);
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("using System;");
        sb.AppendLine("using System.IO;");
        sb.AppendLine("using System.Runtime.CompilerServices;");
        sb.AppendLine("using Apotheosis.Runtime.Animation.Serialization;");
        sb.AppendLine("using Apotheosis.Runtime.Animation.Timeline;");
        sb.AppendLine();
        sb.AppendLine($"namespace {HostingNamespace}");
        sb.AppendLine("{");
        sb.AppendLine($"    public static partial class {TargetTypeShortName}");
        sb.AppendLine("    {");
        for (int i = 0; i < model.Entries.Length; i++)
        {
            TimelineSlotEntry entry = model.Entries[i];
            sb.AppendLine($"        /// <summary>目标类型键 <c>\"{entry.Key}\"</c>。</summary>");
            sb.AppendLine($"        public const string {entry.PascalName} = \"{entry.Key}\";");
        }
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>由 <see cref=\"TimelineTargets.Types\"/> 源生成的零反射时间轴槽位编译与绑定扩展。</summary>");
        sb.AppendLine("    public static class TimelineTargetExtensions");
        sb.AppendLine("    {");
        sb.AppendLine($"        {AggressiveInliningAttr}");
        sb.AppendLine("        private static bool BindSlotCore<TTarget>(TimelineCompiler compiler, string slotId) where TTarget : class");
        sb.AppendLine("        {");
        sb.AppendLine("            compiler.BindSlot<TTarget>(slotId);");
        sb.AppendLine("            return true;");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>按全局目标类型键将槽位零反射注册到编译器。</summary>");
        sb.AppendLine("        public static bool TryBindSlotByTargetType(this TimelineCompiler compiler, string slotId, string targetType)");
        sb.AppendLine("        {");
        sb.AppendLine("            ArgumentNullException.ThrowIfNull(compiler);");
        sb.AppendLine("            return targetType switch");
        sb.AppendLine("            {");
        for (int i = 0; i < model.Entries.Length; i++)
        {
            TimelineSlotEntry entry = model.Entries[i];
            sb.AppendLine($"                \"{entry.Key}\" => BindSlotCore<{entry.TypeFullName}>(compiler, slotId),");
        }
        sb.AppendLine("                _ => false,");
        sb.AppendLine("            };");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>按时间轴配置中的槽位目标类型自动补齐尚未手动注册的槽位绑定。</summary>");
        sb.AppendLine("        public static TimelineCompiler BindSlotsFromData(this TimelineCompiler compiler, TimelineData data)");
        sb.AppendLine("        {");
        sb.AppendLine("            ArgumentNullException.ThrowIfNull(compiler);");
        sb.AppendLine("            ArgumentNullException.ThrowIfNull(data);");
        sb.AppendLine("            var slots = data.Slots;");
        sb.AppendLine("            if (slots is null)");
        sb.AppendLine("                return compiler;");
        sb.AppendLine("            for (int i = 0; i < slots.Count; i++)");
        sb.AppendLine("            {");
        sb.AppendLine("                var slot = slots[i];");
        sb.AppendLine("                if (slot is null || string.IsNullOrWhiteSpace(slot.SlotId) || compiler.HasSlot(slot.SlotId) || string.IsNullOrEmpty(slot.TargetType))");
        sb.AppendLine("                    continue;");
        sb.AppendLine("                if (!compiler.TryBindSlotByTargetType(slot.SlotId, slot.TargetType))");
        sb.AppendLine("                    throw new InvalidDataException($\"Unknown timeline targetType '{slot.TargetType}' for slot '{slot.SlotId}'.\");");
        sb.AppendLine("            }");
        sb.AppendLine("            return compiler;");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>自动补齐槽位目标类型并编译生成时间轴资产。</summary>");
        sb.AppendLine("        public static TimelineAsset CompileAuto(this TimelineCompiler compiler, TimelineData data)");
        sb.AppendLine("        {");
        sb.AppendLine("            ArgumentNullException.ThrowIfNull(compiler);");
        sb.AppendLine("            return compiler.Clone().BindSlotsFromData(data).Compile(data);");
        sb.AppendLine("        }");

        for (int i = 0; i < model.Entries.Length; i++)
        {
            TimelineSlotEntry entry = model.Entries[i];
            sb.AppendLine();
            sb.AppendLine($"        /// <summary>将目标绑定到 <c>\"{entry.Key}_0\"</c> 槽位。</summary>");
            sb.AppendLine($"        {AggressiveInliningAttr}");
            sb.AppendLine($"        public static bool TryBind{entry.PascalName}(this TimelineRuntime runtime, {entry.TypeFullName}? target)");
            sb.AppendLine($"            => runtime.TryBind(\"{entry.Key}_0\", target, out _);");
            sb.AppendLine();
            sb.AppendLine($"        /// <summary>按实例索引将目标绑定到 <c>\"{entry.Key}_{{index}}\"</c> 槽位。</summary>");
            sb.AppendLine($"        {AggressiveInliningAttr}");
            sb.AppendLine($"        public static bool TryBind{entry.PascalName}(this TimelineRuntime runtime, int index, {entry.TypeFullName}? target)");
            sb.AppendLine($"            => index >= 0 && runtime.TryBind(index == 0 ? \"{entry.Key}_0\" : $\"{entry.Key}_{{index}}\", target, out _);");
        }

        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.Replace("\r\n", "\n").ToString();
    }
}
