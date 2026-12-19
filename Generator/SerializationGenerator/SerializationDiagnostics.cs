using Microsoft.CodeAnalysis;

namespace Apotheosis.Generator.SerializationGenerator;

/// <summary>定义零反射 JSON 源生成器的诊断规则。</summary>
internal static class SerializationDiagnostics
{
    private const string Category = "Apotheosis.SerializationGenerator";

    public static readonly DiagnosticDescriptor NotPartial = new("APOT601", "序列化类型必须声明为 partial",
        "类型“{0}”或其外层类型未声明为 partial：{1}", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor InvalidVersion = new("APOT602", "序列化版本号无效",
        "类型“{0}”的 [JsonModel] Version 不能小于 0：{1}", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor UnsupportedMemberType = new("APOT603", "不支持的序列化成员类型",
        "类型“{0}”的成员类型不受支持：{1}", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor DuplicateFieldName = new("APOT604", "JSON 字段名重复",
        "类型“{0}”中存在重复的 JSON 字段名：{1}", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor InvalidPolymorphicBase = new("APOT605", "多态配置无效",
        "类型“{0}”的多态配置无效：{1}", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor InvalidGenericDerived = new("APOT606", "泛型多态配置无效",
        "类型“{0}”的 [JsonPolymorphic] 配置无效：{1}", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor InvalidHookMethod = new("APOT607", "序列化钩子成员无效",
        "类型“{0}”的序列化钩子找不到合法签名：{1}", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor NoValidConstructor = new("APOT608", "缺少可用的反序列化构造函数",
        "类型“{0}”无法确定合法的反序列化构造方式：{1}", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor InvalidHost = new("APOT609", "序列化宿主类型无效",
        "类型“{0}”不支持当前序列化特性：{1}", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor InvalidFieldMember = new("APOT610", "序列化成员声明无效",
        "类型“{0}”的成员无法参与序列化：{1}", Category, DiagnosticSeverity.Error, true);
}
