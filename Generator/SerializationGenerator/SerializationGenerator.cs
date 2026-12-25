using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Threading;
using Apotheosis.Generator.AssetPathGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Apotheosis.Generator.SerializationGenerator;

/// <summary>为零反射 JSON 模型与多态类型生成读写代码及自动注册表。</summary>
[Generator(LanguageNames.CSharp)]
public sealed class SerializationGenerator : IIncrementalGenerator
{
    private const string ModelAttrName = "Apotheosis.Runtime.Foundation.Serialization.JsonModelAttribute";
    private const string FieldAttrName = "Apotheosis.Runtime.Foundation.Serialization.JsonFieldAttribute";
    private const string IgnoreAttrName = "Apotheosis.Runtime.Foundation.Serialization.JsonIgnoreAttribute";
    private const string CtorAttrName = "Apotheosis.Runtime.Foundation.Serialization.JsonConstructorAttribute";
    private const string PolymorphicAttrName = "Apotheosis.Runtime.Foundation.Serialization.JsonPolymorphicAttribute";
    private const string DerivedAttrName = "Apotheosis.Runtime.Foundation.Serialization.JsonDerivedAttribute";
    private const string WritableInterfaceName = "Apotheosis.Runtime.Foundation.Serialization.IJsonWritable";
    private const string ReadableInterfaceName = "Apotheosis.Runtime.Foundation.Serialization.IJsonReadable`1";
    private const string ValueCodecInterfaceName = "Apotheosis.Runtime.Foundation.Serialization.IValueCodec`1";
    private const string SetsRequiredMembersAttrName = "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute";

    private static readonly SymbolDisplayFormat FullFormat = SymbolDisplayFormat.FullyQualifiedFormat;
    private static readonly SymbolDisplayFormat FullNullableFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var models = context.SyntaxProvider.ForAttributeWithMetadataName(ModelAttrName,
            static (node, _) => node is TypeDeclarationSyntax,
            static (ctx, ct) => InspectFromContext(ctx, ct));

        var polymorphics = context.SyntaxProvider.ForAttributeWithMetadataName(PolymorphicAttrName,
            static (node, _) => node is TypeDeclarationSyntax,
            static (ctx, ct) => InspectFromContext(ctx, ct));

        var derived = context.SyntaxProvider.ForAttributeWithMetadataName(DerivedAttrName,
            static (node, _) => node is TypeDeclarationSyntax,
            static (ctx, ct) => InspectFromContext(ctx, ct));

        var allResults = models.Collect().Combine(polymorphics.Collect()).Combine(derived.Collect())
            .Select(static (tuple, _) => BuildBatch(tuple.Left.Left, tuple.Left.Right, tuple.Right));

        // 拆分诊断、逐类型源码与全局注册表输出，插空行/注释仅更新诊断位置，不触发 .g.cs 重生成。
        context.RegisterSourceOutput(allResults.Select(static (batch, _) => batch.Diagnostics),
            static (output, diagnostics) => ReportDiagnostics(output, diagnostics));

        context.RegisterSourceOutput(allResults.SelectMany(static (batch, _) => batch.EmitModels),
            static (output, model) => output.AddSource(model.HintName, SourceText.From(SerializationCodeEmitter.Emit(model), Encoding.UTF8)));

