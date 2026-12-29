using Microsoft.CodeAnalysis;
using RepositoryAnalyzer.Analysis;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Extraction;

internal static class ProjectDependencyExtractor
{
    public static IEnumerable<ProjectDependencyEntry> Extract(Project project, ProjectEntry entry, string root)
    {
        foreach (var reference in project.ProjectReferences)
        {
            var target = project.Solution.GetProject(reference.ProjectId);
            var context = target is null ? null : IndexIdentity.ContextKey(target, root);
            var aliases = reference.Aliases.Order(StringComparer.Ordinal).ToArray();
            yield return new ProjectDependencyEntry
            {
                Id = IndexIdentity.Create("dependency", entry.Id, context, string.Join(";", aliases), reference.EmbedInteropTypes.ToString()),
                SourceProjectId = entry.Id, TargetContextKey = context,
                TargetName = target?.Name,
                TargetPath = target?.FilePath is { } path ? IndexIdentity.RelativePath(root, path) : null,
                Aliases = aliases, EmbedInteropTypes = reference.EmbedInteropTypes,
                Resolution = target is null ? DependencyResolution.MissingProject : DependencyResolution.Pending
            };
        }
    }
}
