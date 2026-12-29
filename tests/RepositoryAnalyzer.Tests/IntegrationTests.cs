using System.Text.Json;
using Microsoft.CodeAnalysis;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using RepositoryAnalyzer.Integration;
using RepositoryAnalyzer.Models;
using RepositoryAnalyzer.Storage;

namespace RepositoryAnalyzer.Tests;

internal static partial class TestSuite
{
    private static async Task RepositoryToolsAsync()
    {
        using var folder = new StorageTestFolder();
        var index = await QueryIndexAsync();
        new SqliteIndexStore().Save(index, folder.Database);
        var options = new McpOptions(index.SolutionPath, folder.Database);
        var query = new RepositoryQueries(options);
        using var indexing = new ReindexService(options);
        var tools = new RepositoryTools(query, indexing);
        var catalog = Body(tools.GetIndexStatus(projectLimit: 1)).GetProperty("snapshot").GetProperty("projects");
        Check(catalog.GetProperty("hasMore").GetBoolean() && Items(catalog).GetArrayLength() == 1, "Project catalog is not paged");
        var search = Body(tools.SearchSymbols("name:Ping", limit: 1));
        Check(search.GetProperty("hasMore").GetBoolean() && Items(search).GetArrayLength() == 1, "Search not bounded/paged");
        var symbol = index.Projects.Single(p => p.Name == "Library").Symbols.First(s => s.Name == "Ping");
        var definition = Body(tools.GetDefinition(symbol.Id));
        Check(definition.GetProperty("symbol").GetProperty("projectName").GetString() == "Library" &&
            Items(definition.GetProperty("declarations")).GetArrayLength() == 1, "Definition context/declarations lost");
        Check(Items(Body(tools.GetCallers(symbol.Id))).GetArrayLength() == 1, "Overload caller filtering incorrect");
        Check(Items(Body(tools.FindReferences(symbol.Id))).GetArrayLength() >= 2, "Cross-project usages missing");
        var run = index.Projects.Single(p => p.Name == "Consumer").Symbols.Single(s => s.Name == "Run");
        var calls = Items(Body(tools.GetCallees(run.Id)));
        Check(calls.GetArrayLength() >= 5 && calls.EnumerateArray().Any(c => c.GetProperty("target").GetProperty("resolution").GetString() == "External"), "Outgoing/external calls missing");
        var dependencies = Items(Body(tools.GetDependencies()));
        Check(dependencies.GetArrayLength() == 1 && dependencies[0].GetProperty("dependency").GetProperty("resolution").GetString() == "Resolved", "Dependency query failed");
        Check(Items(Body(tools.GetDependencies(index.Projects.Single(p => p.Name == "Library").Id, "incoming"))).GetArrayLength() == 1, "Incoming dependencies missing");
        var consumerType = index.Projects.Single(p => p.Name == "Consumer").Symbols.Single(s => s.Name == "Consumer" && s.Kind == IndexedSymbolKind.Type);
        Check(Items(Body(tools.GetDefinition(consumerType.Id)).GetProperty("relationships")).GetArrayLength() >= 2, "Inheritance not exposed");
    }

    private static async Task RepositorySnapshotsAsync()
    {
        using var folder = new StorageTestFolder();
        using var workspace = new AdhocWorkspace();
        var index = NewIndex();
        var project = await AnalyzeFixtureAsync(workspace, index);
        var store = new SqliteIndexStore();
        store.Save(index, folder.Database);
        var query = new RepositoryQueries(new McpOptions(index.SolutionPath, folder.Database));
        var id = project.Symbols.Single(s => s.Name == "Service").Id;
        var first = Json(query.GetDefinition(id, limit: 1));
        var snapshot = first.GetProperty("snapshot").GetProperty("id").GetString()!;
        var second = Json(query.GetDefinition(id, limit: 1, offset: 1, snapshot: snapshot));
        Check(first.GetProperty("declarations").GetProperty("hasMore").GetBoolean() &&
            Items(first.GetProperty("declarations"))[0].GetProperty("id").GetString() != Items(second.GetProperty("declarations"))[0].GetProperty("id").GetString(), "Partial locations/pagination collapsed");
        var replacement = ForSolution(StorageIndex("Replacement"), index.SolutionPath);
        store.Save(replacement, folder.Database);
        Throws<InvalidOperationException>(() => query.SearchSymbols("Replacement", snapshot: snapshot));
        Check(Items(Json(query.SearchSymbols("Replacement"))).GetArrayLength() == 1, "Reader cached old snapshot");
    }

