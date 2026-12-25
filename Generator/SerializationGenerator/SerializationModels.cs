using System;
using Apotheosis.Generator.AssetPathGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Apotheosis.Generator.SerializationGenerator;

internal enum SerializationValueKind
{
    Bool,
    Byte,
    Int16,
    UInt16,
    Int32,
    Single,
    Double,
    String,
    Angle,
    Vector2,
    Vector3,
    Vector4,
    Quaternion,
    Color,
    Transform3D,
    Enum,
    NullableValue,
    List,
    Array,
    ReadOnlyList,
    Model,
    TypeParameter,
    Codec,
}

internal enum WriteIfKind
{
    None,
    Member,
    StaticMember,
    Method,
    StaticMethod,
}

internal enum CustomWriteKind
{
    None,
    StaticValue,
    StaticValueWithCodec,
    Instance,
    InstanceWithCodec,
}

internal enum CustomReadKind
{
    None,
    Static,
    StaticWithCodec,
}

internal readonly struct SerializationLocation : IEquatable<SerializationLocation>
{
    public string Path { get; }
    public TextSpan Span { get; }
    public LinePositionSpan Lines { get; }

    public SerializationLocation(Location location)
    {
        FileLinePositionSpan lines = location.GetLineSpan();
        Path = lines.Path;
        Span = location.SourceSpan;
        Lines = lines.Span;
    }

    public Location ToLocation() => Location.Create(Path, Span, Lines);

    public bool Equals(SerializationLocation other)
        => string.Equals(Path, other.Path, StringComparison.Ordinal) && Span.Equals(other.Span) && Lines.Equals(other.Lines);

    public override bool Equals(object? obj) => obj is SerializationLocation other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(Path);
            hash = (hash * 31) + Span.GetHashCode();
            hash = (hash * 31) + Lines.GetHashCode();
            return hash;
        }
    }
}

internal record struct SerializationIssue(DiagnosticDescriptor Rule, string TargetName, string Detail, SerializationLocation Location)
{
    public Diagnostic CreateDiagnostic() => Diagnostic.Create(Rule, Location.ToLocation(), TargetName, Detail);
}

internal record struct SerializationHost(string Keyword, string Name, string DeclarationName, string FullName, bool Accessible, bool IsGeneric);

internal record struct EnumWriteEntry(string MemberFullName, string Name);

internal record struct EnumReadEntry(string MemberFullName, string Name);

internal record struct EnumModel(string FullName, string SimpleName, string HelperSuffix, EquatableArray<EnumWriteEntry> WriteEntries,
    EquatableArray<EnumReadEntry> ReadEntries);

// 递归描述字段/元素类型的序列化计划，纯值不可变以便增量缓存。
internal sealed class SerializationTypeSpec : IEquatable<SerializationTypeSpec>
{
    public SerializationValueKind Kind { get; }
    public string FullTypeName { get; }
    public bool IsNullableReference { get; }
    public bool PassesSingleTypeParam { get; }
    public string? EnumHelperSuffix { get; }
    public SerializationTypeSpec? ElementType { get; }

    public SerializationTypeSpec(SerializationValueKind kind, string fullTypeName, bool isNullableReference, bool passesSingleTypeParam,
        string? enumHelperSuffix, SerializationTypeSpec? elementType)
    {
        Kind = kind;
        FullTypeName = fullTypeName;
        IsNullableReference = isNullableReference;
        PassesSingleTypeParam = passesSingleTypeParam;
        EnumHelperSuffix = enumHelperSuffix;
        ElementType = elementType;
    }

    public bool Equals(SerializationTypeSpec? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null)
            return false;

        return Kind == other.Kind
            && IsNullableReference == other.IsNullableReference
            && PassesSingleTypeParam == other.PassesSingleTypeParam
            && string.Equals(FullTypeName, other.FullTypeName, StringComparison.Ordinal)
            && string.Equals(EnumHelperSuffix, other.EnumHelperSuffix, StringComparison.Ordinal)
            && Equals(ElementType, other.ElementType);
    }

    public override bool Equals(object? obj) => Equals(obj as SerializationTypeSpec);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = (hash * 31) + (int)Kind;
            hash = (hash * 31) + (IsNullableReference ? 1 : 0);
            hash = (hash * 31) + (PassesSingleTypeParam ? 1 : 0);
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(FullTypeName);
            hash = (hash * 31) + (EnumHelperSuffix is null ? 0 : StringComparer.Ordinal.GetHashCode(EnumHelperSuffix));
            hash = (hash * 31) + (ElementType is null ? 0 : ElementType.GetHashCode());
            return hash;
        }
    }
}

internal record struct SerializationFieldModel(string MemberName, string JsonName, SerializationTypeSpec TypeSpec, bool IsReadOnly,
    bool IsInitOnly, bool IsRequired, bool HasWriteIf, WriteIfKind WriteIfKind, string WriteIfOwner, string WriteIfName,
    CustomWriteKind CustomWriteKind, string CustomWriteOwner, string CustomWriteName,
    CustomReadKind CustomReadKind, string CustomReadOwner, string CustomReadName,
    bool NeedsLocal, bool InCtor, bool InInitializer, string? DefaultExpr,
    bool IsBaseField, string DeclaringFullName);

internal record struct CtorArgModel(string ParameterName, string FieldMemberName, bool IsOmittedOptional);

internal record struct PolymorphicBaseRef(string FullName, string TypeProperty, bool InSameAssembly);

