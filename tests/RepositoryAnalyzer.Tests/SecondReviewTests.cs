using Microsoft.CodeAnalysis;
using RepositoryAnalyzer.Integration;
using RepositoryAnalyzer.Models;
using RepositoryAnalyzer.Storage;

namespace RepositoryAnalyzer.Tests;

internal static partial class TestSuite
{
    private static async Task<RepositoryIndex> SingleSourceAsync(string source, string? root = null)
    {
        using var workspace = new AdhocWorkspace();
        GraphProject(workspace, "Single", source, root: root);
        var index = await AnalyzeGraphAsync(workspace.CurrentSolution, root);
        Check(index.Projects.Single().ErrorCount == 0, "Test source must compile: " + GraphProblems(index));
        return index;
    }

    private static async Task BuildFolderRootAsync()
    {
        foreach (var folder in new[] { "bin", "obj" })
        {
            var root = Path.Combine(Root, folder, "checkout");
            var index = await SingleSourceAsync("class Kept { void Run() { } }", root);
            Check(index.Projects.Single().Symbols.Count == 2, $"Checkout below {folder} was treated as generated code");
            using var workspace = new AdhocWorkspace();
            var project = AddProject(workspace, root, "Nested", "", [($"{folder}/Built.cs", "class Built { }")]);
            var nested = await new Analysis.CompilationAnalyzer(TextWriter.Null).AnalyzeAsync(project, NewIndex(root));
            Check(nested.Symbols.Count == 0 && nested.ExcludedGeneratedTreeCount == 1, $"{folder} below the root must stay excluded");
        }
    }

    private static async Task EdgeQueryPlansAsync()
    {
        var index = await SingleSourceAsync("""
            interface I { void Do(); }
            class C : I { public void Do() { Leaf(); } void Leaf() { } int field = Make(); static int Make() => 1; }
            """);
        using var folder = new StorageTestFolder();
        new SqliteIndexStore().Save(index, folder.Database);
        var query = new RepositoryQueries(new McpOptions(index.SolutionPath, folder.Database));
        string Id(string name, string? type = null) => index.Projects.Single().Symbols.Single(s => s.Name == name && s.ContainingType == type).Id;
        Check(Items(Json(query.GetCallees(Id("Do", "C")))).GetArrayLength() == 1, "Callee result changed");
        Check(Items(Json(query.GetCallers(Id("Make", "C")))).GetArrayLength() == 1, "Field initializer caller lost");
        Check(Items(Json(query.GetDefinition(Id("I"))).GetProperty("relationships")).GetArrayLength() == 1 &&
            Items(Json(query.GetDefinition(Id("Do", "C"))).GetProperty("relationships")).GetArrayLength() == 1,
            "Inheritance must be visible from both ends");

        using var database = OpenDatabase(folder.Database, readOnly: true);
        foreach (var sql in new[]
        {
            RepositoryQueries.EdgeSql("calls", "caller_target_id", RepositoryQueries.CallFilter(outgoing: true)),
            RepositoryQueries.EdgeSql("calls", "caller_target_id", RepositoryQueries.CallFilter(outgoing: false)),
            RepositoryQueries.EdgeSql("inheritance", "source_target_id", RepositoryQueries.InheritanceFilter)
        })
        {
            using var command = database.CreateCommand();
            command.CommandText = "EXPLAIN QUERY PLAN " + sql;
            foreach (var name in new[] { "$symbol", "$target", "$id", "$limit", "$offset" })
                if (sql.Contains(name, StringComparison.Ordinal)) command.Parameters.AddWithValue(name, 1);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                Check(!reader.GetString(3).StartsWith("SCAN", StringComparison.Ordinal), $"Full scan: {reader.GetString(3)} in {sql}");
        }
    }

    private static async Task ConstraintKeywordsAsync()
    {
        var index = await SingleSourceAsync("class A<T> where T : notnull { } class B<T> where T : unmanaged { }");
        Check(!index.HasCompletenessIssues, GraphProblems(index));
    }

    private static async Task AttributeReferencesAsync()
    {
        var index = await SingleSourceAsync("""
            namespace N { class MarkAttribute : System.Attribute { } }
            [N.Mark] class X { [N.MarkAttribute] void M() { } }
            """);
        var project = index.Projects.Single();
        var graph = project.Relationships;
        var type = project.Symbols.Single(s => s.Name == "MarkAttribute" && s.Kind == IndexedSymbolKind.Type);
        Check(graph.References.Count(r => graph.Targets[r.TargetId].SymbolId == type.Id) == 2, "Both attribute usages expected on the type");
    }