    private static async Task RepositoryScopesAsync()
    {
        using var folder = new StorageTestFolder();
        using var workspace = new AdhocWorkspace();
        GraphProject(workspace, "Scopes", "using System; class Scopes { static void Sink() {} void Run() { void Local() { Sink(); } Action a=()=>Sink(); Local(); a(); } }");
        var index = await AnalyzeGraphAsync(workspace.CurrentSolution);
        new SqliteIndexStore().Save(index, folder.Database);
        var query = new RepositoryQueries(new McpOptions(index.SolutionPath, folder.Database));
        var sink = index.Projects.Single().Symbols.Single(s => s.Name == "Sink");
        var incoming = Items(Json(query.GetCallers(sink.Id)));
        Check(incoming.GetArrayLength() == 2, "Nested caller sites lost");
        var local = incoming.EnumerateArray().Select(c => c.GetProperty("source")).Single(c => c.GetProperty("name").GetString() == "Local");
        Check(Items(Json(query.GetCallees(targetId: local.GetProperty("id").GetString()))).GetArrayLength() == 1, "Non-indexed local target cannot be traversed");
    }

    private static Task RepositorySourceAsync()
    {
        using var folder = new StorageTestFolder();
        var index = StorageIndex("Source");
        var path = Path.Combine(folder.DirectoryPath, "linked.cs");
        File.WriteAllText(path, "first\nsecond\nthird");
        index.Files["file"] = new SourceFileEntry("file", path, "old-checksum");
        new SqliteIndexStore().Save(index, folder.Database);
        var query = new RepositoryQueries(new McpOptions(index.SolutionPath, folder.Database));
        var source = Json(query.ReadSource("file", startLine: 2, lineCount: 1));
        Check(source.GetProperty("lines")[0].GetProperty("text").GetString() == "second" &&
            source.GetProperty("sourceVersion").GetString() == "current_file_not_verified_against_index", "Source line/version semantics incorrect");
        File.WriteAllText(path, "changed");
        Check(Json(query.ReadSource("file")).GetProperty("lines")[0].GetProperty("text").GetString() == "changed", "Source tool returned cached snapshot text");
        Throws<KeyNotFoundException>(() => query.ReadSource(path));
        Throws<ArgumentOutOfRangeException>(() => query.ReadSource("file", lineCount: 201));
        File.WriteAllText(path, new string('漢', 10_000));
        var bounded = Json(query.ReadSource("file"));
        Check(bounded.GetProperty("truncated").GetBoolean() && bounded.GetProperty("lines")[0].GetProperty("text").GetString()!.Length == 8000, "Source character cap ignored");
        using var indexing = new ReindexService(new McpOptions(index.SolutionPath, folder.Database));
        Check(new RepositoryTools(query, indexing).ReadSource("file").IsError != true, "Bounded Unicode source exceeds response budget");
        return Task.CompletedTask;
    }

    private static Task RepositoryValidationAsync()
    {
        using var folder = new StorageTestFolder();
        var index = StorageIndex("Validation");
        new SqliteIndexStore().Save(index, folder.Database);
        var options = new McpOptions(index.SolutionPath, folder.Database);
        var query = new RepositoryQueries(options);
        using var indexing = new ReindexService(options);
        var tools = new RepositoryTools(query, indexing);
        Check(tools.SearchSymbols("\"").IsError == true && tools.GetDefinition("missing").IsError == true, "Errors masquerade as successes");
        Check(tools.GetCallers().IsError == true && tools.GetCallers("x", "y").IsError == true && tools.SearchSymbols("Validation", limit: 101).IsError == true, "Selector/limit validation failed");
        Check(tools.GetDependencies(direction: "invalid").IsError == true && tools.GetIndexStatus("unknown-job").IsError == true, "Invalid direction/job accepted");
        var wrong = new RepositoryQueries(new McpOptions(Path.Combine(Root, "Another.slnx"), folder.Database));
        Check(new RepositoryTools(wrong, indexing).SearchSymbols("Validation").IsError == true, "Wrong-solution database exposed");
        index.Projects[0].Symbols[0] = index.Projects[0].Symbols[0] with { Signature = new string('x', 70_000) };
        new SqliteIndexStore().Save(index, folder.Database);
        Check(tools.GetDefinition(index.Projects[0].Symbols[0].Id).IsError == true, "Oversize reply sent to model");
        return Task.CompletedTask;
    }

