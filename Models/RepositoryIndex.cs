namespace RepositoryAnalyzer.Models;

public sealed class RepositoryIndex
{
    public required string SolutionPath { get; init; }
    public required string SourceRoot { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public List<ProjectEntry> Projects { get; } = [];
    public List<WorkspaceIssue> WorkspaceIssues { get; } = [];
    public Dictionary<string, SourceFileEntry> Files { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, DeclarationEntry> Declarations { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ReferenceSite> ReferenceSites { get; } = new(StringComparer.Ordinal);
    public TimeSpan Elapsed { get; set; }
    public long PeakWorkingSetBytes { get; set; }

    public bool HasCompletenessIssues => Projects.Count == 0 || WorkspaceIssues.Any(i => i.Kind == "Failure") ||
        Projects.Any(p => p.Status != ProjectAnalysisStatus.Succeeded || p.Relationships.HasUnresolvedRelationships);
}

public sealed record WorkspaceIssue(string Kind, string Message);

// Only paths/checksums are retained, never source text or Roslyn objects.
public sealed record SourceFileEntry(string Id, string Path, string ContentChecksum, string? EncodingName = null);

public sealed record DeclarationEntry(
    string Id, string FileId, int SpanStart, int SpanLength,
    int StartLine, int StartColumn, int EndLine, int EndColumn);
