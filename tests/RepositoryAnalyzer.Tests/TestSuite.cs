using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using RepositoryAnalyzer.Analysis;
using RepositoryAnalyzer.Extraction;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Tests;

// Small executable test harness: no additional test framework or network restore required.
internal static partial class TestSuite
{
    private static readonly string Root = FindRoot();
    private static readonly string Fixture = Path.Combine(Root, "tests", "Fixtures", "Fixture.slnx");
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p)).ToArray();

    public static async Task<int> RunAsync(string[] args)
    {
        var tests = new List<(string Name, Func<Task> Run)>
        {
            ("Overloads, nested/interface/generic types and full declaration spans", SymbolsAsync),
            ("Partial type and partial method declaration merging", PartialsAsync),
            ("Stable identities across fresh Roslyn sessions and relocated roots", StableIdentitiesAsync),
            ("Target contexts share declarations but preserve semantic signatures", TargetContextsAsync),
            ("Generated code and external symbols are excluded", GeneratedCodeAsync),
            ("File-local types and overloads have distinct identities", FileLocalAsync),
            ("Compiler diagnostics, output limits and project failure isolation", DiagnosticsAsync),
            ("Workspace failures mark the index incomplete", WorkspaceHealthAsync),
            ("Cancellation is propagated", CancellationAsync),
            ("Project dependencies, cross-project symbol links and overload calls", CrossProjectGraphAsync),
            ("Generic/extension calls, constructors and user operators", CallGraphAsync),
            ("Virtual overrides, interfaces and explicit implementations", InheritanceGraphAsync),
            ("Field/property/parameter references and physical source sites", ReferenceGraphAsync),
            ("Local functions and lambdas retain their actual caller scope", NestedCallsAsync),
            ("Ambiguous/unresolved and runtime-bound calls remain distinguishable", UnresolvedGraphAsync),
            ("Generated definitions are distinct from external symbols", GeneratedGraphAsync),
            ("Graph identities survive new sessions and relocation", StableGraphAsync),
            ("Project-reference aliases retain their resolved target", ProjectAliasesAsync),
            ("Missing/failed dependency projects remain visible", DependencyFailuresAsync),
            ("SQLite persists the repository graph and ordered metadata", SqliteRoundTripAsync),
            ("SQLite FTS5 search, Unicode, project filters and snapshot replacement", SqliteSearchAsync),
            ("SQLite bounds batches and preserves parameter values", SqliteBatchesAsync),
            ("SQLite rolls back failed replacement including FTS5", SqliteRollbackAsync),
            ("SQLite cancellation preserves the committed snapshot", SqliteCancellationAsync),
            ("SQLite rejects foreign databases and unsupported schemas", SqliteOwnershipAsync),
            ("SQLite WAL readers retain a consistent prior snapshot", SqliteReadersAsync),
            ("SQLite preserves incomplete diagnostics and ambiguous candidates", SqliteIncompleteAsync),
            ("SQLite CLI options and input-file protection", SqliteOptionsAsync),
            ("Repository tools query definitions, references, calls and dependencies", RepositoryToolsAsync),
            ("Repository tools preserve partial declarations and reject stale pagination", RepositorySnapshotsAsync),
            ("Repository tools follow lexical caller targets", RepositoryScopesAsync),
            ("Source tool is catalog-only, bounded and explicitly current", RepositorySourceAsync),
            ("Repository tools validate selectors, errors and response budgets", RepositoryValidationAsync),
            ("Repository status preserves diagnostics and missing-index state", RepositoryStatusAsync),
            ("MCP configuration requires fixed solution and database paths", McpConfigurationAsync),
            ("Duplicate invalid signatures retain distinct definitions and a usable snapshot", DuplicateDeclarationsAsync),
            ("Primary constructor class/record base calls retain constructor caller scope", PrimaryConstructorsAsync),
            ("MCP references count named calls once and retain method groups/operators", UniqueInvocationReferencesAsync),
            ("Compiler binding errors survive relinking, SQLite and MCP", BindingErrorsSurviveLinkingAsync),
            ("Source encoding survives extraction/storage and honors current BOMs", SourceEncodingsAsync),
            ("Schema v1 reads remain compatible and v2 migration is atomic", SchemaMigrationAsync),
            ("Checkouts below bin/obj folders are indexed; nested bin/obj stays excluded", BuildFolderRootAsync),
            ("Callee and inheritance queries search indexes instead of scanning edges", EdgeQueryPlansAsync),
            ("notnull/unmanaged constraints are not unresolved references", ConstraintKeywordsAsync),
            ("Attribute usages reference the attribute type", AttributeReferencesAsync),
            ("Inherited base members implement interfaces of derived types", InheritedImplementationsAsync),
            ("Empty optional tool arguments behave like omitted ones", EmptyArgumentsAsync),
            ("Query-syntax operators belong to the containing member", QuerySyntaxCallersAsync),
            ("Dynamic arguments are runtime-bound, not unresolved", DynamicArgumentsAsync)
        };
        if (args.Contains("--integration", StringComparer.Ordinal))
        {
            tests.Add(("MSBuildWorkspace loads actual net8.0/net10.0 multi-target fixture", IntegrationAsync));
            tests.Add(("MSBuild project references bind to the matching multi-target context", GraphIntegrationAsync));
            tests.Add(("MCP stdio handshake and all read tools interoperate with official client", McpProtocolAsync));
            tests.Add(("Reindex worker commits a new snapshot while old queries remain available", ReindexHappyAsync));
            tests.Add(("Reindex worker distinguishes committed compiler issues from failure", ReindexIssuesAsync));
            tests.Add(("Failed reindex retains the prior snapshot", ReindexFailureAsync));
            tests.Add(("SDK CodePage=1252 sources reach MCP without damaged text", ProjectCodePageAsync));
        }
        var failed = 0;
        foreach (var test in tests)
        {
            try
            {
                await test.Run();
                Console.WriteLine($"PASS {test.Name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"FAIL {test.Name}: {ex}");
            }
        }
        Console.WriteLine($"Tests: {tests.Count}, passed: {tests.Count - failed}, failed: {failed}");
        return failed == 0 ? 0 : 1;
    }

    private static async Task SymbolsAsync()
    {
        using var workspace = new AdhocWorkspace();
        var index = NewIndex();
        var project = await AnalyzeFixtureAsync(workspace, index);
        Check(project.Status == ProjectAnalysisStatus.Succeeded, project.Failure ?? "Fixture compiler errors");
        Check(project.Symbols.Count(s => s.Kind == IndexedSymbolKind.Namespace) == 2, "Demo and Demo.Core namespaces expected");
        Check(project.Symbols.Count(s => s.Kind == IndexedSymbolKind.Type) == 3, "Interface, generic class and nested class expected");
        Check(project.Symbols.Count(s => s.Kind == IndexedSymbolKind.Method) == 6, "Six explicit methods, no accessors/synthesized constructors expected");
        var overloads = project.Symbols.Where(s => s.ContainingType == "Demo.Core.Service<T>" && s.Name == "Run").ToArray();
        Check(overloads.Length == 2 && overloads.Select(s => s.Id).Distinct().Count() == 2, "Overloads collapsed");
        Check(overloads.Any(s => s.DocumentationId == "M:Demo.Core.Service`1.Run(System.Int32)"), "Parameter signature missing in documentation ID");
        Check(project.Symbols.Any(s => s.QualifiedName == "Demo.Core.Service<T>.Nested" && s.ContainingType == "Demo.Core.Service<T>"), "Nested containing type missing");
        Check(project.Symbols.Any(s => s.Name == "IContract" && s.DetailKind == "Interface"), "Interface missing");
        var type = project.Symbols.Single(s => s.Name == "Service");
        var declaration = type.DeclarationIds.Select(id => index.Declarations[id])
            .Single(d => index.Files[d.FileId].Path.EndsWith("/Service.cs", StringComparison.Ordinal));
        var text = File.ReadAllText(Path.Combine(Root, index.Files[declaration.FileId].Path));
        var snippet = text.Substring(declaration.SpanStart, declaration.SpanLength);
        Check(snippet.StartsWith("public partial class", StringComparison.Ordinal) && snippet.Contains("public class Nested"), "Full declaration span expected");
        Check(declaration.EndLine > declaration.StartLine && declaration.StartColumn == 1, "One-based full source positions expected");
        var namespaceDeclaration = project.Symbols.Single(s => s.QualifiedName == "Demo.Core").DeclarationIds
            .Select(id => index.Declarations[id]).First(d => index.Files[d.FileId].Path.EndsWith("/Service.cs", StringComparison.Ordinal));
        Check(text.Substring(namespaceDeclaration.SpanStart, namespaceDeclaration.SpanLength)
            .StartsWith("namespace Demo.Core;", StringComparison.Ordinal), "Namespace must use full declaration syntax");
        Check(project.Symbols.All(s => s.Kind == IndexedSymbolKind.Namespace || s.Accessibility == "Public"), "Visibility missing");
        var output = new StringWriter();
        AnalysisSummary.WriteProject(project, output);
        Check(output.ToString().Contains("Type symbols: 3") && output.ToString().Contains("Method symbols: 6"), "Summary counts incorrect");
    }

    private static async Task PartialsAsync()
    {
        using var workspace = new AdhocWorkspace();
        var index = NewIndex();
        var project = await AnalyzeFixtureAsync(workspace, index);
        Check(project.Symbols.Single(s => s.Name == "Service").DeclarationIds.Count == 2, "Partial type needs both declaration sites");
        Check(project.Symbols.Single(s => s.Name == "Hook").DeclarationIds.Count == 2, "Partial method needs definition and implementation");
        Check(project.Symbols.Select(s => s.Id).Distinct().Count() == project.Symbols.Count, "Duplicate symbol identities");
        Check(project.Symbols.SelectMany(s => s.DeclarationIds).Distinct().Count() == index.Declarations.Count, "Orphan source declarations retained");
    }

    private static async Task StableIdentitiesAsync()
    {
        using var first = new AdhocWorkspace();
        using var second = new AdhocWorkspace();
        var indexA = NewIndex();
        var indexB = NewIndex(Path.Combine(Root, "relocated"));
        var a = await AnalyzeFixtureAsync(first, indexA);
        var b = await AnalyzeFixtureAsync(second, indexB);
        Check(a.Id == b.Id, "Project ID depends on Roslyn GUID or checkout root");
        Check(a.Symbols.Select(s => s.Id).Order().SequenceEqual(b.Symbols.Select(s => s.Id).Order()), "Symbol identities unstable");
        Check(indexA.Declarations.Keys.Order().SequenceEqual(indexB.Declarations.Keys.Order()), "Declaration identities unstable");
    }

    private static async Task TargetContextsAsync()
    {
        using var workspace = new AdhocWorkspace();
        var index = NewIndex();
        var first = await AnalyzeFixtureAsync(workspace, index, "NET8_0");
        var count = index.Declarations.Count;
        var files = index.Files.Count;
        var oldDeclarations = index.Declarations.Keys.ToHashSet();
        var second = await AnalyzeFixtureAsync(workspace, index, "NET10_0");
        Check(first.Id != second.Id, "Targets need distinct project identities");
        Check(first.Symbols.Select(s => s.Id).Intersect(second.Symbols.Select(s => s.Id)).Count() == 0, "Semantic symbols must be target-scoped");
        Check(index.Files.Count == files && index.Declarations.Count == count,
            $"Identical source declarations duplicated across targets: files {files}->{index.Files.Count}, declarations {count}->{index.Declarations.Count}. " +
            string.Join("; ", index.Declarations.Values.Where(d => !oldDeclarations.Contains(d.Id))
                .Select(d => $"{index.Files[d.FileId].Path}:{d.SpanStart}+{d.SpanLength}")));
        var a = first.Symbols.Single(s => s.Name == "TargetValue");
        var b = second.Symbols.Single(s => s.Name == "TargetValue");
        Check(a.DeclarationIds.SequenceEqual(b.DeclarationIds), "Same method declaration should be shared");
        Check(a.Signature.StartsWith("int ", StringComparison.Ordinal) && b.Signature.StartsWith("long ", StringComparison.Ordinal), "Target-specific return bindings lost");
    }

    private static Task GeneratedCodeAsync()
    {
        var paths = new[] { "User.cs", "Excluded.g.cs", "Header.cs", "obj/AssemblyInfo.cs", "Generator.cs" };
        var sources = new[]
        {
            "public class User { public string Text() => \"<auto-generated/>\"; }",
            "public class GeneratedByName { }",
            "// <auto-generated/>\npublic class GeneratedByHeader { }",
            "public class GeneratedByBuild { }",
            "public class GeneratedByGenerator { }"
        };
        var trees = paths.Select((p, i) => Parse(sources[i], Path.Combine(Root, p))).ToArray();
        var compilation = CSharpCompilation.Create("GeneratedTest", trees, References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var extraction = new SymbolExtractor().Extract(compilation, "test", Root, trees.Take(4).ToHashSet());
        Check(extraction.ExcludedGeneratedTreeCount == 4, "Generated trees must be counted and excluded");
        Check(extraction.Symbols.Count == 2 && extraction.Symbols.Any(s => s.Name == "User"), "Only user type and explicit method expected; no external framework symbols");
        return Task.CompletedTask;
    }

    private static Task FileLocalAsync()
    {
        var trees = new[] { "A.cs", "B.cs" }.Select(p => Parse(
            "file class Local { public void Run(int x) { } public void Run(string x) { } }", Path.Combine(Root, p)));
        var compilation = CSharpCompilation.Create("FileLocal", trees, References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var extraction = new SymbolExtractor().Extract(compilation, "test", Root);
        Check(extraction.Symbols.Count == 6 && extraction.Symbols.Select(s => s.Id).Distinct().Count() == 6, "File-local scope collisions");
        return Task.CompletedTask;
    }

    private static async Task DiagnosticsAsync()
    {
        using var workspace = new AdhocWorkspace();
        var warnings = string.Join("\n", Enumerable.Range(0, 7).Select(i => $"#warning Warning{i}"));
        var errors = string.Join("\n", Enumerable.Range(0, 12).Select(i => $"public class Broken{i} : MissingType{i} {{ }}"));
        var project = AddProject(workspace, Root, "Errors", "", [("Errors.cs", warnings + "\n" + errors)]);
        var index = NewIndex();
        var output = new StringWriter();
        var analyzer = new CompilationAnalyzer(output);
        var entry = await analyzer.AnalyzeAsync(project, index);
        index.Projects.Add(entry);
        Check(entry.Status == ProjectAnalysisStatus.CompilerErrors && entry.ErrorCount >= 12 && entry.WarningCount == 7, "Unresolved types must mark compilation incomplete");
        Check(output.ToString().Split("[ERROR]").Length - 1 == 10 && output.ToString().Split("[WARNING]").Length - 1 == 5, "Diagnostic detail limits changed");
        var noPath = workspace.AddProject("NoPath", LanguageNames.CSharp).WithMetadataReferences(References);
        var document = noPath.AddDocument("NoPath.cs", "public class NoPath { }", filePath: Path.Combine(Root, "invalid\0.cs"));
        var failure = await analyzer.AnalyzeAsync(document.Project, index);
        index.Projects.Add(failure);
        Check(failure.Status == ProjectAnalysisStatus.Failed && failure.Failure is not null, "Extraction failure must be visible");
        var healthy = await analyzer.AnalyzeAsync(AddProject(workspace, Root, "Healthy", "", [("Healthy.cs", "public class Healthy { }")]), index);
        index.Projects.Add(healthy);
        Check(healthy.Status == ProjectAnalysisStatus.Succeeded && healthy.Symbols.Any(s => s.Name == "Healthy"), "One project failure blocked subsequent project");
        Check(index.HasCompletenessIssues, "Index must not appear complete");
    }

    private static Task WorkspaceHealthAsync()
    {
        var index = NewIndex();
        Check(index.HasCompletenessIssues, "An empty solution must not appear complete");
        index.Projects.Add(new ProjectEntry
        {
            Id = "healthy", Name = "Healthy", Path = "Healthy.csproj", Language = LanguageNames.CSharp,
            Status = ProjectAnalysisStatus.Succeeded
        });
        Check(!index.HasCompletenessIssues, "Healthy project must not be reported incomplete");
        index.WorkspaceIssues.Add(new WorkspaceIssue("Failure", "Unresolved metadata reference"));
        Check(index.HasCompletenessIssues, "Workspace failure ignored");
        var output = new StringWriter();
        AnalysisSummary.Write(index, output);
        Check(output.ToString().Contains("INCOMPLETE") && output.ToString().Contains("Workspace failures: 1"), "Workspace health missing in summary");
        return Task.CompletedTask;
    }

    private static Task CancellationAsync()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            new SymbolExtractor().Extract(CSharpCompilation.Create("Cancelled", [Parse("class C { }", Path.Combine(Root, "C.cs"))]),
                "test", Root, cancellationToken: cancellation.Token);
            throw new Exception("Cancellation was swallowed");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        return Task.CompletedTask;
    }

    private static async Task IntegrationAsync()
    {
        // Restore this local, package-free fixture before running --integration.
        using var loader = new SolutionLoader(Console.Out);
        var solution = await loader.LoadAsync(Fixture);
        var index = NewIndex();
        foreach (var project in solution.Projects)
            index.Projects.Add(await new CompilationAnalyzer(Console.Out).AnalyzeAsync(project, index));
        index.WorkspaceIssues.AddRange(loader.Issues);
        Check(index.Projects.Count == 2 && !index.HasCompletenessIssues, "Actual MSBuild multi-target load incomplete");
        Check(index.Projects.Select(p => p.TargetFramework).Distinct().Count() == 2 && index.Projects.All(p => p.TargetFramework is not null), "Target framework metadata missing");
        Check(index.Projects.Select(p => p.Id).Distinct().Count() == 2, "Actual target identities collided");
        Check(index.Files.Count == 2, "Only two user source files expected, shared across targets");
        Check(index.Projects.All(p => p.Symbols.Count(s => s.Kind == IndexedSymbolKind.Method) == 6), "Integration method counts incorrect");
        var methods = index.Projects.Select(p => p.Symbols.Single(s => s.Name == "TargetValue")).ToArray();
        Check(methods[0].Signature != methods[1].Signature && methods[0].DeclarationIds.SequenceEqual(methods[1].DeclarationIds), "Actual target bindings not preserved on shared declaration");
        Check(index.Projects.All(p => p.ExcludedGeneratedTreeCount >= 4), "SDK-generated code exclusion missing");
    }

    private static async Task<ProjectEntry> AnalyzeFixtureAsync(AdhocWorkspace workspace, RepositoryIndex index, string define = "NET10_0")
    {
        var documents = new[] { "Service.cs", "Service.Partial.cs", "Excluded.g.cs" }
            .Select(name => ($"tests/Fixtures/MultiTarget/{name}", File.ReadAllText(Path.Combine(Root, "tests", "Fixtures", "MultiTarget", name)))).ToArray();
        var project = AddProject(workspace, index.SourceRoot, "MultiTarget", define, documents);
        var entry = await new CompilationAnalyzer(TextWriter.Null).AnalyzeAsync(project, index);
        index.Projects.Add(entry);
        return entry;
    }

    private static Project AddProject(AdhocWorkspace workspace, string root, string name, string define, (string Path, string Source)[] documents)
    {
        var project = workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(), name,
            name, LanguageNames.CSharp, filePath: Path.Combine(root, name + ".csproj"),
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: define.Length == 0 ? [] : [define]),
            metadataReferences: References));
        foreach (var document in documents)
            project = project.AddDocument(Path.GetFileName(document.Path), SourceText.From(document.Source, Encoding.UTF8),
                filePath: Path.Combine(root, document.Path)).Project;
        return project;
    }

    private static SyntaxTree Parse(string text, string path) =>
        CSharpSyntaxTree.ParseText(SourceText.From(text, Encoding.UTF8), new CSharpParseOptions(LanguageVersion.Preview), path);

    private static RepositoryIndex NewIndex(string? root = null) => new() { SolutionPath = Fixture, SourceRoot = root ?? Root };

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "RepositoryAnalyzer.csproj"))) return directory.FullName;
        throw new DirectoryNotFoundException("RepositoryAnalyzer.csproj not found above test executable");
    }
}
