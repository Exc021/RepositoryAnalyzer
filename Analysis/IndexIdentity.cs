using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Analysis;

internal static class IndexIdentity
{
    // Length/escaping are unambiguous; IDs do not depend on Roslyn's session GUIDs.
    public static string Create(params string?[] parts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts))));

    public static string RelativePath(string root, string path) =>
        System.IO.Path.GetRelativePath(root, System.IO.Path.GetFullPath(path)).Replace('\\', '/');

    public static string FindSourceRoot(string solutionPath)
    {
        var directory = new DirectoryInfo(System.IO.Path.GetDirectoryName(solutionPath)!);
        for (var current = directory; current is not null; current = current.Parent)
        {
            var git = System.IO.Path.Combine(current.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return current.FullName;
        }
        return directory.FullName;
    }

    public static ProjectEntry Project(Project project, Compilation? compilation, string root)
    {
        var path = project.FilePath is { } filePath ? RelativePath(root, filePath) : "<no-project-path>";
        var defines = (project.ParseOptions as CSharpParseOptions)?.PreprocessorSymbolNames
            .Order(StringComparer.Ordinal).ToArray() ?? [];
        var framework = compilation?.Assembly.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.Versioning.TargetFrameworkAttribute")
            ?.ConstructorArguments.FirstOrDefault().Value as string;
        var assembly = compilation?.AssemblyName ?? project.AssemblyName;
        var id = Create("project", path, project.Name, project.Language, assembly, framework,
            (project.ParseOptions as CSharpParseOptions)?.LanguageVersion.ToString(), string.Join(";", defines),
            project.CompilationOptions?.OutputKind.ToString(),
            project.CompilationOptions?.Platform.ToString());
        return new ProjectEntry
        {
            Id = id, Path = path, Name = project.Name, Language = project.Language,
            ContextKey = ContextKey(project, root),
            AssemblyName = assembly, TargetFramework = framework, PreprocessorSymbols = defines,
            DocumentCount = project.DocumentIds.Count,
            ProjectReferenceCount = project.ProjectReferences.Count()
        };
    }

    public static string ContextKey(Project project, string root) => Create("project-context",
        project.FilePath is { } path ? RelativePath(root, path) : "<no-project-path>",
        project.Name, project.Language, project.AssemblyName,
        (project.ParseOptions as CSharpParseOptions)?.LanguageVersion.ToString(),
        string.Join(";", ((project.ParseOptions as CSharpParseOptions)?.PreprocessorSymbolNames ?? []).Order(StringComparer.Ordinal)),
        project.CompilationOptions?.OutputKind.ToString(), project.CompilationOptions?.Platform.ToString());
}
