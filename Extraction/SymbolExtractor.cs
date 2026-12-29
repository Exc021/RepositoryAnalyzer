using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RepositoryAnalyzer.Analysis;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Extraction;

public sealed class SymbolExtraction
{
    public List<SymbolEntry> Symbols { get; } = [];
    public Dictionary<string, SourceFileEntry> Files { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, DeclarationEntry> Declarations { get; } = new(StringComparer.Ordinal);
    public int ExcludedGeneratedTreeCount { get; internal set; }
    internal Dictionary<SyntaxTree, SourceFileEntry> FilesByTree { get; } = [];
    internal Dictionary<ISymbol, SymbolEntry> Definitions { get; } = new(SymbolEqualityComparer.Default);
    internal HashSet<string> AmbiguousDefinitionKeys { get; } = new(StringComparer.Ordinal);
}

public sealed class SymbolExtractor
{
    public SymbolExtraction Extract(Compilation compilation, string projectId, string sourceRoot,
        ISet<SyntaxTree>? regularDocumentTrees = null, CancellationToken cancellationToken = default)
    {
        var result = new SymbolExtraction();
        var filesByTree = result.FilesByTree;
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((regularDocumentTrees is not null && !regularDocumentTrees.Contains(tree)) ||
                IsGenerated(tree, sourceRoot, cancellationToken))
            {
                result.ExcludedGeneratedTreeCount++;
                continue;
            }
            if (string.IsNullOrEmpty(tree.FilePath))
                throw new InvalidOperationException("Cannot index a source document without a stable file path.");

            var path = IndexIdentity.RelativePath(sourceRoot, tree.FilePath);
            var text = tree.GetText(cancellationToken);
            var checksum = Convert.ToHexString(text.GetChecksum().AsSpan());
            var encoding = text.Encoding?.WebName;
            var fileId = IndexIdentity.Create("file", path, checksum, encoding);
            var file = new SourceFileEntry(fileId, path, checksum, encoding);
            filesByTree.Add(tree, file);
            result.Files.TryAdd(fileId, file);
        }

        // Walk only the source assembly, never imported framework/package namespaces.
        VisitNamespace(compilation.Assembly.GlobalNamespace);
        // Invalid source may declare the same signature more than once. Keep every
        // declaration without changing identities of valid, unambiguous definitions.
        var collisions = result.Symbols.GroupBy(s => s.Id).Where(g => g.Count() > 1).ToArray();
        var replacements = new Dictionary<SymbolEntry, SymbolEntry>(ReferenceEqualityComparer.Instance);
        foreach (var group in collisions)
        {
            foreach (var old in group)
            {
                result.AmbiguousDefinitionKeys.Add(old.DefinitionKey);
                var replacement = old with { Id = IndexIdentity.Create("ambiguous-symbol", old.Id,
                    string.Join(";", old.DeclarationIds)) };
                replacements.Add(old, replacement);
            }
        }
        if (replacements.Count > 0)
        {
            for (var i = 0; i < result.Symbols.Count; i++)
                if (replacements.TryGetValue(result.Symbols[i], out var replacement)) result.Symbols[i] = replacement;
            foreach (var pair in result.Definitions.ToArray())
                if (replacements.TryGetValue(pair.Value, out var replacement)) result.Definitions[pair.Key] = replacement;
        }
        return result;

        bool VisitNamespace(INamespaceSymbol ns)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hasSource = false;
            foreach (var child in ns.GetNamespaceMembers())
                hasSource |= VisitNamespace(child);
            foreach (var type in ns.GetTypeMembers())
                hasSource |= VisitType(type);
            // Global namespace references point at whole compilation units, not declarations.
            var declarations = ns.IsGlobalNamespace ? [] : Declarations(ns.DeclaringSyntaxReferences);
            hasSource |= declarations.Count > 0;
            if (!ns.IsGlobalNamespace && hasSource)
                Add(ns, IndexedSymbolKind.Namespace, "Namespace", declarations);
            return hasSource;
        }

