namespace RepositoryAnalyzer.Analysis;

public sealed record AnalysisRunResult(int ExitCode, bool SnapshotCommitted, DateTimeOffset? SnapshotCreatedAtUtc,
    bool HasCompletenessIssues, string? Error = null);
public sealed record IndexingProgress(string Phase, int CompletedProjects = 0, int TotalProjects = 0, long RowsWritten = 0);
