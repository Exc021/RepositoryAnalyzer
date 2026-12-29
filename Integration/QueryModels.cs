namespace RepositoryAnalyzer.Integration;

public sealed record SnapshotInfo(string Id, DateTimeOffset CreatedAtUtc, bool HasCompletenessIssues, string Freshness = "not_checked");
public sealed record QueryPage<T>(SnapshotInfo Snapshot, IReadOnlyList<T> Items, int Offset, int Limit, bool HasMore);
public sealed record SourceLocation(string Id, string FileId, string Path, int SpanStart, int SpanLength,
    int StartLine, int StartColumn, int EndLine, int EndColumn);
public sealed record TargetInfo(string Id, string Name, string Signature, string SymbolKind, string? ProjectId,
    string? SymbolId, string Resolution, string? AssemblyIdentity, string? Reason,
    IReadOnlyList<string> CandidateTargetIds, bool HasMoreCandidates, bool HasBindingError = false);
public sealed record RelationshipInfo(string Id, string Kind, TargetInfo? Source, TargetInfo Target,
    SourceLocation Location, string? Dispatch = null, bool? IsImplicit = null);
