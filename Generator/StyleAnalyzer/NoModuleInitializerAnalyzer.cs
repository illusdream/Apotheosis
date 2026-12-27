#nullable enable

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Apotheosis.Generator.StyleAnalyzer
{
    /// <summary>检查源码中是否违规使用 <c>[ModuleInitializer]</c> 特性。</summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class NoModuleInitializerAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor Rule = new("APOT204", "禁止使用 [ModuleInitializer]",
            "禁止使用 [ModuleInitializer]；跨宿主纯托管注册请收口至 ApotheosisBootstrap，游戏运行时初始化请放 Mod.Load() / ModSystem.Load()",
            "Apotheosis.Style", DiagnosticSeverity.Error, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(OnCompilationStart);
        }

        private static void OnCompilationStart(CompilationStartAnalysisContext context)
        {
            INamedTypeSymbol? moduleInitAttr = context.Compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.ModuleInitializerAttribute");
            if (moduleInitAttr is null)
                return;

            context.RegisterSyntaxNodeAction(nodeContext =>
            {
                var attribute = (AttributeSyntax)nodeContext.Node;
                ITypeSymbol? attrType = nodeContext.SemanticModel.GetTypeInfo(attribute, nodeContext.CancellationToken).Type
                    ?? nodeContext.SemanticModel.GetSymbolInfo(attribute, nodeContext.CancellationToken).Symbol?.ContainingType;
                if (attrType is not null && SymbolEqualityComparer.Default.Equals(attrType, moduleInitAttr))
                    nodeContext.ReportDiagnostic(Diagnostic.Create(Rule, attribute.GetLocation()));
            }, SyntaxKind.Attribute);
        }
    }
}