        context.RegisterSourceOutput(allResults.Select(static (batch, _) => batch.RegistryEntries),
            static (output, entries) =>
            {
                if (entries.Length > 0)
                    output.AddSource("JsonPolymorphicRegistry.g.cs", SourceText.From(SerializationCodeEmitter.EmitRegistry(entries), Encoding.UTF8));
            });
    }

    private static SerializationInspection InspectFromContext(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        INamedTypeSymbol type = (INamedTypeSymbol)ctx.TargetSymbol;
        return Inspect(type, ctx.SemanticModel.Compilation, ct);
    }

    private static SerializationInspection Inspect(INamedTypeSymbol type, Compilation compilation, CancellationToken ct)
    {
        SerializationTypeResult primary = BuildTypeModel(type, compilation, isGenericDerivedTarget: false, genericBaseType: null, ct);
        SerializationTypeResult? genericDerived = null;

        AttributeData? polyAttr = FindAttribute(type, PolymorphicAttrName);
        if (polyAttr is not null && TryGetGenericDerivedSymbol(polyAttr, out INamedTypeSymbol? derivedDef) && derivedDef is not null)
        {
            bool valid = derivedDef.Arity == 1 && derivedDef.TypeKind == TypeKind.Class && !derivedDef.IsAbstract
                && !HasAnyTypeParameterConstraint(derivedDef.TypeParameters[0])
                && InheritsFromOpenOrClosed(derivedDef, type);
            if (valid && SymbolEqualityComparer.Default.Equals(derivedDef.ContainingAssembly, compilation.Assembly))
                genericDerived = BuildTypeModel(derivedDef, compilation, isGenericDerivedTarget: true, genericBaseType: type, ct);
        }

        return new SerializationInspection(primary, genericDerived);
    }

    private static SerializationTypeResult BuildTypeModel(INamedTypeSymbol type, Compilation compilation,
        bool isGenericDerivedTarget, INamedTypeSymbol? genericBaseType, CancellationToken ct)
    {
        var issues = ImmutableArray.CreateBuilder<SerializationIssue>();
        SerializationLocation typeLocation = new(GetPrimaryLocation(type));

        AttributeData? modelAttr = FindAttribute(type, ModelAttrName);
        AttributeData? polyAttr = FindAttribute(type, PolymorphicAttrName);
        AttributeData? derivedAttr = FindAttribute(type, DerivedAttrName);

        bool hasModelAttr = modelAttr is not null;
        bool hasPolyAttr = polyAttr is not null;
        bool hasDerivedAttr = derivedAttr is not null;

        int version = 0;
        if (modelAttr is not null)
        {
            foreach (KeyValuePair<string, TypedConstant> arg in modelAttr.NamedArguments)
            {
                if (arg.Key == "Version" && arg.Value.Value is int v)
                    version = v;
            }
            if (version < 0)
                issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidVersion, type.Name, version.ToString(), typeLocation));
        }

        string polyTypeProperty = "$type";
        bool hasGenericDerived = false;
        string? genericDerivedOpenFullName = null;
        string? genericDerivedNsAndName = null;

        if (polyAttr is not null)
        {
            if (type.TypeKind != TypeKind.Class || !type.IsAbstract)
                issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidPolymorphicBase, type.Name, "[JsonPolymorphic] 只能用于 abstract class", typeLocation));

            foreach (KeyValuePair<string, TypedConstant> arg in polyAttr.NamedArguments)
            {
                if (arg.Key == "TypeProperty")
                    polyTypeProperty = arg.Value.Value as string ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(polyTypeProperty))
                issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidGenericDerived, type.Name, "TypeProperty 不能为空", typeLocation));

            if (polyAttr.ConstructorArguments.Length > 0 && !polyAttr.ConstructorArguments[0].IsNull)
            {
                if (polyAttr.ConstructorArguments[0].Value is not INamedTypeSymbol gd || !gd.IsUnboundGenericType || gd.Arity != 1)
                {
                    issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidGenericDerived, type.Name,
                        "GenericDerived 必须是单参数开放泛型类型模板（如 typeof(Derived<>)）", typeLocation));
                }
                else
                {
                    INamedTypeSymbol gdDef = gd.OriginalDefinition;
                    if (gdDef.TypeKind != TypeKind.Class || gdDef.IsAbstract)
                    {
                        issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidGenericDerived, type.Name,
                            $"GenericDerived '{gdDef.Name}' 必须是非抽象 class", typeLocation));
                    }
                    else if (HasAnyTypeParameterConstraint(gdDef.TypeParameters[0]))
                    {
                        ITypeParameterSymbol tp = gdDef.TypeParameters[0];
                        issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidHookMethod, type.Name,
                            $"GenericDerived '{gdDef.Name}' 的类型参数 '{tp.Name}' 不得带有泛型约束", typeLocation));
                    }
                    else if (!InheritsFromOpenOrClosed(gdDef, type))
                    {
                        issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidGenericDerived, type.Name,
                            $"GenericDerived '{gdDef.Name}' 未继承基类 '{type.Name}'", typeLocation));
                    }
                    else
                    {
                        hasGenericDerived = true;
                        genericDerivedOpenFullName = FormatOpenGenericWithPlaceholder(gdDef);
                        genericDerivedNsAndName = gdDef.Name;
                    }
                }
            }
        }

        string? derivedTypeId = null;
        if (derivedAttr is not null)
        {
            if (type.TypeKind != TypeKind.Class || type.IsAbstract)
                issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidHost, type.Name, "[JsonDerived] 只能用于非抽象 class", typeLocation));
            if (type.Arity != 0)
                issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidHost, type.Name, "[JsonDerived] 不支持开放泛型类型", typeLocation));

            if (derivedAttr.ConstructorArguments.Length > 0)
                derivedTypeId = derivedAttr.ConstructorArguments[0].Value as string;
            if (string.IsNullOrWhiteSpace(derivedTypeId))
                issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidPolymorphicBase, type.Name, "TypeId 不能为空或纯空白", typeLocation));
        }

        if (type.IsStatic || type.IsFileLocal || type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
            issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidHost, type.Name, "宿主必须是非静态、非 file 局部的 class 或 struct", typeLocation));

        // 收集宿主链与 partial 校验。
        Stack<SerializationHost> hostStack = new();
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
        {
            if (!SymbolEqualityComparer.Default.Equals(cur, type) && cur.Arity != 0)
                issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidHost, type.Name, $"不支持泛型外层类型 '{cur.Name}'", typeLocation));

            bool isPartial = false;
            bool hasDecl = false;
            foreach (SyntaxReference syntaxRef in cur.DeclaringSyntaxReferences)
            {
                if (syntaxRef.GetSyntax(ct) is TypeDeclarationSyntax decl)
                {
                    hasDecl = true;
                    if (!decl.Modifiers.Any(SyntaxKind.PartialKeyword))
                    {
                        isPartial = false;
                        break;
                    }
                    isPartial = true;
                }
            }
            if (hasDecl && !isPartial)
                issues.Add(new SerializationIssue(SerializationDiagnostics.NotPartial, type.Name, cur.Name, typeLocation));

            string keyword = (cur.TypeKind, cur.IsRecord) switch
            {
                (TypeKind.Struct, true) => "record struct",
                (TypeKind.Struct, false) => "struct",
                (_, true) => "record class",
                _ => "class",
            };

            string declName = BuildDeclarationName(cur);
            string fullName = cur.ToDisplayString(FullFormat);
            hostStack.Push(new SerializationHost(keyword, cur.Name, declName, fullName, IsAssemblyAccessible(cur), cur.Arity > 0));
        }

        // 收集继承链上的 [JsonPolymorphic] 基类。
        List<PolymorphicBaseRef> polyBases = new();
        bool hasPolyAncestor = false;
        string? inheritedGenericTypeProp = null;
        bool isDerivedFromGenericPoly = isGenericDerivedTarget;
        for (INamedTypeSymbol? parent = type.BaseType; parent is not null && parent.SpecialType != SpecialType.System_Object; parent = parent.BaseType)
        {
            AttributeData? pAttr = FindAttribute(parent, PolymorphicAttrName);
            if (pAttr is null)
                continue;

            hasPolyAncestor = true;
            string pTypeProp = "$type";
            foreach (KeyValuePair<string, TypedConstant> arg in pAttr.NamedArguments)
            {
                if (arg.Key == "TypeProperty")
                    pTypeProp = arg.Value.Value as string ?? string.Empty;
            }
            bool sameAsm = SymbolEqualityComparer.Default.Equals(parent.ContainingAssembly, compilation.Assembly);
            polyBases.Add(new PolymorphicBaseRef(parent.ToDisplayString(FullFormat), pTypeProp, sameAsm));

            if (pAttr.ConstructorArguments.Length > 0 && !pAttr.ConstructorArguments[0].IsNull
                && pAttr.ConstructorArguments[0].Value is INamedTypeSymbol gd
                && SymbolEqualityComparer.Default.Equals(gd.OriginalDefinition, type.OriginalDefinition))
            {
                isDerivedFromGenericPoly = true;
                inheritedGenericTypeProp = pTypeProp;
            }
        }

        if (derivedAttr is not null && !hasPolyAncestor)
            issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidPolymorphicBase, type.Name, "基类链上缺少 [JsonPolymorphic] 特性", typeLocation));

        // 汇总需要跳过与写出的判别属性名（基类到子类顺序，去重）。
        List<string> writeDiscriminators = new();
        HashSet<string> skipDiscriminatorSet = new(StringComparer.Ordinal);
        if (hasDerivedAttr)
        {
            for (int i = polyBases.Count - 1; i >= 0; i--)
            {
                string prop = polyBases[i].TypeProperty;
                if (!string.IsNullOrWhiteSpace(prop) && skipDiscriminatorSet.Add(prop))
                    writeDiscriminators.Add(prop);
            }
        }
        else if (isDerivedFromGenericPoly)
        {
            string? prop = inheritedGenericTypeProp;
            if (prop is null && genericBaseType is not null)
            {
                AttributeData? gbAttr = FindAttribute(genericBaseType, PolymorphicAttrName);
                prop = "$type";
                if (gbAttr is not null)
                {
                    foreach (KeyValuePair<string, TypedConstant> arg in gbAttr.NamedArguments)
                    {
                        if (arg.Key == "TypeProperty")
                            prop = arg.Value.Value as string ?? "$type";
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(prop) && skipDiscriminatorSet.Add(prop!))
                writeDiscriminators.Add(prop!);
        }
        if (hasPolyAttr && !string.IsNullOrWhiteSpace(polyTypeProperty))
            skipDiscriminatorSet.Add(polyTypeProperty);

        bool isSingleParamGeneric = type.Arity == 1;
        string? singleTypeParamName = isSingleParamGeneric ? type.TypeParameters[0].Name : null;
        ITypeParameterSymbol? singleTypeParamSymbol = isSingleParamGeneric ? type.TypeParameters[0] : null;

        // 按从根基类到当前类型的顺序收集序列化成员。
        Dictionary<string, EnumModel> enumMap = new(StringComparer.Ordinal);
        HashSet<string> usedEnumSuffixes = new(StringComparer.Ordinal);
        List<FieldEntry> rawFields = new();
        CollectFields(type, type, singleTypeParamSymbol, compilation, enumMap, usedEnumSuffixes, rawFields, issues);

        // 校验保留键（version / TypeProperty）与业务 JSON 字段名是否冲突。
        HashSet<string> reservedNames = new(StringComparer.Ordinal);
        if (version >= 1)
            reservedNames.Add("version");
        foreach (string disc in skipDiscriminatorSet)
        {
            if (version >= 1 && string.Equals(disc, "version", StringComparison.Ordinal))
                issues.Add(new SerializationIssue(SerializationDiagnostics.DuplicateFieldName, type.Name, $"'{disc}'（TypeProperty）与保留键 'version' 冲突", typeLocation));
            reservedNames.Add(disc);
        }

        HashSet<string> seenJsonNames = new(reservedNames, StringComparer.Ordinal);
        for (int i = 0; i < rawFields.Count; i++)
        {
            FieldEntry f = rawFields[i];
            if (!seenJsonNames.Add(f.JsonName))
            {
                string detail = reservedNames.Contains(f.JsonName)
                    ? $"'{f.JsonName}' 与保留键冲突"
                    : f.JsonName;
                issues.Add(new SerializationIssue(SerializationDiagnostics.DuplicateFieldName, type.Name, detail, f.Location));
            }
        }

        // 若本类型不是仅做分发的抽象多态基类，解析构造方式。
        bool needsCtor = !(type.IsAbstract && hasPolyAttr) && !type.IsAbstract;
        bool useParameterizedCtor = false;
        ImmutableArray<CtorArgModel> ctorArgs = ImmutableArray<CtorArgModel>.Empty;
        HashSet<string> ctorFieldNames = new(StringComparer.Ordinal);
        HashSet<string> initFieldNames = new(StringComparer.Ordinal);
        Dictionary<string, string> ctorDefaults = new(StringComparer.Ordinal);

        if (needsCtor)
        {
            ResolveConstructor(type, rawFields, issues, out useParameterizedCtor, out ctorArgs, ctorFieldNames, initFieldNames, ctorDefaults);
        }

        bool needsAnyCodec = false;
        var fieldModels = ImmutableArray.CreateBuilder<SerializationFieldModel>(rawFields.Count);
        for (int i = 0; i < rawFields.Count; i++)
        {
            FieldEntry f = rawFields[i];
            bool inCtor = ctorFieldNames.Contains(f.MemberName);
            bool inInit = initFieldNames.Contains(f.MemberName);
            bool needsLocal = inCtor || inInit;
            ctorDefaults.TryGetValue(f.MemberName, out string? defaultExpr);
            if (f.NeedsCodec)
                needsAnyCodec = true;

            fieldModels.Add(new SerializationFieldModel(
                f.MemberName, f.JsonName, f.TypeSpec, f.IsReadOnly, f.IsInitOnly, f.IsRequired,
                f.HasWriteIf, f.WriteIfKind, f.WriteIfOwner, f.WriteIfName,
                f.CustomWriteKind, f.CustomWriteOwner, f.CustomWriteName,
                f.CustomReadKind, f.CustomReadOwner, f.CustomReadName,
                needsLocal, inCtor, inInit, defaultExpr, f.IsBaseField, f.DeclaringFullName));
        }

        if (isSingleParamGeneric)
            needsAnyCodec = true;

        var enumModels = ImmutableArray.CreateBuilder<EnumModel>(enumMap.Count);
        foreach (KeyValuePair<string, EnumModel> kvp in enumMap)
            enumModels.Add(kvp.Value);
        enumModels.Sort(static (a, b) => string.CompareOrdinal(a.HelperSuffix, b.HelperSuffix));

        // 确定接口实现与隐藏规则。
        bool emitWritableInterface = !hasPolyAncestor;
        bool emitReadableInterface = !type.IsAbstract || hasPolyAttr;
        bool hidesBaseReadJson = hasPolyAncestor && emitReadableInterface;

        string ns = type.ContainingNamespace.IsGlobalNamespace ? string.Empty : type.ContainingNamespace.ToDisplayString();
        string typeKey = BuildCanonicalTypeKey(type);
        string typeHash = ComputeFnv1aHex(typeKey);
        string hintName = BuildHintName(typeKey, typeHash);

        ImmutableArray<SerializationHost> hosts = ImmutableArray.CreateRange(hostStack.ToArray());
        var polyBaseRefs = ImmutableArray.CreateRange(polyBases.ToArray());
        var skipProps = ImmutableArray.CreateRange(ToSortedArray(skipDiscriminatorSet));
        var writeProps = ImmutableArray.CreateRange(writeDiscriminators.ToArray());

        SerializationTypeModel model = new(
            typeKey, typeHash, hintName, ns, new EquatableArray<SerializationHost>(hosts),
            type.ToDisplayString(FullFormat), type.Name,
            type.IsValueType, type.IsAbstract, type.IsSealed,
            isSingleParamGeneric, singleTypeParamName,
            hasModelAttr, version,
            hasPolyAttr, polyTypeProperty, hasGenericDerived, genericDerivedOpenFullName, genericDerivedNsAndName,
            hasDerivedAttr, derivedTypeId,
            hasPolyAncestor, isDerivedFromGenericPoly,
            new EquatableArray<PolymorphicBaseRef>(polyBaseRefs),
            new EquatableArray<string>(skipProps),
            new EquatableArray<string>(writeProps),
            new EquatableArray<SerializationFieldModel>(fieldModels.ToImmutable()),
            new EquatableArray<EnumModel>(enumModels.ToImmutable()),
            useParameterizedCtor,
            new EquatableArray<CtorArgModel>(ctorArgs),
            needsAnyCodec,
            emitReadableInterface,
            emitWritableInterface,
            hidesBaseReadJson);

        SerializationDiagnosticInfo diagInfo = new(
            typeKey, type.Name, hasDerivedAttr, derivedTypeId,
            new EquatableArray<PolymorphicBaseRef>(polyBaseRefs),
            new EquatableArray<SerializationIssue>(issues.ToImmutable()),
            typeLocation);

        return new SerializationTypeResult(model, diagInfo);
    }

    private sealed class FieldEntry
    {
        public ISymbol Symbol = null!;
        public string MemberName = string.Empty;
        public string JsonName = string.Empty;
        public ITypeSymbol FieldType = null!;
        public SerializationTypeSpec TypeSpec = null!;
        public bool IsReadOnly;
        public bool IsInitOnly;
        public bool IsRequired;
        public bool HasWriteIf;
        public WriteIfKind WriteIfKind;
        public string WriteIfOwner = string.Empty;
        public string WriteIfName = string.Empty;
        public CustomWriteKind CustomWriteKind;
        public string CustomWriteOwner = string.Empty;
        public string CustomWriteName = string.Empty;
        public CustomReadKind CustomReadKind;
        public string CustomReadOwner = string.Empty;
        public string CustomReadName = string.Empty;
        public bool NeedsCodec;
        public bool IsBaseField;
        public string DeclaringFullName = string.Empty;
        public SerializationLocation Location;
    }

    private static void CollectFields(INamedTypeSymbol targetType, INamedTypeSymbol currentType, ITypeParameterSymbol? singleTypeParam,
        Compilation compilation, Dictionary<string, EnumModel> enumMap, HashSet<string> usedEnumSuffixes,
        List<FieldEntry> results, ImmutableArray<SerializationIssue>.Builder issues)
    {
        List<INamedTypeSymbol> chain = new();
        for (INamedTypeSymbol? cur = currentType; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
            chain.Add(cur);
        chain.Reverse();

        Dictionary<string, int> byMemberName = new(StringComparer.Ordinal);
        foreach (INamedTypeSymbol declaring in chain)
        {
            AttributeData? dmAttr = FindAttribute(declaring, ModelAttrName);
            bool includeAllPublic = false;
            if (dmAttr is not null)
            {
                foreach (KeyValuePair<string, TypedConstant> arg in dmAttr.NamedArguments)
                {
                    if (arg.Key == "IncludeAllPublic" && arg.Value.Value is bool b)
                        includeAllPublic = b;
                }
            }

            bool isBaseField = !SymbolEqualityComparer.Default.Equals(declaring, targetType);
            string declaringFullName = declaring.ToDisplayString(FullFormat);

            foreach (ISymbol member in declaring.GetMembers())
            {
                if (member is not (IFieldSymbol or IPropertySymbol))
                    continue;
                if (member.IsImplicitlyDeclared)
                    continue;
                if (FindAttribute(member, IgnoreAttrName) is not null)
                    continue;

                AttributeData? fieldAttr = FindAttribute(member, FieldAttrName);
                bool hasFieldAttr = fieldAttr is not null;
                if (!hasFieldAttr && !includeAllPublic)
                    continue;

                if (member is IFieldSymbol field)
                {
                    if (field.IsStatic || field.IsConst)
                    {
                        if (hasFieldAttr)
                            issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidFieldMember, targetType.Name, $"{member.Name} 是 static/const", new SerializationLocation(GetPrimaryLocation(member))));
                        continue;
                    }
                    if (!hasFieldAttr)
                    {
                        if (field.DeclaredAccessibility != Accessibility.Public)
                            continue;
                    }
                    else if (!IsMemberAccessibleFromType(field, targetType))
                    {
                        issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidFieldMember, targetType.Name, $"{member.Name} 不可访问", new SerializationLocation(GetPrimaryLocation(member))));
                        continue;
                    }
                }
                else if (member is IPropertySymbol prop)
                {
                    if (prop.IsStatic || prop.IsIndexer || prop.ReturnsByRef || prop.ReturnsByRefReadonly)
                    {
                        if (hasFieldAttr)
                            issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidFieldMember, targetType.Name, $"{member.Name} 是 static、索引器或 ref 返回属性", new SerializationLocation(GetPrimaryLocation(member))));
                        continue;
                    }
                    if (prop.GetMethod is null || !IsMemberAccessibleFromType(prop.GetMethod, targetType))
                    {
                        if (hasFieldAttr)
                            issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidFieldMember, targetType.Name, $"{member.Name} 缺少可访问的 getter", new SerializationLocation(GetPrimaryLocation(member))));
                        continue;
                    }
                    if (!hasFieldAttr)
                    {
                        if (prop.DeclaredAccessibility != Accessibility.Public
                            || prop.GetMethod.DeclaredAccessibility != Accessibility.Public
                            || prop.SetMethod is null
                            || prop.SetMethod.DeclaredAccessibility != Accessibility.Public)
                        {
                            continue;
                        }
                    }
                    if (isBaseField && prop.IsOverride && byMemberName.TryGetValue(prop.Name, out int existingIdx))
                    {
                        // 派生覆盖属性沿用基类槽位，避免重复字段。
                        results[existingIdx].Symbol = prop;
                        continue;
                    }
                }

                // 处理 override 与拒绝 new 遮蔽同名序列化成员。
                SerializationLocation memberLoc = new(GetPrimaryLocation(member));
                if (member is IPropertySymbol propCheck && propCheck.IsOverride && byMemberName.ContainsKey(propCheck.Name))
                    continue;
                if (byMemberName.ContainsKey(member.Name))
                {
                    issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidFieldMember, targetType.Name,
                        $"成员 '{member.Name}' 遮蔽了基类同名序列化成员，不支持 new 遮蔽", memberLoc));
                    continue;
                }

                ITypeSymbol fieldType = member is IFieldSymbol fs ? fs.Type : ((IPropertySymbol)member).Type;

                string jsonName = member.Name;
                string? writeIfName = null;
                string? customWriteName = null;
                string? customReadName = null;
                if (fieldAttr is not null)
                {
                    if (fieldAttr.ConstructorArguments.Length > 0 && fieldAttr.ConstructorArguments[0].Value is string explicitName)
                    {
                        if (string.IsNullOrWhiteSpace(explicitName))
                            issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidFieldMember, targetType.Name, $"{member.Name} 的 JSON 字段名不能为空", memberLoc));
                        else
                            jsonName = explicitName;
                    }
                    foreach (KeyValuePair<string, TypedConstant> arg in fieldAttr.NamedArguments)
                    {
                        if (arg.Key == "WriteIf")
                            writeIfName = arg.Value.Value as string;
                        else if (arg.Key == "CustomWrite")
                            customWriteName = arg.Value.Value as string;
                        else if (arg.Key == "CustomRead")
                            customReadName = arg.Value.Value as string;
                    }
                }

                bool needsCodec = false;
                SerializationTypeSpec? spec = BuildTypeSpec(fieldType, targetType, singleTypeParam, compilation, enumMap, usedEnumSuffixes,
                    ref needsCodec, memberLoc, issues);
                if (spec is null)
                    continue;

                bool isReadOnly;
                bool isInitOnly;
                bool isRequired;
                if (member is IFieldSymbol fSym)
                {
                    isReadOnly = fSym.IsReadOnly;
                    isInitOnly = false;
                    isRequired = fSym.IsRequired;
                }
                else
                {
                    IPropertySymbol pSym = (IPropertySymbol)member;
                    bool hasAccessibleSetter = pSym.SetMethod is not null && IsMemberAccessibleFromType(pSym.SetMethod, targetType);
                    isReadOnly = !hasAccessibleSetter;
                    isInitOnly = hasAccessibleSetter && pSym.SetMethod!.IsInitOnly;
                    isRequired = pSym.IsRequired;
                }

                FieldEntry entry = new()
                {
                    Symbol = member,
                    MemberName = member.Name,
                    JsonName = jsonName,
                    FieldType = fieldType,
                    TypeSpec = spec,
                    IsReadOnly = isReadOnly,
                    IsInitOnly = isInitOnly,
                    IsRequired = isRequired,
                    NeedsCodec = needsCodec,
                    IsBaseField = isBaseField,
                    DeclaringFullName = declaringFullName,
                    Location = memberLoc,
                };

                if (!string.IsNullOrEmpty(writeIfName))
                {
                    ResolveWriteIf(targetType, declaring, writeIfName!, memberLoc, entry, issues);
                }
                if (!string.IsNullOrEmpty(customWriteName))
                {
                    ResolveCustomWrite(targetType, declaring, fieldType, singleTypeParam, compilation, customWriteName!, memberLoc, entry, issues);
                }
                if (!string.IsNullOrEmpty(customReadName))
                {
                    ResolveCustomRead(targetType, declaring, fieldType, singleTypeParam, compilation, customReadName!, memberLoc, entry, issues);
                }

                byMemberName[member.Name] = results.Count;
                results.Add(entry);
            }
        }
    }

    private static SerializationTypeSpec? BuildTypeSpec(ITypeSymbol type, INamedTypeSymbol targetType, ITypeParameterSymbol? singleTypeParam,
        Compilation compilation, Dictionary<string, EnumModel> enumMap, HashSet<string> usedEnumSuffixes,
        ref bool needsCodec, SerializationLocation location, ImmutableArray<SerializationIssue>.Builder issues)
    {
        if (type.IsRefLikeType || type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic or TypeKind.Error)
        {
            issues.Add(new SerializationIssue(SerializationDiagnostics.UnsupportedMemberType, targetType.Name, type.ToDisplayString(), location));
            return null;
        }

        string fullName = type.ToDisplayString(FullNullableFormat);

        // Nullable<T> 值类型
        if (type is INamedTypeSymbol nullableNamed && nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            SerializationTypeSpec? inner = BuildTypeSpec(nullableNamed.TypeArguments[0], targetType, singleTypeParam, compilation, enumMap, usedEnumSuffixes, ref needsCodec, location, issues);
            return inner is null ? null : new SerializationTypeSpec(SerializationValueKind.NullableValue, fullName, false, false, null, inner);
        }

        bool isNullableRef = type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated;
        ITypeSymbol nonNullType = isNullableRef ? type.WithNullableAnnotation(NullableAnnotation.NotAnnotated) : type;
        string nonNullFullName = nonNullType.ToDisplayString(FullFormat);
        string nonNullFullNullableName = nonNullType.ToDisplayString(FullNullableFormat);

        // 15 种 JsonPrimitives 内置直通类型
        switch (nonNullType.SpecialType)
        {
            case SpecialType.System_Boolean:
                return new SerializationTypeSpec(SerializationValueKind.Bool, nonNullFullName, false, false, null, null);
            case SpecialType.System_Byte:
                return new SerializationTypeSpec(SerializationValueKind.Byte, nonNullFullName, false, false, null, null);
            case SpecialType.System_Int16:
                return new SerializationTypeSpec(SerializationValueKind.Int16, nonNullFullName, false, false, null, null);
            case SpecialType.System_UInt16:
                return new SerializationTypeSpec(SerializationValueKind.UInt16, nonNullFullName, false, false, null, null);
            case SpecialType.System_Int32:
                return new SerializationTypeSpec(SerializationValueKind.Int32, nonNullFullName, false, false, null, null);
            case SpecialType.System_Single:
                return new SerializationTypeSpec(SerializationValueKind.Single, nonNullFullName, false, false, null, null);
            case SpecialType.System_Double:
                return new SerializationTypeSpec(SerializationValueKind.Double, nonNullFullName, false, false, null, null);
            case SpecialType.System_String:
                return new SerializationTypeSpec(SerializationValueKind.String, fullName, isNullableRef, false, null, null);
        }

        switch (nonNullFullName)
        {
            case "global::Apotheosis.Runtime.Foundation.Mathematics.Angle":
                return new SerializationTypeSpec(SerializationValueKind.Angle, nonNullFullName, false, false, null, null);
            case "global::Microsoft.Xna.Framework.Vector2":
                return new SerializationTypeSpec(SerializationValueKind.Vector2, nonNullFullName, false, false, null, null);
            case "global::Microsoft.Xna.Framework.Vector3":
                return new SerializationTypeSpec(SerializationValueKind.Vector3, nonNullFullName, false, false, null, null);
            case "global::Microsoft.Xna.Framework.Vector4":
                return new SerializationTypeSpec(SerializationValueKind.Vector4, nonNullFullName, false, false, null, null);
            case "global::Microsoft.Xna.Framework.Quaternion":
                return new SerializationTypeSpec(SerializationValueKind.Quaternion, nonNullFullName, false, false, null, null);
            case "global::Microsoft.Xna.Framework.Color":
                return new SerializationTypeSpec(SerializationValueKind.Color, nonNullFullName, false, false, null, null);
            case "global::Apotheosis.Runtime.Foundation.Transform.Transform3D":
                return new SerializationTypeSpec(SerializationValueKind.Transform3D, nonNullFullName, false, false, null, null);
        }

        // 枚举（纯字符串 switch，零反射、零字典）
        if (nonNullType.TypeKind == TypeKind.Enum && nonNullType is INamedTypeSymbol enumSym)
        {
            string suffix = RegisterEnum(enumSym, enumMap, usedEnumSuffixes);
            return new SerializationTypeSpec(SerializationValueKind.Enum, nonNullFullName, false, false, suffix, null);
        }

        // 一维数组 T[]
        if (nonNullType is IArrayTypeSymbol arraySym)
        {
            if (arraySym.Rank != 1)
            {
                issues.Add(new SerializationIssue(SerializationDiagnostics.UnsupportedMemberType, targetType.Name, $"不支持多维数组 '{type.ToDisplayString()}'", location));
                return null;
            }
            SerializationTypeSpec? elem = BuildTypeSpec(arraySym.ElementType, targetType, singleTypeParam, compilation, enumMap, usedEnumSuffixes, ref needsCodec, location, issues);
            return elem is null ? null : new SerializationTypeSpec(SerializationValueKind.Array, nonNullFullNullableName, isNullableRef, false, null, elem);
        }

        // List<T> / IReadOnlyList<T>
        if (nonNullType is INamedTypeSymbol genericNamed && genericNamed.IsGenericType)
        {
            string origFull = genericNamed.OriginalDefinition.ToDisplayString(FullFormat);
            if (origFull == "global::System.Collections.Generic.List<T>")
            {
                SerializationTypeSpec? elem = BuildTypeSpec(genericNamed.TypeArguments[0], targetType, singleTypeParam, compilation, enumMap, usedEnumSuffixes, ref needsCodec, location, issues);
                return elem is null ? null : new SerializationTypeSpec(SerializationValueKind.List, nonNullFullNullableName, isNullableRef, false, null, elem);
            }
            if (origFull == "global::System.Collections.Generic.IReadOnlyList<T>")
            {
                SerializationTypeSpec? elem = BuildTypeSpec(genericNamed.TypeArguments[0], targetType, singleTypeParam, compilation, enumMap, usedEnumSuffixes, ref needsCodec, location, issues);
                return elem is null ? null : new SerializationTypeSpec(SerializationValueKind.ReadOnlyList, nonNullFullNullableName, isNullableRef, false, null, elem);
            }
        }

        // 开放泛型类型参数
        if (nonNullType is ITypeParameterSymbol typeParam)
        {
            bool matchesSingle = singleTypeParam is not null && SymbolEqualityComparer.Default.Equals(typeParam, singleTypeParam);
            if (!matchesSingle)
                needsCodec = true;
            return new SerializationTypeSpec(SerializationValueKind.TypeParameter, nonNullFullNullableName, false, matchesSingle, null, null);
        }

        // 嵌套 [JsonModel] / [JsonPolymorphic] / [JsonDerived] 或已实现 IJsonWritable + IJsonReadable<T> 的类型
        if (nonNullType is INamedTypeSymbol named && IsSerializableModelType(named, compilation))
        {
            bool passesSingle = singleTypeParam is not null
                && named.Arity == 1
                && SymbolEqualityComparer.Default.Equals(named.TypeArguments[0], singleTypeParam)
                && HasSingleParamCodecOverload(named.OriginalDefinition);
            return new SerializationTypeSpec(SerializationValueKind.Model, nonNullFullNullableName, isNullableRef, passesSingle, null, null);
        }

        // 其余未直通类型走 ValueCodecRegistry.TryGet<T>()
        needsCodec = true;
        return new SerializationTypeSpec(SerializationValueKind.Codec, nonNullFullNullableName, isNullableRef, false, null, null);
    }

    private static bool IsSerializableModelType(INamedTypeSymbol type, Compilation compilation)
    {
        if (FindAttribute(type, ModelAttrName) is not null
            || FindAttribute(type, PolymorphicAttrName) is not null
            || FindAttribute(type, DerivedAttrName) is not null)
        {
            return true;
        }

        // 检查是否为 [JsonPolymorphic(typeof(Derived<>))] 指定的泛型派生模板。
        for (INamedTypeSymbol? parent = type.BaseType; parent is not null && parent.SpecialType != SpecialType.System_Object; parent = parent.BaseType)
        {
            AttributeData? pAttr = FindAttribute(parent, PolymorphicAttrName);
            if (pAttr is not null && pAttr.ConstructorArguments.Length > 0 && !pAttr.ConstructorArguments[0].IsNull
                && pAttr.ConstructorArguments[0].Value is INamedTypeSymbol gd
                && SymbolEqualityComparer.Default.Equals(gd.OriginalDefinition, type.OriginalDefinition))
            {
                return true;
            }
        }

        // 检查来自已编译引用程序集的 IJsonWritable + IJsonReadable<T>。
        INamedTypeSymbol? writable = compilation.GetTypeByMetadataName(WritableInterfaceName);
        INamedTypeSymbol? readable = compilation.GetTypeByMetadataName(ReadableInterfaceName);
        if (writable is null || readable is null)
            return false;

        bool hasWritable = false;
        bool hasReadable = false;
        foreach (INamedTypeSymbol iface in type.AllInterfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(iface, writable))
                hasWritable = true;
            if (iface.IsGenericType && SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, readable)
                && SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], type))
                hasReadable = true;
        }
        return hasWritable && hasReadable;
    }

    private static bool HasSingleParamCodecOverload(INamedTypeSymbol openDef)
    {
        if (FindAttribute(openDef, ModelAttrName) is not null)
            return true;
        for (INamedTypeSymbol? parent = openDef.BaseType; parent is not null && parent.SpecialType != SpecialType.System_Object; parent = parent.BaseType)
        {
            AttributeData? pAttr = FindAttribute(parent, PolymorphicAttrName);
            if (pAttr is not null && pAttr.ConstructorArguments.Length > 0 && !pAttr.ConstructorArguments[0].IsNull
                && pAttr.ConstructorArguments[0].Value is INamedTypeSymbol gd
                && SymbolEqualityComparer.Default.Equals(gd.OriginalDefinition, openDef))
            {
                return true;
            }
        }
        return false;
    }

    private static string RegisterEnum(INamedTypeSymbol enumSym, Dictionary<string, EnumModel> enumMap, HashSet<string> usedSuffixes)
    {
        string fullName = enumSym.ToDisplayString(FullFormat);
        if (enumMap.TryGetValue(fullName, out EnumModel existing))
            return existing.HelperSuffix;

        string baseSuffix = SanitizeIdentifier(fullName.StartsWith("global::", StringComparison.Ordinal) ? fullName.Substring("global::".Length) : fullName);
        string suffix = baseSuffix;
        int counter = 1;
        while (!usedSuffixes.Add(suffix))
            suffix = baseSuffix + "_" + counter++;

        HashSet<ulong> seenValues = new();
        HashSet<string> seenNames = new(StringComparer.OrdinalIgnoreCase);
        var writeEntries = ImmutableArray.CreateBuilder<EnumWriteEntry>();
        var readEntries = ImmutableArray.CreateBuilder<EnumReadEntry>();

        foreach (ISymbol member in enumSym.GetMembers())
        {
            if (member is not IFieldSymbol field || !field.HasConstantValue)
                continue;

            string memberFullName = $"{fullName}.@{field.Name}";
            ulong key = ToUInt64Key(field.ConstantValue);
            if (seenValues.Add(key))
                writeEntries.Add(new EnumWriteEntry(memberFullName, field.Name));
            if (seenNames.Add(field.Name))
                readEntries.Add(new EnumReadEntry(memberFullName, field.Name));
        }

        EnumModel model = new(fullName, enumSym.Name, suffix,
            new EquatableArray<EnumWriteEntry>(writeEntries.ToImmutable()),
            new EquatableArray<EnumReadEntry>(readEntries.ToImmutable()));
        enumMap.Add(fullName, model);
        return suffix;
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

    private static void ResolveWriteIf(INamedTypeSymbol targetType, INamedTypeSymbol declaring, string name,
        SerializationLocation location, FieldEntry entry, ImmutableArray<SerializationIssue>.Builder issues)
    {
        foreach (ISymbol member in EnumerateAccessibleMembers(targetType, name))
        {
            if (member is IPropertySymbol prop && !prop.IsIndexer && prop.GetMethod is not null && prop.Type.SpecialType == SpecialType.System_Boolean)
            {
                entry.HasWriteIf = true;
                entry.WriteIfKind = prop.IsStatic ? WriteIfKind.StaticMember : WriteIfKind.Member;
                entry.WriteIfOwner = prop.ContainingType.ToDisplayString(FullFormat);
                entry.WriteIfName = prop.Name;
                return;
            }
            if (member is IFieldSymbol field && field.Type.SpecialType == SpecialType.System_Boolean)
            {
                entry.HasWriteIf = true;
                entry.WriteIfKind = field.IsStatic ? WriteIfKind.StaticMember : WriteIfKind.Member;
                entry.WriteIfOwner = field.ContainingType.ToDisplayString(FullFormat);
                entry.WriteIfName = field.Name;
                return;
            }
            if (member is IMethodSymbol method && method.Arity == 0 && method.Parameters.Length == 0 && method.ReturnType.SpecialType == SpecialType.System_Boolean)
            {
                entry.HasWriteIf = true;
                entry.WriteIfKind = method.IsStatic ? WriteIfKind.StaticMethod : WriteIfKind.Method;
                entry.WriteIfOwner = method.ContainingType.ToDisplayString(FullFormat);
                entry.WriteIfName = method.Name;
                return;
            }
        }

        issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidHookMethod, targetType.Name,
            $"成员 '{entry.MemberName}' 的 WriteIf='{name}' 未找到可访问的 bool 属性、字段或无参方法", location));
    }

    private static void ResolveCustomWrite(INamedTypeSymbol targetType, INamedTypeSymbol declaring, ITypeSymbol fieldType,
        ITypeParameterSymbol? singleTypeParam, Compilation compilation, string name, SerializationLocation location, FieldEntry entry,
        ImmutableArray<SerializationIssue>.Builder issues)
    {
        foreach (ISymbol member in EnumerateAccessibleMembers(targetType, name))
        {
            if (member is not IMethodSymbol method || !method.ReturnsVoid || method.Arity > 0)
                continue;

            if (method.IsStatic && method.Parameters.Length == 2
                && method.Parameters[0].RefKind == RefKind.None
                && method.Parameters[1].RefKind == RefKind.None
                && IsUtf8JsonWriter(method.Parameters[0].Type)
                && SymbolEqualityComparer.Default.Equals(method.Parameters[1].Type, fieldType))
            {
                entry.CustomWriteKind = CustomWriteKind.StaticValue;
                entry.CustomWriteOwner = method.ContainingType.ToDisplayString(FullFormat);
                entry.CustomWriteName = method.Name;
                return;
            }

            if (method.IsStatic && method.Parameters.Length == 3
                && method.Parameters[0].RefKind == RefKind.None
                && method.Parameters[1].RefKind == RefKind.None
                && method.Parameters[2].RefKind == RefKind.None
                && IsUtf8JsonWriter(method.Parameters[0].Type)
                && SymbolEqualityComparer.Default.Equals(method.Parameters[1].Type, fieldType)
                && IsValueCodecOf(method.Parameters[2].Type, singleTypeParam, compilation))
            {
                entry.CustomWriteKind = CustomWriteKind.StaticValueWithCodec;
                entry.CustomWriteOwner = method.ContainingType.ToDisplayString(FullFormat);
                entry.CustomWriteName = method.Name;
                entry.NeedsCodec = true;
                return;
            }

            if (!method.IsStatic && method.Parameters.Length == 1
                && method.Parameters[0].RefKind == RefKind.None
                && IsUtf8JsonWriter(method.Parameters[0].Type))
            {
                entry.CustomWriteKind = CustomWriteKind.Instance;
                entry.CustomWriteOwner = method.ContainingType.ToDisplayString(FullFormat);
                entry.CustomWriteName = method.Name;
                return;
            }

            if (!method.IsStatic && method.Parameters.Length == 2
                && method.Parameters[0].RefKind == RefKind.None
                && method.Parameters[1].RefKind == RefKind.None
                && IsUtf8JsonWriter(method.Parameters[0].Type)
                && IsValueCodecOf(method.Parameters[1].Type, singleTypeParam, compilation))
            {
                entry.CustomWriteKind = CustomWriteKind.InstanceWithCodec;
                entry.CustomWriteOwner = method.ContainingType.ToDisplayString(FullFormat);
                entry.CustomWriteName = method.Name;
                entry.NeedsCodec = true;
                return;
            }
        }

        issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidHookMethod, targetType.Name,
            $"成员 '{entry.MemberName}' 的 CustomWrite='{name}' 签名无效（需为 static void(Utf8JsonWriter, {fieldType.ToDisplayString()}) 或实例 void(Utf8JsonWriter)）", location));
    }

    private static void ResolveCustomRead(INamedTypeSymbol targetType, INamedTypeSymbol declaring, ITypeSymbol fieldType,
        ITypeParameterSymbol? singleTypeParam, Compilation compilation, string name, SerializationLocation location, FieldEntry entry,
        ImmutableArray<SerializationIssue>.Builder issues)
    {
        foreach (ISymbol member in EnumerateAccessibleMembers(targetType, name))
        {
            if (member is not IMethodSymbol method || !method.IsStatic || method.Arity > 0)
                continue;
            if (!SymbolEqualityComparer.Default.Equals(method.ReturnType, fieldType))
                continue;

            if (method.Parameters.Length == 1
                && method.Parameters[0].RefKind == RefKind.Ref
                && IsUtf8JsonReader(method.Parameters[0].Type))
            {
                entry.CustomReadKind = CustomReadKind.Static;
                entry.CustomReadOwner = method.ContainingType.ToDisplayString(FullFormat);
                entry.CustomReadName = method.Name;
                return;
            }

            if (method.Parameters.Length == 2
                && method.Parameters[0].RefKind == RefKind.Ref
                && method.Parameters[1].RefKind == RefKind.None
                && IsUtf8JsonReader(method.Parameters[0].Type)
                && IsValueCodecOf(method.Parameters[1].Type, singleTypeParam, compilation))
            {
                entry.CustomReadKind = CustomReadKind.StaticWithCodec;
                entry.CustomReadOwner = method.ContainingType.ToDisplayString(FullFormat);
                entry.CustomReadName = method.Name;
                entry.NeedsCodec = true;
                return;
            }
        }

        issues.Add(new SerializationIssue(SerializationDiagnostics.InvalidHookMethod, targetType.Name,
            $"成员 '{entry.MemberName}' 的 CustomRead='{name}' 签名无效（需为 static {fieldType.ToDisplayString()}(ref Utf8JsonReader)）", location));
    }

    private static IEnumerable<ISymbol> EnumerateAccessibleMembers(INamedTypeSymbol targetType, string name)
    {
        for (INamedTypeSymbol? cur = targetType; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            foreach (ISymbol member in cur.GetMembers(name))
            {
                // 仅允许当前派生类型实际可访问的成员，避免派生类生成 this.PrivateBaseHook() 报 CS0122。
                if (IsMemberAccessibleFromType(member, targetType))
                    yield return member;
            }
        }
    }

    private static void ResolveConstructor(INamedTypeSymbol type, List<FieldEntry> fields, ImmutableArray<SerializationIssue>.Builder issues,
        out bool useParameterizedCtor, out ImmutableArray<CtorArgModel> ctorArgs,
        HashSet<string> ctorFieldNames, HashSet<string> initFieldNames, Dictionary<string, string> ctorDefaults)
    {
        useParameterizedCtor = false;
        ctorArgs = ImmutableArray<CtorArgModel>.Empty;
        SerializationLocation typeLoc = new(GetPrimaryLocation(type));

        List<IMethodSymbol> accessibleCtors = new();
        List<IMethodSymbol> explicitCtors = new();
        bool hasParameterless = type.IsValueType;

        foreach (IMethodSymbol ctor in type.InstanceConstructors)
        {
            if (ctor.IsStatic)
                continue;
            if (!IsMemberAccessibleFromType(ctor, type))
                continue;

            // 排除 record 自动生成的复制构造函数。
            if (type.IsRecord && ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, type))
                continue;

            if (ctor.Parameters.Length == 0)
                hasParameterless = true;

            accessibleCtors.Add(ctor);
            if (FindAttribute(ctor, CtorAttrName) is not null)
                explicitCtors.Add(ctor);
        }

        if (explicitCtors.Count > 1)
        {
            issues.Add(new SerializationIssue(SerializationDiagnostics.NoValidConstructor, type.Name, "存在多个 [JsonConstructor] 构造函数", typeLoc));
            return;
        }

        bool hasReadOnlyField = false;
        for (int i = 0; i < fields.Count; i++)
        {
            if (fields[i].IsReadOnly)
            {
                hasReadOnlyField = true;
                break;
            }
        }

        if (explicitCtors.Count == 1)
        {
            IMethodSymbol chosen = explicitCtors[0];
            if (!TryMatchConstructor(chosen, fields, requireAllReadOnly: false, out ctorArgs, out List<string> matchedNames, ctorDefaults))
            {
                issues.Add(new SerializationIssue(SerializationDiagnostics.NoValidConstructor, type.Name, "[JsonConstructor] 参数无法匹配序列化成员", new SerializationLocation(GetPrimaryLocation(chosen))));
                return;
            }
            useParameterizedCtor = chosen.Parameters.Length > 0;
            bool setsRequired = FindAttribute(chosen, SetsRequiredMembersAttrName) is not null;
            for (int i = 0; i < matchedNames.Count; i++)
                ctorFieldNames.Add(matchedNames[i]);
            VerifyAllReadOnlyCovered(type, fields, ctorFieldNames, typeLoc, issues);
            CollectInitFields(fields, ctorFieldNames, setsRequired, initFieldNames);
            return;
        }

        if (!hasParameterless || hasReadOnlyField)
        {
            List<(IMethodSymbol Ctor, ImmutableArray<CtorArgModel> Args, List<string> Matched, Dictionary<string, string> Defaults)> matches = new();
            foreach (IMethodSymbol ctor in accessibleCtors)
            {
                if (ctor.Parameters.Length == 0)
                    continue;
                Dictionary<string, string> candidateDefaults = new(StringComparer.Ordinal);
                if (TryMatchConstructor(ctor, fields, requireAllReadOnly: true, out ImmutableArray<CtorArgModel> args, out List<string> matched, candidateDefaults))
                    matches.Add((ctor, args, matched, candidateDefaults));
            }

            if (matches.Count == 1)
            {
                useParameterizedCtor = true;
                ctorArgs = matches[0].Args;
                bool setsRequired = FindAttribute(matches[0].Ctor, SetsRequiredMembersAttrName) is not null;
                for (int i = 0; i < matches[0].Matched.Count; i++)
                    ctorFieldNames.Add(matches[0].Matched[i]);
                foreach (KeyValuePair<string, string> kvp in matches[0].Defaults)
                    ctorDefaults[kvp.Key] = kvp.Value;
                CollectInitFields(fields, ctorFieldNames, setsRequired, initFieldNames);
                return;
            }

            if (matches.Count > 1)
            {
                issues.Add(new SerializationIssue(SerializationDiagnostics.NoValidConstructor, type.Name, "存在多个匹配的构造函数，请使用 [JsonConstructor] 显式指定", typeLoc));
                return;
            }

            string reason = hasReadOnlyField ? "存在只读/仅 get 成员且未找到覆盖它们的构造函数" : "缺少可用无参构造函数且未找到匹配构造函数";
            issues.Add(new SerializationIssue(SerializationDiagnostics.NoValidConstructor, type.Name, reason, typeLoc));
            return;
        }

        CollectInitFields(fields, ctorFieldNames, setsRequiredMembers: false, initFieldNames);
    }

    private static void VerifyAllReadOnlyCovered(INamedTypeSymbol type, List<FieldEntry> fields, HashSet<string> ctorFieldNames,
        SerializationLocation loc, ImmutableArray<SerializationIssue>.Builder issues)
    {
        for (int i = 0; i < fields.Count; i++)
        {
            if (fields[i].IsReadOnly && !ctorFieldNames.Contains(fields[i].MemberName))
                issues.Add(new SerializationIssue(SerializationDiagnostics.NoValidConstructor, type.Name, $"只读成员 '{fields[i].MemberName}' 未被构造函数参数覆盖", loc));
        }
    }

    private static void CollectInitFields(List<FieldEntry> fields, HashSet<string> ctorFieldNames, bool setsRequiredMembers,
        HashSet<string> initFieldNames)
    {
        for (int i = 0; i < fields.Count; i++)
        {
            FieldEntry f = fields[i];
            if (f.IsReadOnly)
                continue;

            bool inCtor = ctorFieldNames.Contains(f.MemberName);
            // 构造器未标注 [SetsRequiredMembers] 时，required 成员即便已传入构造参数也须放入对象初始化器避免 CS9035。
            if (f.IsRequired && !setsRequiredMembers)
                initFieldNames.Add(f.MemberName);
            else if (!inCtor && f.IsInitOnly)
                initFieldNames.Add(f.MemberName);
        }
    }

    private static bool TryMatchConstructor(IMethodSymbol ctor, List<FieldEntry> fields, bool requireAllReadOnly,
        out ImmutableArray<CtorArgModel> args, out List<string> matchedNames, Dictionary<string, string> ctorDefaults)
    {
        var argBuilder = ImmutableArray.CreateBuilder<CtorArgModel>(ctor.Parameters.Length);
        matchedNames = new List<string>(ctor.Parameters.Length);
        HashSet<string> matchedSet = new(StringComparer.Ordinal);

        foreach (IParameterSymbol param in ctor.Parameters)
        {
            FieldEntry? found = null;
            for (int i = 0; i < fields.Count; i++)
            {
                FieldEntry candidate = fields[i];
                if (string.Equals(candidate.MemberName, param.Name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate.JsonName, param.Name, StringComparison.OrdinalIgnoreCase))
                {
                    if (SymbolEqualityComparer.Default.Equals(candidate.FieldType, param.Type))
                    {
                        found = candidate;
                        break;
                    }
                }
            }

            if (found is null)
            {
                if (param.HasExplicitDefaultValue)
                {
                    argBuilder.Add(new CtorArgModel(param.Name, string.Empty, IsOmittedOptional: true));
                    continue;
                }
                args = ImmutableArray<CtorArgModel>.Empty;
                return false;
            }

            argBuilder.Add(new CtorArgModel(param.Name, found.MemberName, IsOmittedOptional: false));
            matchedNames.Add(found.MemberName);
            matchedSet.Add(found.MemberName);
            if (param.HasExplicitDefaultValue)
            {
                string? formatted = FormatDefaultValue(param);
                if (formatted is not null)
                    ctorDefaults[found.MemberName] = formatted;
            }
        }

        if (requireAllReadOnly)
        {
            for (int i = 0; i < fields.Count; i++)
            {
                if (fields[i].IsReadOnly && !matchedSet.Contains(fields[i].MemberName))
                {
                    args = ImmutableArray<CtorArgModel>.Empty;
                    return false;
                }
            }
        }

        args = argBuilder.ToImmutable();
        return true;
    }

    private static string? FormatDefaultValue(IParameterSymbol param)
    {
        if (!param.HasExplicitDefaultValue)
            return null;

        object? value = param.ExplicitDefaultValue;
        if (value is null)
        {
            bool isNullableValue = param.Type is INamedTypeSymbol named
                && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
            return param.Type.IsReferenceType || isNullableValue ? "null" : "default!";
        }

        if (param.Type.TypeKind == TypeKind.Enum)
        {
            string? literal = FormatPrimitiveLiteral(value);
            if (literal is null)
                return null;
            return $"unchecked(({param.Type.ToDisplayString(FullFormat)})({literal}))";
        }

        return FormatPrimitiveLiteral(value);
    }

    private static string? FormatPrimitiveLiteral(object value) => value switch
    {
        bool b => b ? "true" : "false",
        string s => SymbolDisplay.FormatLiteral(s, true),
        char c => SymbolDisplay.FormatLiteral(c, true),
        float f => FormatSingleLiteral(f),
        double d => FormatDoubleLiteral(d),
        decimal m => m.ToString("G", CultureInfo.InvariantCulture) + "m",
        byte or sbyte or short or ushort or int or uint or long or ulong => SymbolDisplay.FormatPrimitive(value, quoteStrings: true, useHexadecimalNumbers: false),
        _ => null,
    };

    private static string FormatSingleLiteral(float value)
    {
        if (float.IsNaN(value))
            return "float.NaN";
        if (float.IsPositiveInfinity(value))
            return "float.PositiveInfinity";
        if (float.IsNegativeInfinity(value))
            return "float.NegativeInfinity";
        return value.ToString("R", CultureInfo.InvariantCulture) + "f";
    }

    private static string FormatDoubleLiteral(double value)
    {
        if (double.IsNaN(value))
            return "double.NaN";
        if (double.IsPositiveInfinity(value))
            return "double.PositiveInfinity";
        if (double.IsNegativeInfinity(value))
            return "double.NegativeInfinity";
        return value.ToString("R", CultureInfo.InvariantCulture) + "d";
    }

    private static SerializationBatch BuildBatch(ImmutableArray<SerializationInspection> models,
        ImmutableArray<SerializationInspection> polymorphics, ImmutableArray<SerializationInspection> derived)
    {
        SortedDictionary<string, SerializationTypeResult> resultsByKey = new(StringComparer.Ordinal);
        AddRange(resultsByKey, models);
        AddRange(resultsByKey, polymorphics);
        AddRange(resultsByKey, derived);

        var diagnostics = ImmutableArray.CreateBuilder<SerializationIssue>();
        foreach (SerializationTypeResult result in resultsByKey.Values)
        {
            foreach (SerializationIssue issue in result.DiagnosticInfo.Issues)
                diagnostics.Add(issue);
        }

        // 校验同一程序集内同一 [JsonPolymorphic] 基类下 [JsonDerived] TypeId 是否重复。
        Dictionary<string, Dictionary<string, string>> typeIdsByBase = new(StringComparer.Ordinal);
        HashSet<string> duplicateDerivedKeys = new(StringComparer.Ordinal);
        foreach (SerializationTypeResult result in resultsByKey.Values)
        {
            SerializationDiagnosticInfo info = result.DiagnosticInfo;
            if (info.Issues.Length != 0 || !info.HasDerivedAttr || string.IsNullOrWhiteSpace(info.DerivedTypeId))
                continue;

            foreach (PolymorphicBaseRef baseRef in info.PolymorphicBases)
            {
                if (!typeIdsByBase.TryGetValue(baseRef.FullName, out Dictionary<string, string>? map))
                {
                    map = new Dictionary<string, string>(StringComparer.Ordinal);
                    typeIdsByBase.Add(baseRef.FullName, map);
                }

                if (map.TryGetValue(info.DerivedTypeId!, out string? existingOwner))
                {
                    duplicateDerivedKeys.Add(info.TypeKey);
                    diagnostics.Add(new SerializationIssue(
                        SerializationDiagnostics.InvalidPolymorphicBase,
                        info.SimpleName,
                        $"TypeId '{info.DerivedTypeId}' 在基类 '{baseRef.FullName}' 下与 '{existingOwner}' 重复",
                        info.Location));
                }
                else
                {
                    map.Add(info.DerivedTypeId!, info.SimpleName);
                }
            }
        }

        var emitModels = ImmutableArray.CreateBuilder<SerializationTypeModel>();
        var registryEntries = ImmutableArray.CreateBuilder<PolymorphicRegistryEntry>();
        foreach (SerializationTypeResult result in resultsByKey.Values)
        {
            if (result.DiagnosticInfo.Issues.Length != 0 || duplicateDerivedKeys.Contains(result.DiagnosticInfo.TypeKey))
                continue;

            SerializationTypeModel model = result.Model;
            emitModels.Add(model);
            if (model.HasDerivedAttr && !string.IsNullOrWhiteSpace(model.DerivedTypeId) && model.PolymorphicBases.Length > 0)
            {
                registryEntries.Add(new PolymorphicRegistryEntry(model.TypeKey, model.TypeHash, model.TargetFullName,
                    model.DerivedTypeId!, model.Hosts, model.PolymorphicBases));
            }
        }

        return new SerializationBatch(
            new EquatableArray<SerializationTypeModel>(emitModels.ToImmutable()),
            new EquatableArray<PolymorphicRegistryEntry>(registryEntries.ToImmutable()),
            new EquatableArray<SerializationIssue>(diagnostics.ToImmutable()));
    }

    private static void AddRange(SortedDictionary<string, SerializationTypeResult> map, ImmutableArray<SerializationInspection> items)
    {
        foreach (SerializationInspection inspection in items)
        {
            if (!map.ContainsKey(inspection.Primary.Model.TypeKey))
                map.Add(inspection.Primary.Model.TypeKey, inspection.Primary);
            if (inspection.GenericDerived.HasValue && !map.ContainsKey(inspection.GenericDerived.Value.Model.TypeKey))
                map.Add(inspection.GenericDerived.Value.Model.TypeKey, inspection.GenericDerived.Value);
        }
    }

    private static void ReportDiagnostics(SourceProductionContext output, EquatableArray<SerializationIssue> diagnostics)
    {
        foreach (SerializationIssue issue in diagnostics)
            output.ReportDiagnostic(issue.CreateDiagnostic());
    }

    private static bool HasAnyTypeParameterConstraint(ITypeParameterSymbol tp)
        => tp.HasReferenceTypeConstraint
            || tp.HasValueTypeConstraint
            || tp.HasUnmanagedTypeConstraint
            || tp.HasConstructorConstraint
            || tp.HasNotNullConstraint
            || tp.ConstraintTypes.Length > 0;

    private static bool TryGetGenericDerivedSymbol(AttributeData polyAttr, out INamedTypeSymbol? derivedDef)
    {
        if (polyAttr.ConstructorArguments.Length > 0 && !polyAttr.ConstructorArguments[0].IsNull
            && polyAttr.ConstructorArguments[0].Value is INamedTypeSymbol gd
            && gd.IsUnboundGenericType && gd.Arity == 1)
        {
            derivedDef = gd.OriginalDefinition;
            return true;
        }
        derivedDef = null;
        return false;
    }

    private static bool InheritsFromOpenOrClosed(INamedTypeSymbol derived, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? cur = derived.BaseType; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur, baseType)
                || SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, baseType.OriginalDefinition))
            {
                return true;
            }
        }
        return false;
    }

    private static AttributeData? FindAttribute(ISymbol symbol, string metadataName)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == metadataName)
                return attr;
        }
        return null;
    }

    private static bool IsUtf8JsonWriter(ITypeSymbol type)
        => type.ToDisplayString(FullFormat) == "global::System.Text.Json.Utf8JsonWriter";

    private static bool IsUtf8JsonReader(ITypeSymbol type)
        => type.ToDisplayString(FullFormat) == "global::System.Text.Json.Utf8JsonReader";

    private static bool IsValueCodecOf(ITypeSymbol type, ITypeParameterSymbol? singleTypeParam, Compilation compilation)
    {
        if (singleTypeParam is null || type is not INamedTypeSymbol named || !named.IsGenericType)
            return false;
        INamedTypeSymbol? codecDef = compilation.GetTypeByMetadataName(ValueCodecInterfaceName);
        return codecDef is not null
            && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, codecDef)
            && SymbolEqualityComparer.Default.Equals(named.TypeArguments[0], singleTypeParam);
    }

    private static bool IsAssemblyAccessible(ISymbol symbol)
        => symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal;

    private static bool IsMemberAccessibleFromType(ISymbol member, INamedTypeSymbol fromType)
    {
        if (member.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal)
            return true;

        if (member.DeclaredAccessibility == Accessibility.Private)
            return SymbolEqualityComparer.Default.Equals(member.ContainingType.OriginalDefinition, fromType.OriginalDefinition)
                || IsNestedInside(fromType, member.ContainingType);

        if (member.DeclaredAccessibility is Accessibility.Protected or Accessibility.ProtectedAndInternal)
        {
            for (INamedTypeSymbol? cur = fromType; cur is not null; cur = cur.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, member.ContainingType.OriginalDefinition))
                    return true;
            }
        }
        return false;
    }

    private static bool IsNestedInside(INamedTypeSymbol inner, INamedTypeSymbol outer)
    {
        for (INamedTypeSymbol? cur = inner.ContainingType; cur is not null; cur = cur.ContainingType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, outer.OriginalDefinition))
                return true;
        }
        return false;
    }

    private static Location GetPrimaryLocation(ISymbol symbol)
        => symbol.Locations.Length > 0 ? symbol.Locations[0] : Location.None;

    private static string BuildDeclarationName(INamedTypeSymbol type)
    {
        StringBuilder sb = new();
        sb.Append('@').Append(type.Name);
        if (type.TypeParameters.Length > 0)
        {
            sb.Append('<');
            for (int i = 0; i < type.TypeParameters.Length; i++)
            {
                if (i > 0)
                    sb.Append(", ");
                sb.Append(type.TypeParameters[i].Name);
            }
            sb.Append('>');
        }
        return sb.ToString();
    }

    private static string FormatOpenGenericWithPlaceholder(INamedTypeSymbol openDef)
    {
        // 输出带 {0} 类型参数占位的完全限定名，例如 global::Ns.Track<{0}>
        string full = openDef.ToDisplayString(FullFormat);
        int lt = full.IndexOf('<');
        if (lt >= 0)
            return full.Substring(0, lt) + "<{0}>";
        return full + "<{0}>";
    }

    private static string BuildCanonicalTypeKey(INamedTypeSymbol type)
    {
        Stack<string> parts = new();
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
            parts.Push(cur.Arity > 0 ? $"{cur.Name}`{cur.Arity}" : cur.Name);

        StringBuilder sb = new();
        if (!type.ContainingNamespace.IsGlobalNamespace)
            sb.Append(type.ContainingNamespace.ToDisplayString()).Append('.');
        bool first = true;
        foreach (string part in parts)
        {
            if (!first)
                sb.Append('.');
            first = false;
            sb.Append(part);
        }
        return sb.ToString();
    }

    private static string BuildHintName(string typeKey, string typeHash) => $"{SanitizeIdentifier(typeKey)}_{typeHash}.g.cs";

    private static string ComputeFnv1aHex(string value)
    {
        uint hash = 2166136261u;
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        for (int i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= 16777619u;
        }
        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }

    private static string SanitizeIdentifier(string raw)
    {
        StringBuilder sb = new(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_')
                sb.Append(c);
            else
                sb.Append('_');
        }
        return sb.ToString();
    }

    private static string[] ToSortedArray(HashSet<string> set)
    {
        if (set.Count == 0)
            return Array.Empty<string>();
        string[] arr = new string[set.Count];
        set.CopyTo(arr);
        Array.Sort(arr, StringComparer.Ordinal);
        return arr;
    }
}
