#nullable enable

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Apotheosis.Generator.StyleAnalyzer
{
    /// <summary>检查嵌套三元表达式。</summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class NestedConditionalAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor Rule = new("APOT202", "禁止嵌套三元表达式",
            "请将嵌套三元表达式拆分为 if / else 或 switch 表达式，以提高可读性", "Apotheosis.Style", DiagnosticSeverity.Error, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSyntaxNodeAction(AnalyzeConditional, SyntaxKind.ConditionalExpression);
        }

        private static void AnalyzeConditional(SyntaxNodeAnalysisContext context)
        {
            var expression = (ConditionalExpressionSyntax)context.Node;
            for (SyntaxNode? parent = expression.Parent; parent is not null; parent = parent.Parent)
            {
                // Lambda 和匿名方法的函数体独立求值。
                if (parent is AnonymousFunctionExpressionSyntax or StatementSyntax or MemberDeclarationSyntax)
                    return;
                if (parent is ConditionalExpressionSyntax)
                {
                    context.ReportDiagnostic(Diagnostic.Create(Rule, expression.QuestionToken.GetLocation()));
                    return;
                }
            }
        }
    }
}
