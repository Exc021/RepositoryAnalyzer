using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using RepositoryAnalyzer.Analysis;
using RepositoryAnalyzer.Extraction;
using RepositoryAnalyzer.Integration;
using RepositoryAnalyzer.Models;
using RepositoryAnalyzer.Storage;

namespace RepositoryAnalyzer.Tests;

internal static partial class TestSuite
{
    private static async Task DuplicateDeclarationsAsync()
    {
        const string broken = "class C { public void M(int x) {} public void M(int x) {} void Run() { M(1); } }";
        async Task<RepositoryIndex> Create(string root)
        {
            using var workspace = new AdhocWorkspace();
            GraphProject(workspace, "BrokenDuplicates", broken, root: root);
            GraphProject(workspace, "Healthy", "public class Healthy { public void Good() {} }", root: root);
            return await AnalyzeGraphAsync(workspace.CurrentSolution, root);
        }
        var index = await Create(Root);
        var other = await Create(Path.Combine(Root, "relocated"));
        var project = index.Projects.Single(p => p.Name == "BrokenDuplicates");
        var definitions = project.Symbols.Where(s => s.Name == "M").ToArray();
        Check(project.Status == ProjectAnalysisStatus.CompilerErrors && project.ErrorCount > 0 && index.HasCompletenessIssues,
            "Duplicate signatures must remain visibly erroneous");
        Check(definitions.Length == 2 && definitions.Select(s => s.Id).Distinct().Count() == 2 &&
            definitions.Select(s => s.DefinitionKey).Distinct().Count() == 1, "Invalid declarations must retain distinct IDs and ambiguous binding keys");
        Check(index.Projects.SelectMany(p => p.Symbols).Select(s => s.Id).Order().SequenceEqual(
            other.Projects.SelectMany(p => p.Symbols).Select(s => s.Id).Order()), "Error declaration identities must survive fresh sessions and relocation");
        Check(project.Relationships.Targets.Values.Where(t => t.DefinitionKey == definitions[0].DefinitionKey)
            .All(t => t.Resolution == TargetResolution.Unresolved && t.SymbolId is null), "Ambiguous definitions must never be guessed");
        using var folder = new StorageTestFolder();
        new SqliteIndexStore().Save(index, folder.Database, new SqliteWriteOptions { BatchSize = 1 });
        Check(new SqliteIndexReader().ReadMetadata(folder.Database).HasCompletenessIssues, "Stored incomplete state lost");
        var query = new RepositoryQueries(new McpOptions(index.SolutionPath, folder.Database));
        Check(Items(Json(query.SearchSymbols("Good"))).GetArrayLength() == 1, "Bad signatures blocked the healthy project snapshot");
        foreach (var definition in definitions)
            Check(Items(Json(query.GetDefinition(definition.Id)).GetProperty("declarations")).GetArrayLength() == 1,
                "Invalid definition lost its individual declaration");
        using var database = OpenDatabase(folder.Database);
        Check(Scalar<long>(database, "SELECT count(*) FROM target_candidates;") == 2 &&
            Scalar<string>(database, "PRAGMA integrity_check;") == "ok", "Ambiguous candidates collapsed or snapshot is corrupt");

        // Adding a conflicting declaration must not change unrelated valid IDs.
        var normal = new SymbolExtractor().Extract(CSharpCompilation.Create("Normal", [Parse(
            "class C { public void M(int x) {} void Run() { M(1); } }", Path.Combine(Root, "Normal.cs"))], References), "p", Root);
        var conflict = new SymbolExtractor().Extract(CSharpCompilation.Create("Normal", [Parse(broken,
            Path.Combine(Root, "Normal.cs"))], References), "p", Root);
        Check(normal.Symbols.Single(s => s.Name == "Run").Id == conflict.Symbols.Single(s => s.Name == "Run").Id,
            "Unrelated valid signature changed identity");
    }

