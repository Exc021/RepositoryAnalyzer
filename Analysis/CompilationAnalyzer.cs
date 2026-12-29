using Microsoft.CodeAnalysis;
using RepositoryAnalyzer.Extraction;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Analysis;

public sealed class CompilationAnalyzer(TextWriter output)
{
    public async Task<ProjectEntry> AnalyzeAsync(Project project, RepositoryIndex index,
        CancellationToken cancellationToken = default)
    {
        output.WriteLine();
        output.WriteLine(new string('-', 60));
        output.WriteLine($"Project: {project.Name}");
        output.WriteLine($"Language: {project.Language}");
        output.WriteLine($"Documents: {project.DocumentIds.Count}");
        output.WriteLine($"Project references: {project.ProjectReferences.Count()}");
        var entry = IndexIdentity.Project(project, null, index.SourceRoot);
        entry.Relationships.Dependencies.AddRange(ProjectDependencyExtractor.Extract(project, entry, index.SourceRoot));
        try
        {
            var compilation = await project.GetCompilationAsync(cancellationToken);
            if (compilation is null)
            {
                entry.Status = ProjectAnalysisStatus.CompilationUnavailable;
                entry.Failure = "Compilation unavailable.";
                output.WriteLine(entry.Failure);
                return entry;
            }
            entry = IndexIdentity.Project(project, compilation, index.SourceRoot);
            entry.Relationships.Dependencies.AddRange(ProjectDependencyExtractor.Extract(project, entry, index.SourceRoot));
            var diagnostics = compilation.GetDiagnostics(cancellationToken);
            entry.ErrorCount = diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
            entry.WarningCount = diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
            entry.SyntaxTreeCount = compilation.SyntaxTrees.Count();
            entry.MetadataReferenceCount = compilation.References.Count();
            output.WriteLine($"Assembly: {entry.AssemblyName}");
            output.WriteLine($"Target framework: {entry.TargetFramework ?? "<unknown>"}");
            output.WriteLine($"Syntax trees: {entry.SyntaxTreeCount}");
            output.WriteLine($"Metadata references: {entry.MetadataReferenceCount}");
            output.WriteLine($"Errors: {entry.ErrorCount}");
            output.WriteLine($"Warnings: {entry.WarningCount}");
            foreach (var error in diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(10))
                output.WriteLine($"[ERROR] {error}");
            foreach (var warning in diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).Take(5))
                output.WriteLine($"[WARNING] {warning}");

            if (project.Language != LanguageNames.CSharp)
            {
                entry.Status = ProjectAnalysisStatus.UnsupportedLanguage;
                entry.Failure = "Symbol extraction currently supports C# only.";
                output.WriteLine(entry.Failure);
                return entry;
            }

            var regularTrees = new HashSet<SyntaxTree>();
            foreach (var document in project.Documents)
            {
                var tree = await document.GetSyntaxTreeAsync(cancellationToken);
                if (tree is not null)
                    regularTrees.Add(tree);
            }
            var extraction = new SymbolExtractor().Extract(compilation, entry.Id, index.SourceRoot, regularTrees, cancellationToken);
            var relationships = new RelationshipExtractor().Extract(project, compilation, entry, extraction, index.SourceRoot, cancellationToken);
            entry.Symbols.AddRange(extraction.Symbols);
            entry.Relationships = relationships.Relationships;
            entry.ExcludedGeneratedTreeCount = extraction.ExcludedGeneratedTreeCount;
            foreach (var file in extraction.Files)
                index.Files.TryAdd(file.Key, file.Value);
            foreach (var declaration in extraction.Declarations)
                index.Declarations.TryAdd(declaration.Key, declaration.Value);
            foreach (var site in relationships.Sites)
                index.ReferenceSites.TryAdd(site.Key, site.Value);
            entry.Status = entry.ErrorCount == 0 ? ProjectAnalysisStatus.Succeeded : ProjectAnalysisStatus.CompilerErrors;
            AnalysisSummary.WriteProject(entry, output);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            entry.Status = ProjectAnalysisStatus.Failed;
            entry.Failure = ex.Message;
            output.WriteLine($"[ANALYSIS FAILED] {ex.Message}");
        }
        return entry;
    }
}