    private static async Task InheritedImplementationsAsync()
    {
        const string contracts = """
            public interface IWork { void Do(); void Default() { } }
            public class Base { public void Do() { } }
            public class Declares : IWork { public void Do() { } }
            """;
        const string consumers = "public class Derived : Base, IWork { } public class Repeats : Declares, IWork { }";
        void Verify(RepositoryIndex index)
        {
            Check(!index.HasCompletenessIssues, GraphProblems(index));
            var edges = index.Projects.SelectMany(p => p.Relationships.Inheritance.Where(e => e.Kind == InheritanceKind.Implements)
                .Select(e => (Source: p.Relationships.Targets[e.SourceTargetId], Target: p.Relationships.Targets[e.TargetId]))).ToArray();
            Check(edges.Length == 2 && edges.All(e => e.Target.Signature.Contains("IWork.Do") && e.Target.SymbolId is not null),
                "Exactly one implementation per declaring class expected: " + string.Join("; ", edges.Select(e => e.Source.Signature + " -> " + e.Target.Signature)));
            Check(edges.Any(e => e.Source.Signature.Contains("Base.Do") && e.Source.SymbolId is not null), "Inherited base implementation missing");
        }
        Verify(await SingleSourceAsync(contracts + consumers));
        using var workspace = new AdhocWorkspace();
        var library = GraphProject(workspace, "Contracts", contracts);
        GraphProject(workspace, "Implementing", consumers, [library]);
        Verify(await AnalyzeGraphAsync(workspace.CurrentSolution));
    }

    private static async Task EmptyArgumentsAsync()
    {
        using var folder = new StorageTestFolder();
        var index = await QueryIndexAsync();
        new SqliteIndexStore().Save(index, folder.Database);
        var options = new McpOptions(index.SolutionPath, folder.Database);
        using var indexing = new ReindexService(options);
        var tools = new RepositoryTools(new RepositoryQueries(options), indexing);
        var id = index.Projects.Single(p => p.Name == "Library").Symbols.First(s => s.Name == "Ping").Id;
        var expected = Body(tools.FindReferences(id));
        var actual = Body(tools.FindReferences(id, targetId: "", projectId: "", snapshot: ""));
        Check(Items(expected).GetArrayLength() > 0 && actual.GetRawText() == expected.GetRawText(), "Empty optional reference arguments changed the result");
        var target = Items(expected)[0].GetProperty("target").GetProperty("id").GetString();
        Check(Items(Body(tools.GetCallers(symbolId: "", targetId: target))).GetArrayLength() > 0, "Empty symbolId blocked targetId");
        Check(Items(Body(tools.SearchSymbols("Ping", projectId: " "))).GetArrayLength() > 0 &&
            Items(Body(tools.GetDependencies(projectId: ""))).GetArrayLength() == 1, "Empty project filter hides results");
        Body(tools.GetIndexStatus(jobId: ""));
        Check(tools.GetCallers("", "").IsError == true && tools.GetDefinition("").IsError == true, "Required selectors must still be validated");
    }

    private static async Task QuerySyntaxCallersAsync()
    {
        var index = await SingleSourceAsync("""
            using System.Linq;
            class X
            {
                static int F(int i) => i;
                object Query(int[] a) => from i in a where i > 1 orderby i select F(i);
            }
            """);
        var graph = index.Projects.Single().Relationships;
        string? Caller(string callee) => graph.Calls.Where(c => graph.Targets[c.TargetId].Name == callee)
            .Select(c => c.CallerTargetId is null ? null : graph.Targets[c.CallerTargetId].Name).Single();
        Check(Caller("Where") == "Query" && Caller("OrderBy") == "Query" && Caller("Select") == "Query", "Query operator attributed to a clause lambda");
        Check(Caller("F") != "Query", "Calls inside a clause must keep their lambda caller");
    }

    private static async Task DynamicArgumentsAsync()
    {
        var index = await SingleSourceAsync("class X { void M(dynamic d) { N(d); this.N(d); } void N(int a) { } void N(string s) { } }");
        Check(!index.HasCompletenessIssues, GraphProblems(index));
        var targets = index.Projects.Single().Relationships.Targets.Values;
        Check(targets.Any(t => t.Resolution == TargetResolution.RuntimeBound && t.Name == "N" && t.CandidateTargetIds.Count == 2), "Late-bound overload candidates lost");
    }
}