    private static Task RepositoryStatusAsync()
    {
        using var folder = new StorageTestFolder();
        var index = StorageIndex("Status");
        index.WorkspaceIssues.Add(new WorkspaceIssue("Failure", "Known diagnostic"));
        var options = new McpOptions(index.SolutionPath, folder.Database);
        using var indexing = new ReindexService(options);
        var tools = new RepositoryTools(new RepositoryQueries(options), indexing);
        Check(!Body(tools.GetIndexStatus()).GetProperty("snapshot").GetProperty("available").GetBoolean(), "Missing index not reported");
        new SqliteIndexStore().Save(index, folder.Database);
        var status = Body(tools.GetIndexStatus()).GetProperty("snapshot");
        Check(status.GetProperty("snapshot").GetProperty("hasCompletenessIssues").GetBoolean() &&
            status.GetProperty("workspaceFailures").GetInt64() == 1 && Items(status.GetProperty("projects")).GetArrayLength() == 1, "Status hides diagnostics/project catalog");
        return Task.CompletedTask;
    }

    private static Task McpConfigurationAsync()
    {
        using var folder = new StorageTestFolder();
        var parsed = McpOptions.Parse(["--solution", Fixture, "--database", folder.Database]);
        Check(parsed.SolutionPath == Fixture && parsed.BatchSize == 500, "Server configuration invalid");
        Throws<ArgumentException>(() => McpOptions.Parse(["--solution", Fixture]));
        Throws<ArgumentException>(() => McpOptions.Parse(["--solution", Fixture, "--database", Fixture]));
        Throws<ArgumentException>(() => McpOptions.Parse(["--solution", Fixture, "--database", folder.Database, "--command", "anything"]));
        Throws<FileNotFoundException>(() => McpOptions.Parse(["--solution", Path.Combine(folder.DirectoryPath, "missing.slnx"), "--database", folder.Database]));
        return Task.CompletedTask;
    }

    private static async Task McpProtocolAsync()
    {
        using var folder = new StorageTestFolder();
        var path = Path.Combine(Root, "tests", "Fixtures", "Graph", "Graph.slnx");
        using var loader = new Analysis.SolutionLoader(TextWriter.Null);
        var index = ForSolution(await AnalyzeGraphAsync(await loader.LoadAsync(path)), path);
        new SqliteIndexStore().Save(index, folder.Database);
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "repository-test", Command = "dotnet",
            Arguments = [typeof(SqliteIndexStore).Assembly.Location, "serve", "--solution", path, "--database", folder.Database],
            ShutdownTimeout = TimeSpan.FromSeconds(15)
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        var expected = new[] { "search_symbols", "get_definition", "find_references", "get_callers", "get_callees", "get_dependencies", "read_source", "reindex_repository", "get_index_status" };
        Check(tools.Select(t => t.Name).Order().SequenceEqual(expected.Order()), "MCP must expose exactly nine tools");
        async Task<JsonElement> Call(string name, Dictionary<string, object?>? args = null) =>
            Body(await client.CallToolAsync(name, args, cancellationToken: timeout.Token));
        var search = await Call("search_symbols", new() { ["query"] = "name:Echo" });
        var id = Items(search)[0].GetProperty("id").GetString()!;
        var definition = await Call("get_definition", new() { ["symbolId"] = id });
        var fileId = Items(definition.GetProperty("declarations"))[0].GetProperty("fileId").GetString()!;
        await Call("find_references", new() { ["symbolId"] = id });
        await Call("get_callers", new() { ["symbolId"] = id });
        await Call("get_callees", new() { ["symbolId"] = id });
        await Call("get_dependencies");
        await Call("read_source", new() { ["fileId"] = fileId, ["lineCount"] = 3 });
        await Call("get_index_status");
        Check((await client.CallToolAsync("get_definition", new Dictionary<string, object?> { ["symbolId"] = "missing" }, cancellationToken: timeout.Token)).IsError == true, "MCP tool errors not surfaced");
        var job = await Call("reindex_repository");
        Check(job.GetProperty("id").GetString() is { Length: > 0 }, "MCP reindex did not return a job ID");
        while (true)
        {
            var status = await Call("get_index_status", new() { ["jobId"] = job.GetProperty("id").GetString() });
            var state = status.GetProperty("job").GetProperty("status").GetString();
            if (state != "running") { Check(state == "completed", status.ToString()); break; }
            await Task.Delay(150, timeout.Token);
        }
    }

