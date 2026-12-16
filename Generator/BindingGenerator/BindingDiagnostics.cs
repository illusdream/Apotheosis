using Microsoft.CodeAnalysis;

namespace Apotheosis.Generator.BindingGenerator;

/// <summary>定义绑定生成器的诊断规则。</summary>
internal static class BindingDiagnostics
{
    private const string Category = "Apotheosis.BindingGenerator";

    public static readonly DiagnosticDescriptor NotPartial = new("APOT501", "绑定类型必须声明为 partial",
        "成员“{0}”所在类型或外层类型“{1}”未声明为 partial", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor Inaccessible = new("APOT502", "绑定成员必须可读或可写",
        "成员“{0}”是常量或没有外部可访问的读取或写入方式", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor StaticMember = new("APOT503", "不能绑定静态成员",
        "成员“{0}”为 static，[Bindable] 仅支持实例成员", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor Unsupported = new("APOT504", "不支持的绑定类型或成员",
        "成员“{0}”不受 [Bindable] 支持：{1}", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor DuplicateId = new("APOT505", "属性标识重复",
        "成员“{0}”的属性标识“{1}”在同一类型中重复", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor NotClass = new("APOT506", "绑定宿主必须是引用类型",
        "成员“{0}”所在类型“{1}”必须是 class 或 record class", Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor InvalidId = new("APOT507", "属性标识无效",
        "成员“{0}”的 [Bindable] 显式 Id 不能为空或仅包含空白字符", Category, DiagnosticSeverity.Error, true);
}
