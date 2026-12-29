namespace RepositoryAnalyzer.Models;

public enum TargetResolution { PendingProject, Indexed, SourceNotIndexed, External, Unresolved, RuntimeBound }
public enum DependencyResolution { Pending, Resolved, MissingProject, ProjectFailed }
public enum CallKind { Invocation, Construction, ConstructorInitializer, Operator, Conversion, DynamicInvocation, FunctionPointer }
public enum CallDispatch { Static, Virtual, Delegate, Runtime }
public enum InheritanceKind { BaseType, Interface, Overrides, Implements }

public sealed class ProjectRelationships
{
    public List<ProjectDependencyEntry> Dependencies { get; } = [];
    public Dictionary<string, SymbolTarget> Targets { get; } = new(StringComparer.Ordinal);
    public List<SymbolReferenceEntry> References { get; } = [];
    public List<CallEntry> Calls { get; } = [];
    public List<InheritanceEntry> Inheritance { get; } = [];

    public bool HasUnresolvedRelationships =>
        Dependencies.Any(d => d.Resolution != DependencyResolution.Resolved) ||
        Targets.Values.Any(t => t.Resolution is TargetResolution.Unresolved or TargetResolution.PendingProject);
}

// Targets also describe source members not covered by the definition index (fields,
// properties, locals, synthesized constructors, lambdas, generated definitions).
// A target is scoped to the consuming project and keeps its constructed signature.
public sealed class SymbolTarget
{
    public required string Id { get; init; }
    public required string DefinitionKey { get; init; }
    public required string Name { get; init; }
    public required string Signature { get; init; }
    public required string SymbolKind { get; init; }
    public string? DocumentationId { get; init; }
    public string? AssemblyIdentity { get; init; }
    public string? ProjectContextKey { get; init; }
    public string? ProjectId { get; set; }
    public string? SymbolId { get; set; }
    public TargetResolution Resolution { get; set; }
    public bool HasBindingError { get; init; }
    public string? Reason { get; init; }
    public IReadOnlyList<string> CandidateTargetIds { get; init; } = [];
}

public sealed class ProjectDependencyEntry
{
    public required string Id { get; init; }
    public required string SourceProjectId { get; init; }
    public string? TargetContextKey { get; init; }
    public string? TargetProjectId { get; set; }
    public string? TargetName { get; init; }
    public string? TargetPath { get; init; }
    public IReadOnlyList<string> Aliases { get; init; } = [];
    public bool EmbedInteropTypes { get; init; }
    public DependencyResolution Resolution { get; set; }
}

// Physical UTF-16 spans, shared across project/target contexts like declarations.
public sealed record ReferenceSite(string Id, string FileId, int SpanStart, int SpanLength,
    int StartLine, int StartColumn, int EndLine, int EndColumn);

public sealed record SymbolReferenceEntry(string Id, string ProjectId, string? SourceTargetId, string TargetId, string SiteId);
public sealed record CallEntry(string Id, string ProjectId, string? CallerTargetId, string TargetId,
    string SiteId, CallKind Kind, CallDispatch Dispatch, bool IsImplicit);
public sealed record InheritanceEntry(string Id, string ProjectId, string SourceTargetId, string TargetId,
    string SiteId, InheritanceKind Kind);
