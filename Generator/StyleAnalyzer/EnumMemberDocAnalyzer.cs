#nullable enable

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Apotheosis.Generator.StyleAnalyzer
{
    /// <summary>检查枚举成员是否包含非空的 XML 摘要。</summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class EnumMemberDocAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor Rule = new("APOT203", "枚举成员必须有 XML <summary> 文档注释",
            "枚举“{0}”的成员“{1}”缺少非空的 XML <summary> 文档注释，含义自明的简单枚举可标注 [SkipEnumDoc]", "Apotheosis.Style", DiagnosticSeverity.Error, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();

            // 命令行编译未启用 XML 输出时，按原预处理条件为每棵需要的树解析一次文档。
            var documentedRoots = new SyntaxTreeValueProvider<SyntaxNode>(tree =>
            {
                var options = (CSharpParseOptions)tree.Options;
                return CSharpSyntaxTree.ParseText(tree.GetText(), options.WithDocumentationMode(DocumentationMode.Parse), tree.FilePath).GetRoot();
            });
            context.RegisterCompilationStartAction(start =>
            {
                INamedTypeSymbol? skipAttribute = start.Compilation.GetTypeByMetadataName("Apotheosis.Runtime.Foundation.SkipEnumDocAttribute");
                start.RegisterSyntaxNodeAction(node =>
                {
                    var declaration = (EnumDeclarationSyntax)node.Node;
                    EnumDeclarationSyntax documented = declaration;
                    if (declaration.SyntaxTree.Options.DocumentationMode == DocumentationMode.None && start.TryGetValue(declaration.SyntaxTree, documentedRoots, out SyntaxNode? root))
                        documented = (EnumDeclarationSyntax)root.FindNode(declaration.Span, getInnermostNodeForTie: true);
                    AnalyzeEnum(node, documented, skipAttribute);
                }, SyntaxKind.EnumDeclaration);
            });
        }

        private static void AnalyzeEnum(SyntaxNodeAnalysisContext context, EnumDeclarationSyntax documented, INamedTypeSymbol? skipAttribute)
        {
            var declaration = (EnumDeclarationSyntax)context.Node;
            if (skipAttribute is not null && declaration.AttributeLists.Count > 0 && context.SemanticModel.GetDeclaredSymbol(declaration, context.CancellationToken) is INamedTypeSymbol symbol)
            {
                foreach (AttributeData attribute in symbol.GetAttributes())
                {
                    if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, skipAttribute))
                        return;
                }
            }

            for (int i = 0; i < declaration.Members.Count; i++)
            {
                EnumMemberDeclarationSyntax member = declaration.Members[i];
                if (!HasSummary(documented.Members[i]))
                    context.ReportDiagnostic(Diagnostic.Create(Rule, member.Identifier.GetLocation(), declaration.Identifier.ValueText, member.Identifier.ValueText));
            }
        }

        private static bool HasSummary(EnumMemberDeclarationSyntax member)
        {
            foreach (SyntaxTrivia trivia in member.GetLeadingTrivia())
            {
                if (trivia.GetStructure() is not DocumentationCommentTriviaSyntax doc)
                    continue;

                foreach (SyntaxNode node in doc.DescendantNodes())
                {
                    if (node is not XmlElementSyntax element || element.StartTag.Name.ToString() != "summary" || element.EndTag.Name.ToString() != "summary")
                        continue;

                    // 只计算正文，忽略标签名、属性、注释和文档行前缀。
                    foreach (SyntaxToken token in element.DescendantTokens())
                    {
                        if (token.Parent is XmlTextSyntax or XmlCDataSectionSyntax && !string.IsNullOrWhiteSpace(token.ValueText)
                            && (token.IsKind(SyntaxKind.XmlTextLiteralToken) || token.IsKind(SyntaxKind.XmlEntityLiteralToken)))
                            return true;
                    }
                }
            }
            return false;
        }
    }
}