    private static async Task ReindexHappyAsync()
    {
        using var folder = new StorageTestFolder();
        var original = ForSolution(StorageIndex("OldSnapshot"), Fixture);
        new SqliteIndexStore().Save(original, folder.Database);
        var options = new McpOptions(Fixture, folder.Database, 2);
        using var indexing = new ReindexService(options);
        using var competitor = new ReindexService(options);
        var started = indexing.Start();
        Check(indexing.Start().Id == started.Id, "Duplicate start did not reuse active job");
        Throws<InvalidOperationException>(() => competitor.Start());
        Check(Items(Json(new RepositoryQueries(options).SearchSymbols("OldSnapshot"))).GetArrayLength() == 1, "Old snapshot unavailable during reindex");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await indexing.WaitForCompletionAsync(timeout.Token);
        Check(indexing.Current is { Status: "completed", ExitCode: 0, SnapshotCreatedAtUtc: not null, TotalProjects: 2 }, indexing.Current?.ToString() ?? "No job result");
        Check(new SqliteIndexReader().SearchSymbols(folder.Database, "OldSnapshot").Count == 0, "New snapshot not published");
        using var lease = new FileStream(folder.Database + ".reindex.lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private static async Task ReindexIssuesAsync()
    {
        using var folder = new StorageTestFolder();
        var path = Path.Combine(Root, "tests", "Fixtures", "Broken", "Broken.slnx");
        using var indexing = new ReindexService(new McpOptions(path, folder.Database));
        indexing.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await indexing.WaitForCompletionAsync(timeout.Token);
        Check(indexing.Current is { Status: "completed_with_issues", ExitCode: 1, SnapshotCreatedAtUtc: not null }, indexing.Current?.ToString() ?? "No job result");
        Check(new SqliteIndexReader().ReadMetadata(folder.Database).HasCompletenessIssues, "Committed diagnostics hidden");
    }

    private static async Task ReindexFailureAsync()
    {
        using var folder = new StorageTestFolder();
        var path = Path.Combine(folder.DirectoryPath, "invalid.slnx");
        File.WriteAllText(path, "<invalid>");
        var original = ForSolution(StorageIndex("OldSnapshot"), path);
        new SqliteIndexStore().Save(original, folder.Database);
        using var indexing = new ReindexService(new McpOptions(path, folder.Database));
        indexing.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await indexing.WaitForCompletionAsync(timeout.Token);
        Check(indexing.Current is { Status: "failed", SnapshotCreatedAtUtc: null, Error.Length: > 0 }, "Failure not distinguished from committed issues");
        Check(new SqliteIndexReader().ReadMetadata(folder.Database).CreatedAtUtc == original.CreatedAtUtc, "Failure replaced previous metadata");
        Check(new SqliteIndexReader().SearchSymbols(folder.Database, "OldSnapshot").Count == 1, "Failure removed previous index");

        var oldWrite = ForSolution(StorageIndex("OldSnapshot"), Fixture);
        new SqliteIndexStore().Save(oldWrite, folder.OtherDatabase);
        using (var database = OpenDatabase(folder.OtherDatabase)) ExecuteSql(database, """
            CREATE TRIGGER reject_snapshot BEFORE INSERT ON repository_metadata
            BEGIN SELECT RAISE(ABORT,'Intentional write failure after FTS rebuild'); END;
            """);
        using var failedWrite = new ReindexService(new McpOptions(Fixture, folder.OtherDatabase));
        failedWrite.Start();
        using var writeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await failedWrite.WaitForCompletionAsync(writeTimeout.Token);
        Check(failedWrite.Current is { Status: "failed", ExitCode: 1, SnapshotCreatedAtUtc: null }, "Storage failure mistaken for a committed incomplete snapshot");
        Check(new SqliteIndexReader().ReadMetadata(folder.OtherDatabase).CreatedAtUtc == oldWrite.CreatedAtUtc &&
            new SqliteIndexReader().SearchSymbols(folder.OtherDatabase, "OldSnapshot").Count == 1, "Failed worker storage replaced the prior snapshot");
    }

    private static async Task<RepositoryIndex> QueryIndexAsync()
    {
        using var workspace = new AdhocWorkspace();
        var library = GraphProject(workspace, "Library", LibrarySource);
        GraphProject(workspace, "Consumer", ConsumerSource, [library]);
        return await AnalyzeGraphAsync(workspace.CurrentSolution);
    }

    private static RepositoryIndex ForSolution(RepositoryIndex source, string solution)
    {
        var result = new RepositoryIndex { SolutionPath = solution, SourceRoot = source.SourceRoot };
        result.Projects.AddRange(source.Projects);
        foreach (var row in source.Files) result.Files.Add(row.Key, row.Value);
        foreach (var row in source.Declarations) result.Declarations.Add(row.Key, row.Value);
        foreach (var row in source.ReferenceSites) result.ReferenceSites.Add(row.Key, row.Value);
        result.WorkspaceIssues.AddRange(source.WorkspaceIssues);
        return result;
    }
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static JsonElement Body(CallToolResult result)
    {
        Check(result.IsError != true, string.Join("; ", result.Content.OfType<TextContentBlock>().Select(t => t.Text)));
        return JsonDocument.Parse(result.Content.OfType<TextContentBlock>().Single().Text).RootElement.Clone();
    }
    private static JsonElement Items(JsonElement result) => result.GetProperty("items");
}
