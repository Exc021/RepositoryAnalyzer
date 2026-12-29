using Microsoft.CodeAnalysis;
using RepositoryAnalyzer.Analysis;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Extraction;

internal static class SymbolIdentity
{
    public static readonly SymbolDisplayFormat SignatureFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeParameters |
            SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeExplicitInterface,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName |
            SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public static ISymbol Definition(ISymbol symbol)
    {
        if (symbol is IAliasSymbol alias) symbol = alias.Target;
        if (symbol is IMethodSymbol method)
        {
            method = method.ReducedFrom ?? method;
            symbol = method.PartialDefinitionPart ?? method;
        }
        return symbol.OriginalDefinition;
    }

    public static string Key(ISymbol symbol, string root)
    {
        symbol = Definition(symbol);
        // Roslyn also returns documentation IDs for local/anonymous functions, but
        // these omit lexical scope (two lambdas can both be "M:Type.").
        var lexical = symbol.GetDocumentationCommentId() is null ||
            symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction } ||
            symbol.Kind is SymbolKind.Local or SymbolKind.Parameter or SymbolKind.TypeParameter or SymbolKind.RangeVariable or SymbolKind.Label;
        var locations = symbol.DeclaringSyntaxReferences.Select(r =>
                IndexIdentity.Create(IndexIdentity.RelativePath(root, r.SyntaxTree.FilePath),
                    r.Span.Start.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .Concat(symbol.Locations.Where(l => l.IsInSource && l.SourceTree is not null).Select(l =>
                IndexIdentity.Create(IndexIdentity.RelativePath(root, l.SourceTree!.FilePath),
                    l.SourceSpan.Start.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        var fallback = lexical ? IndexIdentity.Create(symbol.ContainingSymbol?.GetDocumentationCommentId() ??
            symbol.ContainingSymbol?.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
            string.Join(";", locations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))) : "";
        return IndexIdentity.Create("definition", symbol.Kind.ToString(),
            symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
            FileScope(symbol, root), fallback);
    }

    public static string Id(ISymbol symbol, IndexedSymbolKind kind, string projectId, string root)
    {
        symbol = Definition(symbol);
        // Preserve the definition IDs introduced in Phase 2.1/2.2.
        return IndexIdentity.Create("symbol", projectId, kind.ToString(),
            symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat), FileScope(symbol, root));
    }

    private static string FileScope(ISymbol symbol, string root)
    {
        for (var type = symbol as INamedTypeSymbol ?? symbol.ContainingType; type is not null; type = type.ContainingType)
            if (type.IsFileLocal)
                return string.Join(";", type.DeclaringSyntaxReferences.Select(r =>
                    IndexIdentity.RelativePath(root, r.SyntaxTree.FilePath)).Order(StringComparer.Ordinal));
        return "";
    }
}
