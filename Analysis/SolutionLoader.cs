using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Analysis;

public sealed class SolutionLoader : IDisposable
{
    private readonly MSBuildWorkspace workspace;
    private readonly IDisposable registration;
    private readonly ConcurrentQueue<WorkspaceIssue> issues = new();

    public SolutionLoader(TextWriter output)
    {
        workspace = MSBuildWorkspace.Create();
        registration = workspace.RegisterWorkspaceFailedHandler(e =>
        {
            var issue = new WorkspaceIssue(e.Diagnostic.Kind.ToString(), e.Diagnostic.Message);
            issues.Enqueue(issue);
            output.WriteLine($"[Workspace/{issue.Kind}] {issue.Message}");
        });
    }

    public IReadOnlyList<WorkspaceIssue> Issues => issues.ToArray();

    public Task<Solution> LoadAsync(string solutionPath, CancellationToken cancellationToken = default) =>
        workspace.OpenSolutionAsync(solutionPath, cancellationToken: cancellationToken);

    public void Dispose()
    {
        registration.Dispose();
        workspace.Dispose();
    }
}