    private static async Task PrimaryConstructorsAsync()
    {
        using var workspace = new AdhocWorkspace();
        GraphProject(workspace, "Primary", """
            class B { public B(int x) {} }
            class D(int x) : B(Helper.Value(x)) { public D() : this(1) {} public int Get() => x; }
            static class Helper { public static int Value(int n) => n; }
            record R(int X);
            record S(int Y) : R(Y);
            class Normal : B { public Normal(int x) : base(x) {} }
            """);
        var index = await AnalyzeGraphAsync(workspace.CurrentSolution);
        Check(!index.HasCompletenessIssues, GraphProblems(index));
        var project = index.Projects.Single();
        var graph = project.Relationships;
        foreach (var (from, to) in new[] { ("D", "B"), ("S", "R"), ("Normal", "B") })
        {
            var constructor = project.Symbols.Single(s => s.Kind == IndexedSymbolKind.Method && s.DetailKind == "Constructor" &&
                s.ContainingType == from && s.Signature.Contains("int", StringComparison.Ordinal));
            var calls = graph.Calls.Where(c => c.Kind == CallKind.ConstructorInitializer &&
                c.CallerTargetId is not null && graph.Targets[c.CallerTargetId].SymbolId == constructor.Id &&
                graph.Targets[c.TargetId].Name == ".ctor" && graph.Targets[c.TargetId].Signature.Contains(to + "(", StringComparison.Ordinal)).ToArray();
            Check(calls.Length == 1 && graph.Targets[calls[0].TargetId].Resolution == TargetResolution.Indexed,
                $"Expected exactly one bound {from} -> {to} constructor initializer; got " + string.Join("; ", graph.Calls.Select(c =>
                    $"{(c.CallerTargetId is null ? "null" : graph.Targets[c.CallerTargetId].Signature)} -> {graph.Targets[c.TargetId].Signature} ({c.Kind})")));
        }
        var helperCall = graph.Calls.Single(c => graph.Targets[c.TargetId].Name == "Value");
        Check(helperCall.CallerTargetId is not null && graph.Targets[helperCall.CallerTargetId].SymbolId ==
            project.Symbols.Single(s => s.ContainingType == "D" && s.DetailKind == "Constructor" && s.Signature.Contains("int")).Id,
            "Calls inside primary constructor base arguments have the wrong caller");
        using var folder = new StorageTestFolder();
        new SqliteIndexStore().Save(index, folder.Database);
        var query = new RepositoryQueries(new McpOptions(index.SolutionPath, folder.Database));
        var recordConstructor = project.Symbols.Single(s => s.ContainingType == "R" && s.DetailKind == "Constructor");
        Check(Items(Json(query.GetCallers(recordConstructor.Id))).GetArrayLength() == 1, "Primary constructor edge missing from MCP queries");
    }

    private static async Task UniqueInvocationReferencesAsync()
    {
        using var workspace = new AdhocWorkspace();
        GraphProject(workspace, "References", """
            using System;
            class C {
                public int B(int x = 0) => x;
                T G<T>(T x) => x;
                void Run() {
                    B(); this.B(); B(B()); Func<int,int> group = B;
                    C other = this; other?.B(); G(1); this.G("x"); "x".Echo(); "x".Modern();
                    V v = new V(1); var w = v + v; int n = w;
                }
            }
            static class Extensions { public static string Echo(this string s) => s; }
            static class ModernExtensions { extension(string s) { public string Modern() => s; } }
            struct V {
                public V(int n) {}
                public static V operator +(V a,V b) => a;
                public static implicit operator int(V v) => 0;
            }
            """);
        var index = await AnalyzeGraphAsync(workspace.CurrentSolution);
        Check(!index.HasCompletenessIssues, GraphProblems(index));
        var project = index.Projects.Single();
        var modern = project.Relationships.Calls.Single(c => project.Relationships.Targets[c.TargetId].Name == "Modern");
        var modernKey = project.Relationships.Targets[modern.TargetId].DefinitionKey;
        Check(project.Relationships.References.Count(r => project.Relationships.Targets[r.TargetId].DefinitionKey == modernKey) == 1,
            "C# extension-block invocation creates duplicate references");
        using var folder = new StorageTestFolder();
        new SqliteIndexStore().Save(index, folder.Database);
        var options = new McpOptions(index.SolutionPath, folder.Database);
        using var indexing = new ReindexService(options);
        var tools = new RepositoryTools(new RepositoryQueries(options), indexing);
        foreach (var call in project.Relationships.Calls.Where(c => project.Relationships.Targets[c.TargetId].Name is "G" or "Echo" or "Modern"))
            Check(Items(Body(tools.FindReferences(targetId: call.TargetId))).GetArrayLength() == 1,
                "Call targets must retain exactly one reference when selected by their MCP targetId");
        foreach (var (name, references, calls) in new[] { ("B", 6, 5), ("G", 2, 2), ("Echo", 1, 1), ("op_Addition", 1, 1), ("op_Implicit", 1, 1) })
        {
            var symbol = project.Symbols.Single(s => s.Name == name);
            Check(Items(Body(tools.FindReferences(symbol.Id))).GetArrayLength() == references,
                $"Wrong reference count for {name}; named invocations must be unique while method groups/operators remain");
            Check(Items(Body(tools.GetCallers(symbol.Id))).GetArrayLength() == calls, $"Calls for {name} lost during reference deduplication");
        }
    }

