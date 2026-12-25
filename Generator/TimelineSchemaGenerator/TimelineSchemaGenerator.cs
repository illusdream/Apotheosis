using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Apotheosis.Generator.AssetPathGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Apotheosis.Generator.TimelineSchemaGenerator;

/// <summary>在主 Mod 编译期收集时间轴目标、多态事件/窗口与可绑定属性元数据，输出供外置编辑器离线读取的 Schema。</summary>
[Generator(LanguageNames.CSharp)]
public sealed class TimelineSchemaGenerator : IIncrementalGenerator
{
    private const string TmlLoadableMetadataName = "Terraria.ModLoader.ILoadable";
    private const string HostingNamespace = "Apotheosis.Runtime.Animation.Hosting";
    private const string TimelineTargetsShortName = "TimelineTargets";
    private const string TimelineTargetsMetadataName = HostingNamespace + "." + TimelineTargetsShortName;
    private const string TimelineTargetsFieldName = "Types";
    private const string VanillaPlayerRigMetadataName = "Apotheosis.Runtime.Animation.Skeleton.Adapters.VanillaPlayerRig";

    private const string DerivedAttrName = "Apotheosis.Runtime.Foundation.Serialization.JsonDerivedAttribute";
    private const string FieldAttrName = "Apotheosis.Runtime.Foundation.Serialization.JsonFieldAttribute";
    private const string IgnoreAttrName = "Apotheosis.Runtime.Foundation.Serialization.JsonIgnoreAttribute";
    private const string CtorAttrName = "Apotheosis.Runtime.Foundation.Serialization.JsonConstructorAttribute";
    private const string BindableAttrName = "Apotheosis.Runtime.Foundation.Binding.BindableAttribute";

    private const string TimelineEventBaseName = "Apotheosis.Runtime.Animation.Timeline.TimelineEvent";
    private const string TimelineWindowBaseName = "Apotheosis.Runtime.Animation.Timeline.TimelineWindow";
    private const string TimelineEventGenericBaseName = "Apotheosis.Runtime.Animation.Timeline.TimelineEvent<TTarget>";
    private const string TimelineWindowGenericBaseName = "Apotheosis.Runtime.Animation.Timeline.TimelineWindow<TTarget>";
    private const string TimelineEventInterfaceName = "Apotheosis.Runtime.Animation.Timeline.ITimelineEvent<TTarget>";
    private const string TimelineWindowInterfaceName = "Apotheosis.Runtime.Animation.Timeline.ITimelineWindow<TTarget>";

