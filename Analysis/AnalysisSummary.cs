using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Analysis;

public static class AnalysisSummary
{
    public static void WriteProject(ProjectEntry project, TextWriter output)
    {
        foreach (var kind in Enum.GetValues<IndexedSymbolKind>())
        {
            var symbols = project.Symbols.Where(s => s.Kind == kind).ToArray();
            output.WriteLine($"{kind} symbols: {symbols.Length}");
            foreach (var symbol in symbols.OrderBy(s => s.QualifiedName, StringComparer.Ordinal).Take(3))
                output.WriteLine($"  {symbol.Signature} ({symbol.DeclarationIds.Count} declaration(s))");
        }
        output.WriteLine($"Excluded generated syntax trees: {project.ExcludedGeneratedTreeCount}");
        output.WriteLine($"Project dependencies: {project.Relationships.Dependencies.Count}");
        output.WriteLine($"Symbol references: {project.Relationships.References.Count}");
        output.WriteLine($"Calls: {project.Relationships.Calls.Count}");
        output.WriteLine($"Inheritance/implementation relationships: {project.Relationships.Inheritance.Count}");
        output.WriteLine($"Project status: {project.Status}");
    }

    public static void Write(RepositoryIndex index, TextWriter output)
    {
        output.WriteLine();
        output.WriteLine(new string('=', 60));
        output.WriteLine("ANALYSIS SUMMARY");
        output.WriteLine(new string('=', 60));
        output.WriteLine($"Solution: {index.SolutionPath}");
        output.WriteLine($"Source root: {index.SourceRoot}");
        output.WriteLine($"Projects: {index.Projects.Count}");
        output.WriteLine($"Analyzed projects: {index.Projects.Count(p => p.Status is ProjectAnalysisStatus.Succeeded or ProjectAnalysisStatus.CompilerErrors)}");
        output.WriteLine($"Failed projects: {index.Projects.Count(p => p.Status is not (ProjectAnalysisStatus.Succeeded or ProjectAnalysisStatus.CompilerErrors))}");
        output.WriteLine($"Compiler errors: {index.Projects.Sum(p => p.ErrorCount)}");
        output.WriteLine($"Compiler warnings: {index.Projects.Sum(p => p.WarningCount)}");
        output.WriteLine($"Workspace failures: {index.WorkspaceIssues.Count(i => i.Kind == "Failure")}");
        output.WriteLine($"Workspace warnings: {index.WorkspaceIssues.Count(i => i.Kind == "Warning")}");
        foreach (var kind in Enum.GetValues<IndexedSymbolKind>())
            output.WriteLine($"{kind} symbols (project/target contexts): {index.Projects.Sum(p => p.Symbols.Count(s => s.Kind == kind))}");
        output.WriteLine($"Distinct source paths: {index.Files.Values.Select(f => f.Path).Distinct(StringComparer.Ordinal).Count()}");
        output.WriteLine($"Source content variants: {index.Files.Count}");
        output.WriteLine($"Shared source declarations: {index.Declarations.Count}");
        output.WriteLine($"Project dependencies: {index.Projects.Sum(p => p.Relationships.Dependencies.Count)}");
        foreach (var resolution in Enum.GetValues<DependencyResolution>())
            output.WriteLine($"Project dependencies ({resolution}): {index.Projects.Sum(p => p.Relationships.Dependencies.Count(d => d.Resolution == resolution))}");
        output.WriteLine($"Symbol references: {index.Projects.Sum(p => p.Relationships.References.Count)}");
        output.WriteLine($"Calls: {index.Projects.Sum(p => p.Relationships.Calls.Count)}");
        output.WriteLine($"Inheritance/implementation relationships: {index.Projects.Sum(p => p.Relationships.Inheritance.Count)}");
        output.WriteLine($"Shared reference sites: {index.ReferenceSites.Count}");
        foreach (var resolution in Enum.GetValues<TargetResolution>())
            output.WriteLine($"Relationship targets ({resolution}): {index.Projects.Sum(p => p.Relationships.Targets.Values.Count(t => t.Resolution == resolution))}");
        foreach (var project in index.Projects)
            foreach (var target in project.Relationships.Targets.Values.Where(t => t.Resolution is TargetResolution.Unresolved or TargetResolution.PendingProject).Take(5))
            {
                var reference = project.Relationships.References.FirstOrDefault(r => r.TargetId == target.Id);
                var position = reference is not null && index.ReferenceSites.TryGetValue(reference.SiteId, out var site)
                    ? $"{index.Files[site.FileId].Path}:{site.StartLine}:{site.StartColumn}" : "<no reference site>";
                output.WriteLine($"[UNRESOLVED] {project.Name} {position}: {target.Signature} ({target.Reason ?? target.Resolution.ToString()}; candidates: {target.CandidateTargetIds.Count})");
            }
        output.WriteLine($"Excluded generated syntax trees (project/target contexts): {index.Projects.Sum(p => p.ExcludedGeneratedTreeCount)}");
        output.WriteLine($"Index health: {(index.HasCompletenessIssues ? "INCOMPLETE - inspect workspace/compiler/project/relationship diagnostics" : "No reported completeness issues")}");
        output.WriteLine($"Elapsed time: {index.Elapsed}");
        output.WriteLine($"Peak process working set: {index.PeakWorkingSetBytes / (1024d * 1024):F1} MiB");
    }
}
