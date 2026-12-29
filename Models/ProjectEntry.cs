namespace RepositoryAnalyzer.Models;

public enum ProjectAnalysisStatus
{
    Failed,
    CompilationUnavailable,
    UnsupportedLanguage,
    Succeeded,
    CompilerErrors
}

public sealed class ProjectEntry
{
    public required string Id { get; init; }
    public string ContextKey { get; init; } = "";
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required string Language { get; init; }
    public string? AssemblyName { get; init; }
    public string? TargetFramework { get; init; }
    public IReadOnlyList<string> PreprocessorSymbols { get; init; } = [];
    public ProjectAnalysisStatus Status { get; set; } = ProjectAnalysisStatus.Failed;
    public string? Failure { get; set; }
    public int DocumentCount { get; init; }
    public int ProjectReferenceCount { get; init; }
    public int SyntaxTreeCount { get; set; }
    public int MetadataReferenceCount { get; set; }
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public int ExcludedGeneratedTreeCount { get; set; }
    public List<SymbolEntry> Symbols { get; } = [];
    public ProjectRelationships Relationships { get; set; } = new();
}
