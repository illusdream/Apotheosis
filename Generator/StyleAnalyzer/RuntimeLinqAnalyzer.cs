#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Apotheosis.Generator.StyleAnalyzer
{
    /// <summary>检查 Runtime 和 Content 中的 LINQ 导入与调用。</summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class RuntimeLinqAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor Rule = new("APOT201", "运行时代码禁止使用 System.Linq",
            "Runtime 和 Content 中禁止使用 System.Linq：{0}", "Apotheosis.Performance", DiagnosticSeverity.Error, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(OnCompilationStart);
        }

        private static void OnCompilationStart(CompilationStartAnalysisContext context)
        {
            context.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property.ProjectDir", out string? projectDir);
            string root = string.IsNullOrEmpty(projectDir) ? string.Empty : projectDir!.Replace('\\', '/').TrimEnd('/') + "/";
            var restricted = new HashSet<SyntaxTree>();
            foreach (SyntaxTree tree in context.Compilation.SyntaxTrees)
            {
                string path = tree.FilePath.Replace('\\', '/');
                bool absolute = path.StartsWith("/", StringComparison.Ordinal) || (path.Length > 1 && path[1] == ':');
                if (absolute && root.Length > 0)
                {
                    if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        continue;
                    path = path.Substring(root.Length);
                }

                string[] parts = path.Split('/');
                if (Array.Exists(parts, part => IsDirectory(part, "Generated") || IsDirectory(part, "DebugTool")))
                    continue;

                // 独立 Roslyn 宿主可能只提供绝对文件名，没有 MSBuild 项目目录。
                int count = absolute && root.Length == 0 ? parts.Length - 1 : Math.Min(parts.Length - 1, 1);
                for (int i = 0; i < count; i++)
                {
                    if (IsDirectory(parts[i], "Runtime") || IsDirectory(parts[i], "Content"))
                    {
                        restricted.Add(tree);
                        break;
                    }
                }
            }

            if (restricted.Count == 0)
                return;

            context.RegisterSyntaxNodeAction(nodeContext =>
            {
                var directive = (UsingDirectiveSyntax)nodeContext.Node;
                if (!restricted.Contains(directive.SyntaxTree) || directive.NamespaceOrType is null)
                    return;

                ISymbol? target = nodeContext.SemanticModel.GetSymbolInfo(directive.NamespaceOrType, nodeContext.CancellationToken).Symbol;
                if (target is not null && IsInLinqNamespace(target as INamespaceSymbol ?? target.ContainingNamespace))
                    nodeContext.ReportDiagnostic(Diagnostic.Create(Rule, directive.NamespaceOrType.GetLocation(), target.ToDisplayString()));
            }, SyntaxKind.UsingDirective);

            context.RegisterOperationAction(opContext =>
            {
                IOperation operation = opContext.Operation;
                if (!restricted.Contains(operation.Syntax.SyntaxTree))
                    return;

                ISymbol? member = operation switch
                {
                    IInvocationOperation call => call.TargetMethod,
                    IMemberReferenceOperation reference => reference.Member,
                    IObjectCreationOperation creation => creation.Constructor,
                    _ => null
                };
                if (member is not null && IsInLinqNamespace(member.ContainingNamespace))
                    opContext.ReportDiagnostic(Diagnostic.Create(Rule, operation.Syntax.GetLocation(), member.Name));
            }, OperationKind.Invocation, OperationKind.MethodReference, OperationKind.PropertyReference, OperationKind.FieldReference, OperationKind.EventReference, OperationKind.ObjectCreation);
        }

        private static bool IsDirectory(string name, string expected) => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

        private static bool IsInLinqNamespace(INamespaceSymbol? ns)
        {
            for (; ns is not null; ns = ns.ContainingNamespace)
            {
                if (ns is { Name: "Linq", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } })
                    return true;
            }
            return false;
        }
    }
}
