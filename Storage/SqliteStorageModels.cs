using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Storage;

public sealed record SqliteWriteOptions
{
    public const int DefaultBatchSize = 500;
    public const int MaximumBatchSize = 10_000;
    public int BatchSize { get; init; } = DefaultBatchSize;
    // Called synchronously after each batch, before the enclosing transaction commits.
    // Exceptions or cancellation from a callback roll back the entire snapshot.
    public Action<SqliteWriteProgress>? Progress { get; init; }
}

public sealed record SqliteWriteProgress(string Table, int RowsInBatch, long TotalRows, int TotalBatches);
public sealed record SqliteWriteResult(string DatabasePath, long RowsWritten, int BatchesWritten, TimeSpan Elapsed, long PeakWorkingSetBytes);
public sealed record StoredIndexMetadata(string SolutionPath, string SourceRoot, DateTimeOffset CreatedAtUtc,
    TimeSpan AnalysisElapsed, long PeakWorkingSetBytes, bool HasCompletenessIssues);
public sealed record StoredSymbol(string Id, string ProjectId, string Name, string QualifiedName, string Signature,
    IndexedSymbolKind Kind, string Namespace, string? DocumentationId);