    private static async Task BindingErrorsSurviveLinkingAsync()
    {
        using var workspace = new AdhocWorkspace();
        var id = GraphProject(workspace, "BindingErrors", "class C : IMissing { MissingType M() => null; void Run() { Missing(); } }");
        var index = NewIndex();
        var project = await new CompilationAnalyzer(TextWriter.Null).AnalyzeAsync(workspace.CurrentSolution.GetProject(id)!, index);
        index.Projects.Add(project);
        var errors = project.Relationships.Targets.Values.Where(t => t.Name is "IMissing" or "MissingType").ToArray();
        Check(errors.Length >= 2 && errors.All(t => t.HasBindingError && t.Resolution == TargetResolution.Unresolved), "Compiler error symbols need explicit binding-error state");
        RelationshipLinker.Resolve(index);
        RelationshipLinker.Resolve(index);
        Check(errors.All(t => t.Resolution == TargetResolution.Unresolved && t.SymbolId is null) &&
            project.Relationships.HasUnresolvedRelationships, "Linking overwrote compiler binding failures");
        using var folder = new StorageTestFolder();
        new SqliteIndexStore().Save(index, folder.Database);
        using var database = OpenDatabase(folder.Database);
        Check(Scalar<long>(database, "SELECT count(*) FROM symbol_targets WHERE has_binding_error=1 AND resolution='Unresolved';") >= 2,
            "Stored binding failures lost their classification");
        var query = new RepositoryQueries(new McpOptions(index.SolutionPath, folder.Database));
        var type = project.Symbols.Single(s => s.Name == "C");
        var edge = Items(Json(query.GetDefinition(type.Id)).GetProperty("relationships")).EnumerateArray()
            .Single(e => e.GetProperty("target").GetProperty("name").GetString() == "IMissing");
        Check(edge.GetProperty("target").GetProperty("hasBindingError").GetBoolean() &&
            edge.GetProperty("target").GetProperty("resolution").GetString() == "Unresolved", "MCP hides inheritance binding failure");
    }