// 纯代码生成模型（不含 Location 与 Diagnostic），保证插空行/注释不触发 .g.cs 重生成。
internal readonly record struct SerializationTypeModel
{
    public string TypeKey { get; }
    public string TypeHash { get; }
    public string HintName { get; }
    public string Namespace { get; }
    public EquatableArray<SerializationHost> Hosts { get; }
    public string TargetFullName { get; }
    public string SimpleName { get; }
    public bool IsValueType { get; }
    public bool IsAbstract { get; }
    public bool IsSealed { get; }
    public bool IsSingleParamGeneric { get; }
    public string? SingleTypeParamName { get; }
    public bool HasModelAttr { get; }
    public int Version { get; }
    public bool HasPolymorphicAttr { get; }
    public string PolymorphicTypeProperty { get; }
    public bool HasGenericDerived { get; }
    public string? GenericDerivedOpenFullName { get; }
    public string? GenericDerivedNamespaceAndName { get; }
    public bool HasDerivedAttr { get; }
    public string? DerivedTypeId { get; }
    public bool HasPolymorphicAncestor { get; }
    public bool IsGenericDerivedTarget { get; }
    public EquatableArray<PolymorphicBaseRef> PolymorphicBases { get; }
    public EquatableArray<string> DiscriminatorSkipProperties { get; }
    public EquatableArray<string> DiscriminatorWriteProperties { get; }
    public EquatableArray<SerializationFieldModel> Fields { get; }
    public EquatableArray<EnumModel> Enums { get; }
    public bool UseParameterizedCtor { get; }
    public EquatableArray<CtorArgModel> CtorArgs { get; }
    public bool NeedsAnyCodec { get; }
    public bool EmitReadableInterface { get; }
    public bool EmitWritableInterface { get; }
    public bool HidesBaseReadJson { get; }

    public SerializationTypeModel(string typeKey, string typeHash, string hintName, string ns, EquatableArray<SerializationHost> hosts,
        string targetFullName, string simpleName, bool isValueType, bool isAbstract, bool isSealed, bool isSingleParamGeneric,
        string? singleTypeParamName, bool hasModelAttr, int version, bool hasPolymorphicAttr, string polymorphicTypeProperty,
        bool hasGenericDerived, string? genericDerivedOpenFullName, string? genericDerivedNamespaceAndName, bool hasDerivedAttr,
        string? derivedTypeId, bool hasPolymorphicAncestor, bool isGenericDerivedTarget, EquatableArray<PolymorphicBaseRef> polymorphicBases,
        EquatableArray<string> discriminatorSkipProperties, EquatableArray<string> discriminatorWriteProperties,
        EquatableArray<SerializationFieldModel> fields, EquatableArray<EnumModel> enums, bool useParameterizedCtor,
        EquatableArray<CtorArgModel> ctorArgs, bool needsAnyCodec, bool emitReadableInterface, bool emitWritableInterface,
        bool hidesBaseReadJson)
    {
        TypeKey = typeKey;
        TypeHash = typeHash;
        HintName = hintName;
        Namespace = ns;
        Hosts = hosts;
        TargetFullName = targetFullName;
        SimpleName = simpleName;
        IsValueType = isValueType;
        IsAbstract = isAbstract;
        IsSealed = isSealed;
        IsSingleParamGeneric = isSingleParamGeneric;
        SingleTypeParamName = singleTypeParamName;
        HasModelAttr = hasModelAttr;
        Version = version;
        HasPolymorphicAttr = hasPolymorphicAttr;
        PolymorphicTypeProperty = polymorphicTypeProperty;
        HasGenericDerived = hasGenericDerived;
        GenericDerivedOpenFullName = genericDerivedOpenFullName;
        GenericDerivedNamespaceAndName = genericDerivedNamespaceAndName;
        HasDerivedAttr = hasDerivedAttr;
        DerivedTypeId = derivedTypeId;
        HasPolymorphicAncestor = hasPolymorphicAncestor;
        IsGenericDerivedTarget = isGenericDerivedTarget;
        PolymorphicBases = polymorphicBases;
        DiscriminatorSkipProperties = discriminatorSkipProperties;
        DiscriminatorWriteProperties = discriminatorWriteProperties;
        Fields = fields;
        Enums = enums;
        UseParameterizedCtor = useParameterizedCtor;
        CtorArgs = ctorArgs;
        NeedsAnyCodec = needsAnyCodec;
        EmitReadableInterface = emitReadableInterface;
        EmitWritableInterface = emitWritableInterface;
        HidesBaseReadJson = hidesBaseReadJson;
    }
}

// 单独承载诊断与源码位置，与纯代码生成模型隔离。
internal record struct SerializationDiagnosticInfo(string TypeKey, string SimpleName, bool HasDerivedAttr, string? DerivedTypeId,
    EquatableArray<PolymorphicBaseRef> PolymorphicBases, EquatableArray<SerializationIssue> Issues, SerializationLocation Location);

// 纯值注册项（不含 Location），供 JsonPolymorphicRegistry.g.cs 独立增量缓存。
internal record struct PolymorphicRegistryEntry(string TypeKey, string TypeHash, string TargetFullName, string DerivedTypeId,
    EquatableArray<SerializationHost> Hosts, EquatableArray<PolymorphicBaseRef> PolymorphicBases);

internal record struct SerializationTypeResult(SerializationTypeModel Model, SerializationDiagnosticInfo DiagnosticInfo);

internal record struct SerializationInspection(SerializationTypeResult Primary, SerializationTypeResult? GenericDerived);

internal record struct SerializationBatch(EquatableArray<SerializationTypeModel> EmitModels,
    EquatableArray<PolymorphicRegistryEntry> RegistryEntries, EquatableArray<SerializationIssue> Diagnostics);
