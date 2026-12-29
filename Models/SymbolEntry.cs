namespace RepositoryAnalyzer.Models;

public enum IndexedSymbolKind { Namespace, Type, Method }

public sealed record SymbolEntry(
    string Id,
    string DefinitionKey,
    string ProjectId,
    string Name,
    string QualifiedName,
    string Signature,
    IndexedSymbolKind Kind,
    string DetailKind,
    string? DocumentationId,
    string Namespace,
    string? ContainingType,
    string Accessibility,
    IReadOnlyList<string> DeclarationIds);
