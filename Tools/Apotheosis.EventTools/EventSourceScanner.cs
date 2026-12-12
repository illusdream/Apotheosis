using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Apotheosis.EventTools;

internal static class EventSourceScanner
{
    private const string EventAttributeMetadataName = "Apotheosis.Runtime.Events.EventAttribute";

    private static readonly SymbolDisplayFormat FullNameFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces);

    private static readonly HashSet<string> ExcludedDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Generator",
        "Generated",
        "Tools",
        "bin",
        "obj",
        ".git",
        ".idea",
        ".vs",
        "DebugTool",
    };

    /// <summary>
    /// 扫描项目源码中所有标记了 [Event] 的有效非泛型 struct，返回按 Ordinal 排序的完全限定类型名。
    /// </summary>
    public static List<string> ScanActiveEvents(string projectDir)
    {
        var sourceFiles = new List<string>();
        CollectSourceFiles(projectDir, sourceFiles);
        sourceFiles.Sort(StringComparer.OrdinalIgnoreCase);

        CSharpParseOptions parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var syntaxTrees = new List<SyntaxTree>(sourceFiles.Count);
        for (int i = 0; i < sourceFiles.Count; i++)
        {
            string filePath = sourceFiles[i];
            string sourceText = File.ReadAllText(filePath, Encoding.UTF8);
            syntaxTrees.Add(CSharpSyntaxTree.ParseText(sourceText, parseOptions, path: filePath));
        }

        // 仅加载最基础的 BCL 引用构建轻量语义编译，避免依赖 tML / XNA 程序集
        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName: "Apotheosis.EventTools.Scan",
            syntaxTrees: syntaxTrees,
            references: CreateCoreReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        INamedTypeSymbol? eventAttrSymbol = compilation.GetTypeByMetadataName(EventAttributeMetadataName);
        if (eventAttrSymbol is null)
        {
            return new List<string>();
        }

        var found = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < syntaxTrees.Count; i++)
        {
            SyntaxTree tree = syntaxTrees[i];
            SyntaxNode root = tree.GetRoot();
            SemanticModel? model = null;

            foreach (TypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (typeDecl is not (StructDeclarationSyntax or RecordDeclarationSyntax))
                {
                    continue;
                }

                if (typeDecl.AttributeLists.Count == 0)
                {
                    continue;
                }

                model ??= compilation.GetSemanticModel(tree);
                if (model.GetDeclaredSymbol(typeDecl) is not INamedTypeSymbol type)
                {
                    continue;
                }

                if (!HasEventAttribute(type, eventAttrSymbol))
                {
                    continue;
                }

                if (!IsValidEventType(compilation, type))
                {
                    continue;
                }

                string fullTypeName = type.ToDisplayString(FullNameFormat);
                if (!string.IsNullOrEmpty(fullTypeName))
                {
                    found.Add(fullTypeName);
                }
            }
        }

        var result = found.ToList();
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static List<MetadataReference> CreateCoreReferences()
    {
        var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = new List<MetadataReference>();

        AddAssemblyReference(typeof(object).Assembly, locations, references);
        AddAssemblyReference(typeof(Attribute).Assembly, locations, references);
        AddAssemblyReference(typeof(ValueType).Assembly, locations, references);

        try
        {
            AddAssemblyReference(Assembly.Load("System.Runtime"), locations, references);
        }
        catch
        {
            // System.Private.CoreLib 已提供核心基础类型，无法加载 System.Runtime 时静默跳过
        }

        return references;
    }

    private static void AddAssemblyReference(Assembly assembly, HashSet<string> locations, List<MetadataReference> references)
    {
        string location = assembly.Location;
        if (!string.IsNullOrEmpty(location) && locations.Add(location))
        {
            references.Add(MetadataReference.CreateFromFile(location));
        }
    }

    private static bool HasEventAttribute(INamedTypeSymbol type, INamedTypeSymbol eventAttrSymbol)
    {
        var attributes = type.GetAttributes();
        for (int i = 0; i < attributes.Length; i++)
        {
            if (SymbolEqualityComparer.Default.Equals(attributes[i].AttributeClass, eventAttrSymbol))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsValidEventType(CSharpCompilation compilation, INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Struct)
        {
            return false;
        }

        if (type.IsRefLikeType)
        {
            return false;
        }

        if (type.IsGenericType)
        {
            return false;
        }

        for (INamedTypeSymbol? owner = type; owner is not null; owner = owner.ContainingType)
        {
            if (owner.IsFileLocal || owner.IsGenericType)
            {
                return false;
            }
        }

        if (!compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
        {
            return false;
        }

        return true;
    }

    private static void CollectSourceFiles(string directory, List<string> output)
    {
        foreach (string file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.TopDirectoryOnly))
        {
            output.Add(file);
        }

        foreach (string subDir in Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly))
        {
            string dirName = Path.GetFileName(subDir);
            if (ExcludedDirNames.Contains(dirName))
            {
                continue;
            }

            CollectSourceFiles(subDir, output);
        }
    }
}