    private static Task SourceEncodingsAsync()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string source = "public class Encoded { public string Name() => \"Größe €\"; }";
        using var folder = new StorageTestFolder();
        foreach (var encoding in new[] { Encoding.GetEncoding(1252), new UTF8Encoding(false), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            var path = Path.Combine(folder.DirectoryPath, encoding.WebName + ".cs.txt");
            File.WriteAllText(path, source, encoding);
            var tree = CSharpSyntaxTree.ParseText(SourceText.From(source, encoding), path: Path.Combine(Root, "Encoded.cs"));
            var extraction = new SymbolExtractor().Extract(CSharpCompilation.Create("Encoded", [tree], References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)), "encoded", Root);
            var file = extraction.Files.Values.Single();
            Check(file.EncodingName == encoding.WebName, "Roslyn source encoding was not extracted");
            var index = StorageIndex("Encoding");
            index.Files["file"] = file with { Id = "file", Path = path };
            new SqliteIndexStore().Save(index, folder.Database);
            var query = new RepositoryQueries(new McpOptions(index.SolutionPath, folder.Database));
            var result = Json(query.ReadSource("file"));
            Check(result.GetProperty("lines")[0].GetProperty("text").GetString() == source, $"Source corrupted for {encoding.WebName}");
            // A BOM on the current file takes precedence, including after a file changes encoding.
            File.WriteAllText(path, source, Encoding.Unicode);
            Check(Json(query.ReadSource("file")).GetProperty("lines")[0].GetProperty("text").GetString() == source, "Current BOM was ignored");
        }
        return Task.CompletedTask;
    }

    private static Task SchemaMigrationAsync()
    {
        using var folder = new StorageTestFolder();
        var original = StorageIndex("OldMarker");
        var path = Path.Combine(folder.DirectoryPath, "legacy.cs.txt");
        File.WriteAllText(path, "Größe", new UTF8Encoding(false));
        original.Files["file"] = original.Files["file"] with { Path = path, EncodingName = "utf-8" };
        var store = new SqliteIndexStore();
        store.Save(original, folder.Database);
        using (var database = OpenDatabase(folder.Database))
            ExecuteSql(database, "ALTER TABLE files DROP COLUMN encoding_name; ALTER TABLE symbol_targets DROP COLUMN has_binding_error; PRAGMA user_version=1;");
        var query = new RepositoryQueries(new McpOptions(original.SolutionPath, folder.Database));
        Check(Items(Json(query.SearchSymbols("OldMarker"))).GetArrayLength() == 1 &&
            Items(Json(query.GetCallers(original.Projects.Single().Symbols.Single().Id))).GetArrayLength() == 1 &&
            Json(query.ReadSource("file")).GetProperty("lines")[0].GetProperty("text").GetString() == "Größe", "Read-only v1 compatibility broken");
        using (var database = OpenDatabase(folder.Database))
            Check(Scalar<long>(database, "PRAGMA user_version;") == 1, "Reading migrated a legacy database");
        Throws<InvalidOperationException>(() => store.Save(StorageIndex("Replacement"), folder.Database,
            new SqliteWriteOptions { Progress = p => { if (p.Table == "calls") throw new InvalidOperationException("Injected migration rollback"); } }));
        CheckOldSnapshot(folder.Database, original);
        using (var database = OpenDatabase(folder.Database))
            Check(Scalar<long>(database, "PRAGMA user_version;") == 1 &&
                Scalar<long>(database, "SELECT count(*) FROM pragma_table_info('files') WHERE name='encoding_name';") == 0,
                "Failed replacement committed a partial schema migration");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllText(path, "Größe", Encoding.GetEncoding(1252));
        Check(Throws<InvalidDataException>(() => query.ReadSource("file")).Message.Contains("Reindex", StringComparison.Ordinal),
            "Legacy decoding failures should request reindexing instead of returning damaged text");
        store.Save(original, folder.Database);
        using (var database = OpenDatabase(folder.Database))
            Check(Scalar<long>(database, "PRAGMA user_version;") == 2 &&
                Scalar<string>(database, "SELECT encoding_name FROM files WHERE id='file';") == "utf-8", "Successful snapshot did not migrate to schema v2");
        return Task.CompletedTask;
    }

    private static async Task ProjectCodePageAsync()
    {
        var path = Path.Combine(Root, "tests", "Fixtures", "Encoding", "Encoding.slnx");
        using var loader = new SolutionLoader(Console.Out);
        var index = ForSolution(await AnalyzeGraphAsync(await loader.LoadAsync(path)), path);
        index.WorkspaceIssues.AddRange(loader.Issues);
        Check(!index.HasCompletenessIssues && index.Files.Count == 1, GraphProblems(index));
        var file = index.Files.Values.Single();
        Check(file.EncodingName == "windows-1252", "MSBuild CodePage was not preserved");
        using var folder = new StorageTestFolder();
        new SqliteIndexStore().Save(index, folder.Database);
        var options = new McpOptions(path, folder.Database);
        using var indexing = new ReindexService(options);
        var source = Body(new RepositoryTools(new RepositoryQueries(options), indexing).ReadSource(file.Id));
        Check(source.GetProperty("lines").EnumerateArray().Any(l => l.GetProperty("text").GetString()!.Contains("Größe €", StringComparison.Ordinal)),
            "MCP corrupted the real SDK CodePage=1252 source");
    }
}