    private static readonly SymbolDisplayFormat ClrFullFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.None);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var envProvider = context.CompilationProvider.Select(static (compilation, _) => new TimelineSchemaEnvironment(
            HasTModLoader: compilation.GetTypeByMetadataName(TmlLoadableMetadataName) is not null,
            HasVanillaPlayerRig: compilation.GetTypeByMetadataName(VanillaPlayerRigMetadataName) is not null));

        var targetsProvider = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => IsCandidateTargetsField(node),
            static (ctx, ct) => InspectTargetsField(ctx, ct))
            .Where(static list => list.Length > 0)
            .Collect();

        var nodesProvider = context.SyntaxProvider.ForAttributeWithMetadataName(DerivedAttrName,
            static (node, _) => node is ClassDeclarationSyntax,
            static (ctx, ct) => InspectDerivedNode(ctx, ct))
            .Where(static node => node.HasValue)
            .Select(static (node, _) => node!.Value)
            .Collect();

        var bindableHostsProvider = context.SyntaxProvider.ForAttributeWithMetadataName(BindableAttrName,
            static (node, _) => node is PropertyDeclarationSyntax or VariableDeclaratorSyntax or IndexerDeclarationSyntax,
            static (ctx, ct) => InspectBindableHost(ctx.TargetSymbol, ct))
            .Where(static host => host.HasValue)
            .Select(static (host, _) => host!.Value)
            .Collect();

        var positionalBindableHostsProvider = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is ParameterSyntax { AttributeLists.Count: > 0, Parent.Parent: RecordDeclarationSyntax },
            static (ctx, ct) => InspectPositionalRecordBindableHost(ctx, ct))
            .Where(static host => host.HasValue)
            .Select(static (host, _) => host!.Value)
            .Collect();

        var combined = envProvider
            .Combine(targetsProvider)
            .Combine(nodesProvider)
            .Combine(bindableHostsProvider.Combine(positionalBindableHostsProvider))
            .Select(static (tuple, _) => BuildSchema(tuple.Left.Left.Left, tuple.Left.Left.Right, tuple.Left.Right, tuple.Right.Left, tuple.Right.Right));

        context.RegisterSourceOutput(combined, static (spc, schema) =>
        {
            if (!schema.HasValue)
                return;

            string source = TimelineSchemaEmitter.EmitSource(schema.Value);
            spc.AddSource("TimelineEditorSchema.g.cs", SourceText.From(source, Encoding.UTF8));
        });
    }

    private static bool IsCandidateTargetsField(SyntaxNode node)
        => node is VariableDeclaratorSyntax
        {
            Identifier.ValueText: TimelineTargetsFieldName,
            Parent: VariableDeclarationSyntax
            {
                Parent: FieldDeclarationSyntax
                {
                    Parent: ClassDeclarationSyntax { Identifier.ValueText: TimelineTargetsShortName }
                }
            }
        };

    private static EquatableArray<TimelineTargetSchemaModel> InspectTargetsField(GeneratorSyntaxContext context, CancellationToken ct)
    {
        VariableDeclaratorSyntax declarator = (VariableDeclaratorSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(declarator, ct) is not IFieldSymbol field)
            return EquatableArray<TimelineTargetSchemaModel>.Empty;
        if (!field.IsStatic || !field.IsReadOnly)
            return EquatableArray<TimelineTargetSchemaModel>.Empty;
        if (FormatFullTypeName(field.ContainingType) != TimelineTargetsMetadataName)
            return EquatableArray<TimelineTargetSchemaModel>.Empty;
        if (!SymbolEqualityComparer.Default.Equals(field.ContainingAssembly, context.SemanticModel.Compilation.Assembly))
            return EquatableArray<TimelineTargetSchemaModel>.Empty;

        ExpressionSyntax? initValue = UnwrapParentheses(declarator.Initializer?.Value);
        if (initValue is not BaseObjectCreationExpressionSyntax { Initializer: { } initializer })
            return EquatableArray<TimelineTargetSchemaModel>.Empty;

        var builder = ImmutableArray.CreateBuilder<TimelineTargetSchemaModel>();
        HashSet<string> seenKeys = new(StringComparer.Ordinal);
        foreach (ExpressionSyntax expr in initializer.Expressions)
        {
            if (!TryExtractDictionaryEntry(expr, out ExpressionSyntax? keyExpr, out ExpressionSyntax? valueExpr) || keyExpr is null || valueExpr is null)
                continue;

            keyExpr = UnwrapParentheses(keyExpr)!;
            valueExpr = UnwrapParentheses(valueExpr)!;
            Optional<object?> keyConst = context.SemanticModel.GetConstantValue(keyExpr, ct);
            if (!keyConst.HasValue || keyConst.Value is not string key || string.IsNullOrWhiteSpace(key))
                continue;
            if (valueExpr is not TypeOfExpressionSyntax typeOfExpr)
                continue;
            if (context.SemanticModel.GetTypeInfo(typeOfExpr.Type, ct).Type is not ITypeSymbol targetType || targetType.TypeKind == TypeKind.Error)
                continue;
            if (!seenKeys.Add(key))
                continue;

            string fullTypeName = FormatFullTypeName(targetType);
            EquatableArray<string> assignableSet = CollectAssignableTypeNames(targetType);
            TimelinePropertyTypeModel? inheritedProps = targetType is INamedTypeSymbol namedTarget ? CollectBindableHostForType(namedTarget) : null;
            builder.Add(new TimelineTargetSchemaModel(key, targetType.Name, fullTypeName, assignableSet, inheritedProps));
        }

        return new EquatableArray<TimelineTargetSchemaModel>(builder.ToImmutable());
    }

    private static EquatableArray<string> CollectAssignableTypeNames(ITypeSymbol targetType)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        for (ITypeSymbol? cur = targetType; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
            names.Add(FormatFullTypeName(cur));

        foreach (INamedTypeSymbol iface in targetType.AllInterfaces)
            names.Add(FormatFullTypeName(iface));

        string[] sorted = new string[names.Count];
        names.CopyTo(sorted);
        Array.Sort(sorted, StringComparer.Ordinal);
        return new EquatableArray<string>(ImmutableArray.CreateRange(sorted));
    }

    private static TimelineNodeSchemaModel? InspectDerivedNode(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol type)
            return null;
        if (type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsStatic || type.IsFileLocal || type.Arity != 0)
            return null;

        TimelineNodeKind? kind = ResolveTimelineNodeKind(type);
        if (!kind.HasValue)
            return null;

        AttributeData? derivedAttr = FindAttribute(type, DerivedAttrName);
        if (derivedAttr is null || derivedAttr.ConstructorArguments.Length == 0)
            return null;
        if (derivedAttr.ConstructorArguments[0].Value is not string typeId || string.IsNullOrWhiteSpace(typeId))
            return null;

        ResolveNodeTargetConstraints(type, kind.Value, out string? targetFullTypeName, out EquatableArray<string> allTargetConstraints);
        string? summary = ExtractSummary(type, ct);
        EquatableArray<TimelineFieldSchemaModel> fields = CollectNodeFields(type, kind.Value, ctx.SemanticModel.Compilation, ct);

        return new TimelineNodeSchemaModel(kind.Value, typeId, type.Name, targetFullTypeName, allTargetConstraints, EquatableArray<string>.Empty, summary, fields);
    }

    private static TimelineNodeKind? ResolveTimelineNodeKind(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? cur = type.BaseType; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            string full = FormatFullTypeName(cur);
            if (full == TimelineEventBaseName)
                return TimelineNodeKind.Event;
            if (full == TimelineWindowBaseName)
                return TimelineNodeKind.Window;
        }
        return null;
    }

    private static void ResolveNodeTargetConstraints(INamedTypeSymbol type, TimelineNodeKind kind, out string? primaryTargetFullTypeName,
        out EquatableArray<string> allConstraints)
    {
        string genericBaseMeta = kind == TimelineNodeKind.Event ? TimelineEventGenericBaseName : TimelineWindowGenericBaseName;
        string ifaceMeta = kind == TimelineNodeKind.Event ? TimelineEventInterfaceName : TimelineWindowInterfaceName;

        // 兼顾所有匹配的泛型基类与接口，防止因接口枚举顺序漏掉有效目标约束。
        List<string> collected = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        bool isUniversal = false;

        for (INamedTypeSymbol? cur = type.BaseType; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            if (cur.IsGenericType && cur.Arity == 1 && FormatFullTypeName(cur.OriginalDefinition) == genericBaseMeta)
                AddConstraint(cur.TypeArguments[0], collected, seen, ref isUniversal);
        }

        foreach (INamedTypeSymbol iface in type.AllInterfaces)
        {
            if (iface.IsGenericType && iface.Arity == 1 && FormatFullTypeName(iface.OriginalDefinition) == ifaceMeta)
                AddConstraint(iface.TypeArguments[0], collected, seen, ref isUniversal);
        }

        if (isUniversal || collected.Count == 0)
        {
            primaryTargetFullTypeName = null;
            allConstraints = EquatableArray<string>.Empty;
            return;
        }

        primaryTargetFullTypeName = collected[0];
        collected.Sort(StringComparer.Ordinal);
        allConstraints = new EquatableArray<string>(ImmutableArray.CreateRange(collected));
    }

    private static void AddConstraint(ITypeSymbol arg, List<string> collected, HashSet<string> seen, ref bool isUniversal)
    {
        if (arg.SpecialType == SpecialType.System_Object)
        {
            isUniversal = true;
            return;
        }

        string full = FormatFullTypeName(arg);
        if (seen.Add(full))
            collected.Add(full);
    }

    private static EquatableArray<TimelineFieldSchemaModel> CollectNodeFields(INamedTypeSymbol type, TimelineNodeKind kind, Compilation compilation, CancellationToken ct)
    {
        List<INamedTypeSymbol> chain = new();
        for (INamedTypeSymbol? cur = type; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
            chain.Add(cur);
        chain.Reverse();

        IMethodSymbol? primaryCtor = FindBestConstructor(type);
        List<TimelineFieldSchemaModel> fields = new();
        Dictionary<string, int> indexByMember = new(StringComparer.Ordinal);

        foreach (INamedTypeSymbol declaring in chain)
        {
            string declaringFull = FormatFullTypeName(declaring);
            if (declaringFull == TimelineEventBaseName || declaringFull == TimelineWindowBaseName)
                continue;

            foreach (ISymbol member in declaring.GetMembers())
            {
                if (member is not (IFieldSymbol or IPropertySymbol) || member.IsImplicitlyDeclared || member.IsStatic)
                    continue;
                if (FindAttribute(member, IgnoreAttrName) is not null)
                    continue;

                AttributeData? fieldAttr = FindAttribute(member, FieldAttrName);
                if (fieldAttr is null)
                    continue;

                if (member is IFieldSymbol f && f.IsConst)
                    continue;
                if (member is IPropertySymbol p && (p.IsIndexer || p.ReturnsByRef || p.ReturnsByRefReadonly))
                    continue;

                string jsonName = member.Name;
                if (fieldAttr.ConstructorArguments.Length > 0 && fieldAttr.ConstructorArguments[0].Value is string explicitName && !string.IsNullOrWhiteSpace(explicitName))
                    jsonName = explicitName;

                // 排除基类保留的时间戳字段。
                if ((kind == TimelineNodeKind.Event && jsonName == "t")
                    || (kind == TimelineNodeKind.Window && (jsonName == "start" || jsonName == "end")))
                {
                    continue;
                }

                ITypeSymbol memberType = member is IFieldSymbol fieldSym ? fieldSym.Type : ((IPropertySymbol)member).Type;
                MapFieldType(memberType, out string valueType, out bool isNullable, out bool hasEnumValues, out EquatableArray<string> enumValues, out INamedTypeSymbol? enumSymbol);

                ResolveDefaultValue(member, memberType, jsonName, valueType, isNullable, enumSymbol, enumValues, primaryCtor, compilation, ct,
                    out bool hasDefault, out TimelineJsonValue defaultValue);
                string? summary = ExtractSummary(member, ct);
                TimelineFieldSchemaModel model = new(jsonName, valueType, isNullable, hasEnumValues, enumValues, hasDefault, defaultValue, summary);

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

        return new EquatableArray<TimelineFieldSchemaModel>(ImmutableArray.CreateRange(fields));
    }

    private static void MapFieldType(ITypeSymbol type, out string valueType, out bool isNullable, out bool hasEnumValues,
        out EquatableArray<string> enumValues, out INamedTypeSymbol? enumSymbol)
    {
        isNullable = false;
        hasEnumValues = false;
        enumValues = EquatableArray<string>.Empty;
        enumSymbol = null;

        ITypeSymbol underlying = type;
        if (type is INamedTypeSymbol nullableNamed && nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            isNullable = true;
            underlying = nullableNamed.TypeArguments[0];
        }
        else if (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated)
        {
            isNullable = true;
            underlying = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        }

        switch (underlying.SpecialType)
        {
            case SpecialType.System_Boolean:
                valueType = "bool";
                return;
            case SpecialType.System_Byte:
                valueType = "byte";
                return;
            case SpecialType.System_Int16:
                valueType = "short";
                return;
            case SpecialType.System_UInt16:
                valueType = "ushort";
                return;
            case SpecialType.System_Int32:
                valueType = "int";
                return;
            case SpecialType.System_Single:
                valueType = "float";
                return;
            case SpecialType.System_Double:
                valueType = "double";
                return;
            case SpecialType.System_String:
                valueType = "string";
                return;
        }

        string fullName = FormatFullTypeName(underlying);
        switch (fullName)
        {
            case "Microsoft.Xna.Framework.Vector2":
                valueType = "vec2";
                return;
            case "Microsoft.Xna.Framework.Vector3":
                valueType = "vec3";
                return;
            case "Microsoft.Xna.Framework.Vector4":
                valueType = "vec4";
                return;
            case "Microsoft.Xna.Framework.Color":
                valueType = "color";
                return;
        }

        if (underlying.TypeKind == TypeKind.Enum && underlying is INamedTypeSymbol enumNamed)
        {
            valueType = "enum";
            hasEnumValues = true;
            enumSymbol = enumNamed;
            var names = ImmutableArray.CreateBuilder<string>();
            foreach (ISymbol member in enumNamed.GetMembers())
            {
                if (member is IFieldSymbol { HasConstantValue: true } enumField)
                    names.Add(enumField.Name);
            }
            enumValues = new EquatableArray<string>(names.ToImmutable());
            return;
        }

        valueType = "json";
    }

    private static void ResolveDefaultValue(ISymbol member, ITypeSymbol memberType, string jsonName, string valueType, bool isNullable,
        INamedTypeSymbol? enumSymbol, EquatableArray<string> enumValues, IMethodSymbol? ctor, Compilation compilation, CancellationToken ct,
        out bool hasDefault, out TimelineJsonValue defaultValue)
    {
        // 1. 优先从属性/字段声明的初始化器语法提取默认值；存在但无法静态解析时明确标记无默认值，避免编造零值或 null。
        InitializerParseStatus initStatus = TryExtractMemberInitializer(member, valueType, isNullable, enumSymbol, enumValues, compilation, ct, out TimelineJsonValue initVal);
        if (initStatus == InitializerParseStatus.Parsed)
        {
            hasDefault = true;
            defaultValue = initVal;
            return;
        }
        if (initStatus == InitializerParseStatus.Unparseable)
        {
            hasDefault = false;
            defaultValue = TimelineJsonValue.Null;
            return;
        }

        // 2. 其次从构造函数匹配参数提取编译期默认值；值类型可选参数 default 在 Roslyn 中表现为 null，须转为对应零值。
        if (ctor is not null)
        {
            foreach (IParameterSymbol param in ctor.Parameters)
            {
                bool nameMatched = string.Equals(param.Name, member.Name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(param.Name, jsonName, StringComparison.OrdinalIgnoreCase);
                if (nameMatched && SymbolEqualityComparer.Default.Equals(param.Type, memberType) && param.HasExplicitDefaultValue)
                {
                    if (param.ExplicitDefaultValue is null)
                    {
                        if (memberType.IsValueType && !isNullable)
                        {
                            TryBuildZeroValue(valueType, isNullable, enumSymbol, enumValues, useZeroColor: true, out hasDefault, out defaultValue);
                            return;
                        }
                        hasDefault = true;
                        defaultValue = TimelineJsonValue.Null;
                        return;
                    }
                    if (TryConvertConstantToJsonValue(param.ExplicitDefaultValue, valueType, enumSymbol, out TimelineJsonValue ctorVal))
                    {
                        hasDefault = true;
                        defaultValue = ctorVal;
                        return;
                    }
                }
            }
        }

        // 3. 回退到类型默认零值；非空退化 json 字段无安全零值，标记为无默认值。
        TryBuildZeroValue(valueType, isNullable, enumSymbol, enumValues, useZeroColor: false, out hasDefault, out defaultValue);
    }

    private enum InitializerParseStatus
    {
        /// <summary>成员声明不包含初始化器。</summary>
        None = 0,

        /// <summary>成功解析出编译期默认值。</summary>
        Parsed = 1,

        /// <summary>存在初始化器但无法静态求值，应省略默认值。</summary>
        Unparseable = 2,
    }

    private static void TryBuildZeroValue(string valueType, bool isNullable, INamedTypeSymbol? enumSymbol, EquatableArray<string> enumValues,
        bool useZeroColor, out bool hasDefault, out TimelineJsonValue value)
    {
        if (isNullable)
        {
            hasDefault = true;
            value = TimelineJsonValue.Null;
            return;
        }

        switch (valueType)
        {
            case "bool":
                hasDefault = true;
                value = TimelineJsonValue.FromBool(false);
                return;
            case "byte":
            case "short":
            case "ushort":
            case "int":
                hasDefault = true;
                value = TimelineJsonValue.FromInt64(0L);
                return;
            case "float":
                hasDefault = true;
                value = TimelineJsonValue.FromSingle(0f);
                return;
            case "double":
                hasDefault = true;
                value = TimelineJsonValue.FromDouble(0d);
                return;
            case "string":
                hasDefault = true;
                value = TimelineJsonValue.FromString(string.Empty);
                return;
            case "vec2":
                hasDefault = true;
                value = MakeNumbers(0d, 0d);
                return;
            case "vec3":
                hasDefault = true;
                value = MakeNumbers(0d, 0d, 0d);
                return;
            case "vec4":
                hasDefault = true;
                value = MakeNumbers(0d, 0d, 0d, 0d);
                return;
            case "color":
                hasDefault = true;
                value = useZeroColor ? MakeNumbers(0d, 0d, 0d, 0d) : MakeNumbers(255d, 255d, 255d, 255d);
                return;
            case "enum":
                string? zeroName = FindZeroEnumMemberName(enumSymbol, enumValues);
                if (zeroName is not null)
                {
                    hasDefault = true;
                    value = TimelineJsonValue.FromString(zeroName);
                }
                else
                {
                    hasDefault = false;
                    value = TimelineJsonValue.Null;
                }
                return;
            default:
                // 退化非空 json 字段无法给出合法通用零值，省略 defaultValue。
                hasDefault = false;
                value = TimelineJsonValue.Null;
                return;
        }
    }

    private static string? FindZeroEnumMemberName(INamedTypeSymbol? enumSymbol, EquatableArray<string> enumValues)
    {
        if (enumSymbol is not null)
        {
            foreach (ISymbol member in enumSymbol.GetMembers())
            {
                if (member is IFieldSymbol { HasConstantValue: true } enumField && ToUInt64Key(enumField.ConstantValue) == 0UL)
                    return enumField.Name;
            }
        }
        return enumValues.Length > 0 ? enumValues[0] : null;
    }

    private static InitializerParseStatus TryExtractMemberInitializer(ISymbol member, string valueType, bool isNullable, INamedTypeSymbol? enumSymbol,
        EquatableArray<string> enumValues, Compilation compilation, CancellationToken ct, out TimelineJsonValue result)
    {
        foreach (SyntaxReference syntaxRef in member.DeclaringSyntaxReferences)
        {
            SyntaxNode syntax = syntaxRef.GetSyntax(ct);
            ExpressionSyntax? expr = null;
            if (syntax is PropertyDeclarationSyntax propDecl)
                expr = propDecl.Initializer?.Value;
            else if (syntax is VariableDeclaratorSyntax varDecl)
                expr = varDecl.Initializer?.Value;

            if (expr is null)
                continue;

            expr = UnwrapParentheses(expr)!;
            if (expr is DefaultExpressionSyntax or LiteralExpressionSyntax { RawKind: (int)SyntaxKind.DefaultLiteralExpression })
            {
                TryBuildZeroValue(valueType, isNullable, enumSymbol, enumValues, useZeroColor: true, out bool hasZero, out result);
                return hasZero ? InitializerParseStatus.Parsed : InitializerParseStatus.Unparseable;
            }

            SemanticModel model = compilation.GetSemanticModel(expr.SyntaxTree);
            Optional<object?> constVal = model.GetConstantValue(expr, ct);
            if (constVal.HasValue && TryConvertConstantToJsonValue(constVal.Value, valueType, enumSymbol, out result))
                return InitializerParseStatus.Parsed;

            if (TryEvaluateStaticVectorOrColor(expr, model, valueType, ct, out result))
                return InitializerParseStatus.Parsed;

            result = TimelineJsonValue.Null;
            return InitializerParseStatus.Unparseable;
        }

        result = TimelineJsonValue.Null;
        return InitializerParseStatus.None;
    }

    private static bool TryEvaluateStaticVectorOrColor(ExpressionSyntax expr, SemanticModel model, string valueType, CancellationToken ct, out TimelineJsonValue result)
    {
        if (expr is MemberAccessExpressionSyntax memberAccess)
        {
            string memberName = memberAccess.Name.Identifier.ValueText;
            ITypeSymbol? exprType = model.GetTypeInfo(expr, ct).Type;
            string typeFull = exprType is not null ? FormatFullTypeName(exprType) : string.Empty;

            if (valueType == "vec2" && (typeFull == "Microsoft.Xna.Framework.Vector2" || memberAccess.Expression.ToString().EndsWith("Vector2", StringComparison.Ordinal)))
            {
                if (memberName == "Zero") { result = MakeNumbers(0d, 0d); return true; }
                if (memberName == "One") { result = MakeNumbers(1d, 1d); return true; }
                if (memberName == "UnitX") { result = MakeNumbers(1d, 0d); return true; }
                if (memberName == "UnitY") { result = MakeNumbers(0d, 1d); return true; }
            }
            if (valueType == "vec3" && (typeFull == "Microsoft.Xna.Framework.Vector3" || memberAccess.Expression.ToString().EndsWith("Vector3", StringComparison.Ordinal)))
            {
                if (memberName == "Zero") { result = MakeNumbers(0d, 0d, 0d); return true; }
                if (memberName == "One") { result = MakeNumbers(1d, 1d, 1d); return true; }
            }
            if (valueType == "vec4" && (typeFull == "Microsoft.Xna.Framework.Vector4" || memberAccess.Expression.ToString().EndsWith("Vector4", StringComparison.Ordinal)))
            {
                if (memberName == "Zero") { result = MakeNumbers(0d, 0d, 0d, 0d); return true; }
                if (memberName == "One") { result = MakeNumbers(1d, 1d, 1d, 1d); return true; }
            }
            if (valueType == "color" && (typeFull == "Microsoft.Xna.Framework.Color" || memberAccess.Expression.ToString().EndsWith("Color", StringComparison.Ordinal)))
            {
                if (memberName == "White") { result = MakeNumbers(255d, 255d, 255d, 255d); return true; }
                if (memberName == "Transparent") { result = MakeNumbers(0d, 0d, 0d, 0d); return true; }
                if (memberName == "Black") { result = MakeNumbers(0d, 0d, 0d, 255d); return true; }
            }
        }

        if (expr is BaseObjectCreationExpressionSyntax { ArgumentList: { } argList }
            && valueType is "vec2" or "vec3" or "vec4" or "color")
        {
            int expectedLen = valueType switch
            {
                "vec2" => 2,
                "vec3" => 3,
                _ => 4,
            };
            if (argList.Arguments.Count == expectedLen)
            {
                var builder = ImmutableArray.CreateBuilder<double>(expectedLen);
                bool allConst = true;
                for (int i = 0; i < argList.Arguments.Count; i++)
                {
                    Optional<object?> argConst = model.GetConstantValue(argList.Arguments[i].Expression, ct);
                    if (!argConst.HasValue || !TryToDouble(argConst.Value, out double num))
                    {
                        allConst = false;
                        break;
                    }
                    builder.Add(num);
                }

                if (allConst)
                {
                    result = TimelineJsonValue.FromNumbers(new EquatableArray<double>(builder.ToImmutable()));
                    return true;
                }
            }
        }

        result = TimelineJsonValue.Null;
        return false;
    }

    private static TimelineJsonValue MakeNumbers(params double[] values)
        => TimelineJsonValue.FromNumbers(new EquatableArray<double>(ImmutableArray.CreateRange(values)));

    private static bool TryConvertConstantToJsonValue(object? raw, string valueType, INamedTypeSymbol? enumSymbol, out TimelineJsonValue result)
    {
        if (raw is null)
        {
            result = TimelineJsonValue.Null;
            return true;
        }

        if (valueType == "enum" && enumSymbol is not null)
        {
            ulong targetKey = ToUInt64Key(raw);
            foreach (ISymbol member in enumSymbol.GetMembers())
            {
                if (member is IFieldSymbol { HasConstantValue: true } enumField && ToUInt64Key(enumField.ConstantValue) == targetKey)
                {
                    result = TimelineJsonValue.FromString(enumField.Name);
                    return true;
                }
            }
        }

        switch (raw)
        {
            case bool b:
                result = TimelineJsonValue.FromBool(b);
                return true;
            case byte u8:
                result = TimelineJsonValue.FromInt64(u8);
                return true;
            case sbyte i8:
                result = TimelineJsonValue.FromInt64(i8);
                return true;
            case short i16:
                result = TimelineJsonValue.FromInt64(i16);
                return true;
            case ushort u16:
                result = TimelineJsonValue.FromInt64(u16);
                return true;
            case int i32:
                result = valueType == "float" ? TimelineJsonValue.FromSingle(i32) : TimelineJsonValue.FromInt64(i32);
                return true;
            case uint u32:
                result = TimelineJsonValue.FromInt64(u32);
                return true;
            case long i64:
                result = TimelineJsonValue.FromInt64(i64);
                return true;
            case float f:
                result = TimelineJsonValue.FromSingle(f);
                return true;
            case double d:
                result = valueType == "float" ? TimelineJsonValue.FromSingle((float)d) : TimelineJsonValue.FromDouble(d);
                return true;
            case string s:
                result = TimelineJsonValue.FromString(s);
                return true;
            default:
                result = TimelineJsonValue.Null;
                return false;
        }
    }

    private static bool TryToDouble(object? raw, out double value)
    {
        switch (raw)
        {
            case byte u8: value = u8; return true;
            case sbyte i8: value = i8; return true;
            case short i16: value = i16; return true;
            case ushort u16: value = u16; return true;
            case int i32: value = i32; return true;
            case uint u32: value = u32; return true;
            case long i64: value = i64; return true;
            case float f when TimelineJsonValue.IsFiniteSingle(f): value = f; return true;
            case double d when TimelineJsonValue.IsFiniteDouble(d): value = d; return true;
            default: value = 0d; return false;
        }
    }

    private static IMethodSymbol? FindBestConstructor(INamedTypeSymbol type)
    {
        IMethodSymbol? fallback = null;
        foreach (IMethodSymbol ctor in type.InstanceConstructors)
        {
            if (ctor.IsStatic || ctor.Parameters.Length == 0)
                continue;
            if (FindAttribute(ctor, CtorAttrName) is not null)
                return ctor;
            fallback ??= ctor;
        }
        return fallback;
    }

    private static TimelinePropertyTypeModel? InspectPositionalRecordBindableHost(GeneratorSyntaxContext context, CancellationToken ct)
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
                if (attribute.AttributeClass is not null && FormatFullTypeName(attribute.AttributeClass) == BindableAttrName
                    && attribute.ApplicationSyntaxReference is { } reference
                    && reference.SyntaxTree == parameter.SyntaxTree && parameter.Span.Contains(reference.Span))
                {
                    return InspectBindableHost(member, ct);
                }
            }
        }
        return null;
    }

    private static TimelinePropertyTypeModel? InspectBindableHost(ISymbol member, CancellationToken ct)
    {
        _ = ct;
        INamedTypeSymbol target = member.ContainingType;
        if (!IsFirstDeclaredBindableMember(target, member))
            return null;

        return CollectBindableHostForType(target);
    }

    private static bool IsFirstDeclaredBindableMember(INamedTypeSymbol target, ISymbol member)
    {
        // 每个宿主类仅在首个声明的 [Bindable] 成员处遍历祖先链一次，避免多属性宿主重复扫描。
        foreach (ISymbol cur in target.GetMembers())
        {
            if (cur is not (IPropertySymbol or IFieldSymbol) || cur.IsStatic)
                continue;
            if (FindAttribute(cur, BindableAttrName) is null)
                continue;
            return SymbolEqualityComparer.Default.Equals(cur, member);
        }
        return false;
    }

    private static TimelinePropertyTypeModel? CollectBindableHostForType(INamedTypeSymbol target)
    {
        if (target.TypeKind != TypeKind.Class || target.IsAbstract || target.IsStatic || target.IsFileLocal || target.Arity != 0)
            return null;

        // 沿 BaseType 向上合并全部基类 [Bindable] 属性，派生类同名属性优先。
        Dictionary<string, TimelinePropertyMemberModel> merged = new(StringComparer.Ordinal);
        for (INamedTypeSymbol? cur = target; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            foreach (ISymbol curMember in cur.GetMembers())
            {
                if (curMember is not (IPropertySymbol or IFieldSymbol) || curMember.IsStatic)
                    continue;

                AttributeData? bindAttr = FindAttribute(curMember, BindableAttrName);
                if (bindAttr is null)
                    continue;

                if (!TryBuildBindableProperty(curMember, bindAttr, out TimelinePropertyMemberModel propModel))
                    continue;

                if (!merged.ContainsKey(propModel.Name))
                    merged.Add(propModel.Name, propModel);
            }
        }

        if (merged.Count == 0)
            return null;

        List<TimelinePropertyMemberModel> sorted = new(merged.Values);
        sorted.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return new TimelinePropertyTypeModel(target.Name, FormatFullTypeName(target), new EquatableArray<TimelinePropertyMemberModel>(ImmutableArray.CreateRange(sorted)));
    }

    private static bool TryBuildBindableProperty(ISymbol member, AttributeData attribute, out TimelinePropertyMemberModel model)
    {
        bool canRead = false;
        bool canWrite = false;
        ITypeSymbol valueType;

        if (member is IPropertySymbol property)
        {
            if (property.IsIndexer || property.ReturnsByRef || property.ReturnsByRefReadonly)
            {
                model = default;
                return false;
            }
            valueType = property.Type;
            if (IsExternallyAccessible(property))
            {
                canRead = property.GetMethod is not null && IsExternallyAccessible(property.GetMethod);
                canWrite = property.SetMethod is { IsInitOnly: false } setter && IsExternallyAccessible(setter);
            }
        }
        else if (member is IFieldSymbol field)
        {
            if (field.IsConst)
            {
                model = default;
                return false;
            }
            valueType = field.Type;
            canRead = IsExternallyAccessible(field);
            canWrite = canRead && !field.IsReadOnly;
        }
        else
        {
            model = default;
            return false;
        }

        if (!canRead && !canWrite)
        {
            model = default;
            return false;
        }

        string? propertyId = attribute.ConstructorArguments.Length == 0 ? member.Name : attribute.ConstructorArguments[0].Value as string;
        foreach (KeyValuePair<string, TypedConstant> arg in attribute.NamedArguments)
        {
            if (arg.Key == "Id")
                propertyId = arg.Value.Value as string;
        }
        if (string.IsNullOrWhiteSpace(propertyId))
        {
            model = default;
            return false;
        }

        string valueTypeId = MapPropertyCodecTypeId(valueType);
        model = new TimelinePropertyMemberModel(propertyId!, valueTypeId, canRead, canWrite);
        return true;
    }

    private static string MapPropertyCodecTypeId(ITypeSymbol type)
    {
        ITypeSymbol underlying = type;
        if (type is INamedTypeSymbol nullableNamed && nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            underlying = nullableNamed.TypeArguments[0];
        else if (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated)
            underlying = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);

        switch (underlying.SpecialType)
        {
            case SpecialType.System_Boolean: return "bool";
            case SpecialType.System_Byte: return "byte";
            case SpecialType.System_Int16: return "short";
            case SpecialType.System_UInt16: return "ushort";
            case SpecialType.System_Int32: return "int";
            case SpecialType.System_Single: return "float";
            case SpecialType.System_Double: return "double";
            case SpecialType.System_String: return "string";
        }

        return FormatFullTypeName(underlying) switch
        {
            "Apotheosis.Runtime.Foundation.Mathematics.Angle" => "angle",
            "Microsoft.Xna.Framework.Vector2" => "vec2",
            "Microsoft.Xna.Framework.Vector3" => "vec3",
            "Microsoft.Xna.Framework.Vector4" => "vec4",
            "Microsoft.Xna.Framework.Quaternion" => "quat",
            "Microsoft.Xna.Framework.Color" => "color",
            "Apotheosis.Runtime.Foundation.Transform.Transform3D" => "transform3d",
            _ => underlying.Name,
        };
    }

    private static TimelineEditorSchemaModel? BuildSchema(TimelineSchemaEnvironment env, ImmutableArray<EquatableArray<TimelineTargetSchemaModel>> targetGroups,
        ImmutableArray<TimelineNodeSchemaModel> rawNodes, ImmutableArray<TimelinePropertyTypeModel> bindableHosts,
        ImmutableArray<TimelinePropertyTypeModel> positionalBindableHosts)
    {
        // 非主 Mod 编译（如 ApotheosisEditor）直接跳过，避免误产出或覆盖主 Mod Schema。
        if (!env.HasTModLoader)
            return null;

        SortedDictionary<string, TimelineTargetSchemaModel> targetMap = new(StringComparer.Ordinal);
        for (int i = 0; i < targetGroups.Length; i++)
        {
            EquatableArray<TimelineTargetSchemaModel> group = targetGroups[i];
            for (int j = 0; j < group.Length; j++)
            {
                TimelineTargetSchemaModel entry = group[j];
                if (!targetMap.ContainsKey(entry.Key))
                    targetMap.Add(entry.Key, entry);
            }
        }

        List<TimelineTargetSchemaModel> targets = new(targetMap.Values);

        SortedDictionary<string, TimelineNodeSchemaModel> eventMap = new(StringComparer.Ordinal);
        SortedDictionary<string, TimelineNodeSchemaModel> windowMap = new(StringComparer.Ordinal);
        for (int i = 0; i < rawNodes.Length; i++)
        {
            TimelineNodeSchemaModel raw = rawNodes[i];
            EquatableArray<string> compatibleTargets = ResolveCompatibleTargets(raw.AllTargetFullTypeNames, targets);
            TimelineNodeSchemaModel resolved = new(raw.Kind, raw.TypeId, raw.TypeName, raw.TargetFullTypeName, raw.AllTargetFullTypeNames, compatibleTargets, raw.Summary, raw.Fields);

            if (raw.Kind == TimelineNodeKind.Event)
            {
                if (!eventMap.ContainsKey(resolved.TypeId))
                    eventMap.Add(resolved.TypeId, resolved);
            }
            else
            {
                if (!windowMap.ContainsKey(resolved.TypeId))
                    windowMap.Add(resolved.TypeId, resolved);
            }
        }

        SortedDictionary<string, TimelinePropertyTypeModel> propMap = new(StringComparer.Ordinal);
        AddPropertyHosts(propMap, bindableHosts);
        AddPropertyHosts(propMap, positionalBindableHosts);

        // 补扫 TimelineTargets.Types 中纯继承基类 [Bindable] 的具体目标类。
        for (int i = 0; i < targets.Count; i++)
        {
            if (targets[i].InheritedProperties is { } targetHost && !propMap.ContainsKey(targetHost.FullTypeName))
                propMap.Add(targetHost.FullTypeName, targetHost);
        }

        if (env.HasVanillaPlayerRig)
            MergeVanillaPlayerRigProperties(propMap);

        return new TimelineEditorSchemaModel(
            new EquatableArray<TimelineTargetSchemaModel>(ImmutableArray.CreateRange(targets)),
            new EquatableArray<TimelineNodeSchemaModel>(ImmutableArray.CreateRange(eventMap.Values)),
            new EquatableArray<TimelineNodeSchemaModel>(ImmutableArray.CreateRange(windowMap.Values)),
            new EquatableArray<TimelinePropertyTypeModel>(ImmutableArray.CreateRange(propMap.Values)));
    }

    private static EquatableArray<string> ResolveCompatibleTargets(EquatableArray<string> targetConstraints, List<TimelineTargetSchemaModel> targets)
    {
        if (targetConstraints.Length == 0)
            return EquatableArray<string>.Empty;

        var matched = ImmutableArray.CreateBuilder<string>();
        for (int i = 0; i < targets.Count; i++)
        {
            TimelineTargetSchemaModel candidate = targets[i];
            for (int j = 0; j < targetConstraints.Length; j++)
            {
                string constraint = targetConstraints[j];
                if (string.Equals(candidate.FullTypeName, constraint, StringComparison.Ordinal)
                    || ContainsString(candidate.AssignableFullTypeNames, constraint))
                {
                    matched.Add(candidate.Key);
                    break;
                }
            }
        }

        return new EquatableArray<string>(matched.ToImmutable());
    }

    private static void AddPropertyHosts(SortedDictionary<string, TimelinePropertyTypeModel> map, ImmutableArray<TimelinePropertyTypeModel> hosts)
    {
        for (int i = 0; i < hosts.Length; i++)
        {
            TimelinePropertyTypeModel host = hosts[i];
            if (!map.ContainsKey(host.FullTypeName))
                map.Add(host.FullTypeName, host);
        }
    }

    private static void MergeVanillaPlayerRigProperties(SortedDictionary<string, TimelinePropertyTypeModel> propMap)
    {
        // VanillaPlayerRig 通过模块初始化器手动注册 5 个离散通道，与 LiveLinkPropertyBridge / EditorCodecs 保持一致。
        TimelinePropertyMemberModel[] manual =
        [
            new("BackArmStretch", "CompositeArmStretchAmount", true, true),
            new("BodyFrame", "int", true, true),
            new("Direction", "int", true, true),
            new("FrontArmStretch", "CompositeArmStretchAmount", true, true),
            new("LegFrame", "int", true, true),
        ];

        if (!propMap.TryGetValue(VanillaPlayerRigMetadataName, out TimelinePropertyTypeModel existing))
        {
            propMap.Add(VanillaPlayerRigMetadataName, new TimelinePropertyTypeModel(
                "VanillaPlayerRig",
                VanillaPlayerRigMetadataName,
                new EquatableArray<TimelinePropertyMemberModel>(ImmutableArray.CreateRange(manual))));
            return;
        }

        Dictionary<string, TimelinePropertyMemberModel> merged = new(StringComparer.Ordinal);
        for (int i = 0; i < existing.Properties.Length; i++)
            merged[existing.Properties[i].Name] = existing.Properties[i];
        for (int i = 0; i < manual.Length; i++)
        {
            if (!merged.ContainsKey(manual[i].Name))
                merged.Add(manual[i].Name, manual[i]);
        }

        List<TimelinePropertyMemberModel> sorted = new(merged.Values);
        sorted.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        propMap[VanillaPlayerRigMetadataName] = new TimelinePropertyTypeModel(
            existing.TypeName,
            existing.FullTypeName,
            new EquatableArray<TimelinePropertyMemberModel>(ImmutableArray.CreateRange(sorted)));
    }

    private static string? ExtractSummary(ISymbol symbol, CancellationToken ct)
    {
        string? xml = symbol.GetDocumentationCommentXml(expandIncludes: false, cancellationToken: ct);
        if (!string.IsNullOrWhiteSpace(xml))
        {
            string? parsed = ParseSummaryFromXml(xml!);
            if (!string.IsNullOrEmpty(parsed))
                return parsed;
        }

        // 命令行构建未开启 XML 文档输出时 DocumentationMode 为 None，回退从 /// 注释语法直接提取摘要。
        foreach (SyntaxReference syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            SyntaxNode decl = syntaxRef.GetSyntax(ct);
            SyntaxNode triviaHost = decl;
            if (decl is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: FieldDeclarationSyntax fieldDecl } })
                triviaHost = fieldDecl;

            StringBuilder rawXml = new();
            foreach (SyntaxTrivia trivia in triviaHost.GetLeadingTrivia())
            {
                if (trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia))
                {
                    rawXml.Append(trivia.ToFullString());
                }
                else if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia))
                {
                    string text = trivia.ToString();
                    if (text.StartsWith("///", StringComparison.Ordinal))
                        rawXml.Append(text.Substring(3)).Append('\n');
                }
            }

            if (rawXml.Length == 0)
                continue;

            string cleaned = StripLeadingDocSlashes(rawXml.ToString());
            string? parsed = ParseSummaryFromXml("<member>" + cleaned + "</member>");
            if (!string.IsNullOrEmpty(parsed))
                return parsed;
        }

        return null;
    }

    private static string StripLeadingDocSlashes(string raw)
    {
        StringBuilder sb = new(raw.Length);
        int start = 0;
        while (start < raw.Length)
        {
            int end = raw.IndexOf('\n', start);
            if (end < 0)
                end = raw.Length;

            string line = raw.Substring(start, end - start).Trim();
            if (line.StartsWith("///", StringComparison.Ordinal))
                line = line.Substring(3);
            sb.Append(line).Append('\n');
            start = end + 1;
        }
        return sb.ToString();
    }

    private static string? ParseSummaryFromXml(string xml)
    {
        try
        {
            XDocument doc = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
            XElement? summaryEl = null;
            foreach (XElement el in doc.Descendants())
            {
                if (string.Equals(el.Name.LocalName, "summary", StringComparison.Ordinal))
                {
                    summaryEl = el;
                    break;
                }
            }

            if (summaryEl is null)
                return null;

            StringBuilder sb = new();
            CollectXmlText(summaryEl, sb);
            return NormalizeWhitespace(sb.ToString());
        }
        catch
        {
            return null;
        }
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
                        sb.Append(FormatCrefShortName(cref!));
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
            trimmed = trimmed.Substring(2);
        int paren = trimmed.IndexOf('(');
        if (paren >= 0)
            trimmed = trimmed.Substring(0, paren);
        int lastDot = trimmed.LastIndexOf('.');
        if (lastDot >= 0 && lastDot + 1 < trimmed.Length)
            trimmed = trimmed.Substring(lastDot + 1);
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

        if (sb.Length > 0 && sb[sb.Length - 1] == ' ')
            sb.Length--;

        return sb.Length == 0 ? null : sb.ToString();
    }

    private static bool TryExtractDictionaryEntry(ExpressionSyntax expr, out ExpressionSyntax? keyExpr, out ExpressionSyntax? valueExpr)
    {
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

    private static ExpressionSyntax? UnwrapParentheses(ExpressionSyntax? expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
            expression = parenthesized.Expression;
        return expression;
    }

    private static AttributeData? FindAttribute(ISymbol symbol, string metadataName)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass is not null && FormatFullTypeName(attr.AttributeClass) == metadataName)
                return attr;
        }
        return null;
    }

    private static bool IsExternallyAccessible(ISymbol symbol)
        => symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal;

    private static string FormatFullTypeName(ITypeSymbol type)
        => type.ToDisplayString(ClrFullFormat);

    private static bool ContainsString(EquatableArray<string> array, string value)
    {
        for (int i = 0; i < array.Length; i++)
        {
            if (string.Equals(array[i], value, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static ulong ToUInt64Key(object? value) => value switch
    {
        byte b => b,
        sbyte sb => unchecked((ulong)sb),
        short s => unchecked((ulong)s),
        ushort us => us,
        int i => unchecked((ulong)i),
        uint ui => ui,
        long l => unchecked((ulong)l),
        ulong ul => ul,
        _ => 0UL,
    };
}