        bool VisitType(INamedTypeSymbol type)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var declarations = Declarations(type.DeclaringSyntaxReferences);
            if (type.IsImplicitlyDeclared || declarations.Count == 0)
                return false;
            Add(type, IndexedSymbolKind.Type, type.IsRecord ? $"Record{type.TypeKind}" : type.TypeKind.ToString(), declarations);
            foreach (var nested in type.GetTypeMembers())
                VisitType(nested);
            foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (method.IsImplicitlyDeclared || method.PartialDefinitionPart is not null ||
                    method.MethodKind is not (MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation or
                        MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor or
                        MethodKind.UserDefinedOperator or MethodKind.Conversion))
                    continue;
                var references = method.DeclaringSyntaxReferences.AsEnumerable();
                if (method.PartialImplementationPart is { } implementation)
                    references = references.Concat(implementation.DeclaringSyntaxReferences);
                var methodDeclarations = Declarations(references);
                if (methodDeclarations.Count > 0)
                    Add(method, IndexedSymbolKind.Method, method.MethodKind.ToString(), methodDeclarations);
            }
            return true;
        }

        List<string> Declarations(IEnumerable<SyntaxReference> references)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var reference in references)
            {
                if (!filesByTree.TryGetValue(reference.SyntaxTree, out var file))
                    continue;
                // Namespace syntax references may translate from a name node to its declaration.
                var span = reference.GetSyntax(cancellationToken).Span;
                var positions = reference.SyntaxTree.GetLineSpan(span, cancellationToken);
                var id = IndexIdentity.Create("declaration", file.Id, span.Start.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    span.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
                result.Declarations.TryAdd(id, new DeclarationEntry(id, file.Id, span.Start, span.Length,
                    positions.StartLinePosition.Line + 1, positions.StartLinePosition.Character + 1,
                    positions.EndLinePosition.Line + 1, positions.EndLinePosition.Character + 1));
                ids.Add(id);
            }
            return ids.Order(StringComparer.Ordinal).ToList();
        }

        void Add(ISymbol symbol, IndexedSymbolKind kind, string detailKind, List<string> declarations)
        {
            var documentationId = symbol.GetDocumentationCommentId();
            var qualifiedName = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
            var id = SymbolIdentity.Id(symbol, kind, projectId, sourceRoot);
            var entry = new SymbolEntry(id, SymbolIdentity.Key(symbol, sourceRoot), projectId, symbol.Name, qualifiedName,
                symbol.ToDisplayString(SymbolIdentity.SignatureFormat), kind, detailKind,
                documentationId, symbol.ContainingNamespace is { IsGlobalNamespace: false } containingNamespace
                    ? containingNamespace.ToDisplayString() : "",
                symbol.ContainingType?.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
                symbol.DeclaredAccessibility.ToString(), declarations);
            result.Symbols.Add(entry);
            result.Definitions.Add(SymbolIdentity.Definition(symbol), entry);
        }
    }

    private static bool IsGenerated(SyntaxTree tree, string sourceRoot, CancellationToken cancellationToken)
    {
        // Only folders below the source root count: a checkout under "bin" or "obj" is not generated code.
        var path = tree.FilePath.Length == 0 ? "" : IndexIdentity.RelativePath(sourceRoot, tree.FilePath);
        var name = Path.GetFileName(path);
        if (path.Split('/').Any(s => s.Equals("obj", StringComparison.OrdinalIgnoreCase) || s.Equals("bin", StringComparison.OrdinalIgnoreCase)) ||
            name.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase))
            return true;

        // Inspect leading comments; a string literal containing the marker isn't generated code.
        return tree.GetRoot(cancellationToken).GetLeadingTrivia().Any(t =>
            (t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia)) &&
            t.ToString().Contains("<auto-generated", StringComparison.OrdinalIgnoreCase));
    }
}
