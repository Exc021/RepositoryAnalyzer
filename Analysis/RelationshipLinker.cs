using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Analysis;

public static class RelationshipLinker
{
    // Runs after all project extractions, independent of solution/project enumeration order.
    // Only the data model is needed; no compilations or Roslyn symbols survive here.
    public static void Resolve(RepositoryIndex index)
    {
        var projects = index.Projects.Where(p => p.ContextKey.Length > 0)
            .ToDictionary(p => p.ContextKey, StringComparer.Ordinal);
        var definitions = index.Projects.ToDictionary(p => p.Id,
            p => p.Symbols.GroupBy(s => s.DefinitionKey).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var source in index.Projects)
        {
            foreach (var dependency in source.Relationships.Dependencies)
            {
                dependency.TargetProjectId = null;
                if (dependency.TargetContextKey is null || !projects.TryGetValue(dependency.TargetContextKey, out var target))
                {
                    dependency.Resolution = DependencyResolution.MissingProject;
                    continue;
                }
                dependency.TargetProjectId = target.Id;
                dependency.Resolution = target.Status == ProjectAnalysisStatus.Succeeded
                    ? DependencyResolution.Resolved : DependencyResolution.ProjectFailed;
            }
            foreach (var target in source.Relationships.Targets.Values)
            {
                if (target.ProjectContextKey is null) continue;
                target.ProjectId = null;
                target.SymbolId = null;
                if (target.HasBindingError)
                {
                    target.Resolution = TargetResolution.Unresolved;
                    continue;
                }
                if (!projects.TryGetValue(target.ProjectContextKey, out var project))
                {
                    target.Resolution = TargetResolution.Unresolved;
                    continue;
                }
                target.ProjectId = project.Id;
                if (definitions[project.Id].TryGetValue(target.DefinitionKey, out var matches))
                {
                    target.SymbolId = matches.Length == 1 ? matches[0].Id : null;
                    target.Resolution = matches.Length == 1 ? TargetResolution.Indexed : TargetResolution.Unresolved;
                }
                else
                    target.Resolution = project.Status is ProjectAnalysisStatus.Succeeded or ProjectAnalysisStatus.CompilerErrors
                        ? TargetResolution.SourceNotIndexed : TargetResolution.Unresolved;
            }
        }
    }
}
