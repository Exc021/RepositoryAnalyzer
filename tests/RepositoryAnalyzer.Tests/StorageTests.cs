using Microsoft.CodeAnalysis;
using Microsoft.Data.Sqlite;
using RepositoryAnalyzer.Models;
using RepositoryAnalyzer.Storage;

namespace RepositoryAnalyzer.Tests;

internal static partial class TestSuite
{
    private static async Task SqliteRoundTripAsync()
    {
        using var folder = new StorageTestFolder();
        using var workspace = new AdhocWorkspace();
        var library = GraphProject(workspace, "Library", LibrarySource);
        var consumer = GraphProject(workspace, "Consumer", ConsumerSource, [library]);
        var solution = workspace.CurrentSolution.WithProjectReferences(consumer,
            [new ProjectReference(library, ["global", "lib"])]);
        var index = await AnalyzeGraphAsync(solution);
        index.Elapsed = TimeSpan.FromTicks(123456789);
        index.PeakWorkingSetBytes = 9_000_000_000;
        index.WorkspaceIssues.Add(new WorkspaceIssue("Warning", "Quoted 'text'; Größe\nsecond line"));
        index.Projects.Add(new ProjectEntry
        {
            Id = "failed", ContextKey = "failed-context", Name = "Failed", Path = "Failed.csproj", Language = "C#",
            Status = ProjectAnalysisStatus.Failed, Failure = "Load 'failed'\nGröße", PreprocessorSymbols = ["FIRST", "SECOND"]
        });
        var progress = new List<SqliteWriteProgress>();
        var saved = new SqliteIndexStore().Save(index, folder.Database, new SqliteWriteOptions { BatchSize = 3, Progress = progress.Add });
        Check(saved.RowsWritten > 0 && saved.BatchesWritten == progress.Count && progress.All(p => p.RowsInBatch is >= 1 and <= 3), "Write metrics/batch boundaries incorrect");
        var metadata = new SqliteIndexReader().ReadMetadata(folder.Database);
        Check(metadata == new StoredIndexMetadata(index.SolutionPath, index.SourceRoot, index.CreatedAtUtc, index.Elapsed,
            index.PeakWorkingSetBytes, index.HasCompletenessIssues), "Metadata did not survive reopen");
        using var database = OpenDatabase(folder.Database);
        var expected = new Dictionary<string, long>
        {
            ["repository_metadata"] = 1, ["projects"] = index.Projects.Count,
            ["project_defines"] = index.Projects.Sum(p => p.PreprocessorSymbols.Count), ["files"] = index.Files.Count,
            ["declarations"] = index.Declarations.Count, ["symbols"] = index.Projects.Sum(p => p.Symbols.Count),
            ["symbol_declarations"] = index.Projects.Sum(p => p.Symbols.Sum(s => s.DeclarationIds.Count)),
            ["reference_sites"] = index.ReferenceSites.Count,
            ["project_dependencies"] = index.Projects.Sum(p => p.Relationships.Dependencies.Count),
            ["dependency_aliases"] = 2, ["symbol_targets"] = index.Projects.Sum(p => p.Relationships.Targets.Count),
            ["target_candidates"] = 0, ["symbol_references"] = index.Projects.Sum(p => p.Relationships.References.Count),
            ["calls"] = index.Projects.Sum(p => p.Relationships.Calls.Count),
            ["inheritance"] = index.Projects.Sum(p => p.Relationships.Inheritance.Count), ["workspace_issues"] = 1
        };
        foreach (var table in expected)
            Check(Scalar<long>(database, $"SELECT count(*) FROM {table.Key};") == table.Value, $"Rows lost in {table.Key}");
        Check(saved.RowsWritten == expected.Values.Sum(), "Write result counts differ from stored rows");
        Check(Scalar<string>(database, "SELECT group_concat(value,',') FROM (SELECT value FROM dependency_aliases ORDER BY ordinal);") == "global,lib", "Alias order lost");
        Check(Scalar<string>(database, "SELECT group_concat(value,',') FROM (SELECT value FROM project_defines WHERE project_id='failed' ORDER BY ordinal);") == "FIRST,SECOND", "Defines/order lost");
        Check(Scalar<string>(database, "SELECT failure FROM projects WHERE id='failed';") == "Load 'failed'\nGröße", "Failure/null fields lost");
        Check(Scalar<long>(database, "SELECT count(*) FROM projects WHERE id='failed' AND assembly_name IS NULL AND target_framework IS NULL;") == 1, "Null metadata became empty strings");
        Check(Scalar<string>(database, "SELECT message FROM workspace_issues;") == index.WorkspaceIssues.Single().Message, "Workspace diagnostic text changed");
        Check(Scalar<long>(database, """
            SELECT count(*) FROM calls c JOIN symbol_targets t ON t.id=c.target_id
            JOIN symbols s ON s.id=t.symbol_id JOIN projects p ON p.id=s.project_id
            WHERE t.name='Ping' AND p.name='Library' AND s.project_id<>c.project_id;
            """) == 2, "Cross-project overload links not preserved");
        var symbol = index.Projects.Single(p => p.Name == "Consumer").Symbols.Single(s => s.Name == "Run");
        using (var command = database.CreateCommand())
        {
            command.CommandText = "SELECT d.span_start,d.span_length,d.start_line,d.end_line,s.definition_key,s.accessibility FROM symbols s JOIN symbol_declarations sd ON sd.symbol_id=s.id JOIN declarations d ON d.id=sd.declaration_id WHERE s.id=$id;";
            command.Parameters.AddWithValue("$id", symbol.Id);
            using var reader = command.ExecuteReader();
            Check(reader.Read(), "Source declaration missing");
            var declaration = index.Declarations[symbol.DeclarationIds.Single()];
            Check(reader.GetInt32(0) == declaration.SpanStart && reader.GetInt32(1) == declaration.SpanLength &&
                reader.GetInt32(2) == declaration.StartLine && reader.GetInt32(3) == declaration.EndLine &&
                reader.GetString(4) == symbol.DefinitionKey && reader.GetString(5) == symbol.Accessibility, "Definition/location fields changed");
        }
        Check(Scalar<string>(database, "PRAGMA integrity_check;") == "ok", "Database integrity failure");
        using var foreignKeys = database.CreateCommand();
        foreignKeys.CommandText = "PRAGMA foreign_key_check;";
        using var violations = foreignKeys.ExecuteReader();
        Check(!violations.Read(), "Dangling foreign keys");
    }

    private static Task SqliteSearchAsync()
    {
        using var folder = new StorageTestFolder();
        var index = StorageIndex("OldMarker", 2);
        var store = new SqliteIndexStore();
        var reader = new SqliteIndexReader();
        store.Save(index, folder.Database);
        Check(reader.SearchSymbols(folder.Database, "OldMark*").Count == 2, "FTS5 prefix search missing");
        Check(reader.SearchSymbols(folder.Database, "OldMarker", projectId: "not-a-project").Count == 0, "Project filter ignored");
        Check(reader.SearchSymbols(folder.Database, "OldMarker", limit: 1).Count == 1, "Search limit ignored");
        Check(reader.SearchSymbols(folder.Database, "OldMarker", projectId: index.Projects.Single().Id).Count == 2, "Project filter lost valid symbols");
        Throws<SqliteException>(() => reader.SearchSymbols(folder.Database, "\"; DROP TABLE symbols; --"));
        var replacement = StorageIndex("NewMarker", 1, unicode: true);
        store.Save(replacement, folder.Database, new SqliteWriteOptions { BatchSize = 1 });
        Check(reader.SearchSymbols(folder.Database, "OldMarker").Count == 0, "Old FTS terms survived replacement");
        var match = reader.SearchSymbols(folder.Database, "prüf*").Single();
        Check(match.Id == replacement.Projects.Single().Symbols.Single().Id && match.Name == "Prüfen", "Unicode FTS or symbol identity lost");
        Check(reader.ReadMetadata(folder.Database).SolutionPath == replacement.SolutionPath, "Old snapshot metadata survived replacement");
        using var database = OpenDatabase(folder.Database);
        Check(Scalar<long>(database, "SELECT count(*) FROM symbols;") == 1, "Snapshot appended instead of replaced");
        return Task.CompletedTask;
    }

    private static Task SqliteBatchesAsync()
    {
        using var folder = new StorageTestFolder();
        var index = StorageIndex("Batch'Marker", 1201);
        var progress = new List<SqliteWriteProgress>();
        var result = new SqliteIndexStore().Save(index, folder.Database, new SqliteWriteOptions { BatchSize = 128, Progress = progress.Add });
        var symbols = progress.Where(p => p.Table == "symbols").ToArray();
        Check(symbols.Length == 10 && symbols[^1].RowsInBatch == 49 && symbols.All(p => p.RowsInBatch <= 128), "Batch remainder/limit incorrect");
        Check(progress.Sum(p => p.RowsInBatch) == result.RowsWritten && result.BatchesWritten == progress.Count, "Batch metrics incorrect");
        using var database = OpenDatabase(folder.Database);
        Check(Scalar<long>(database, "SELECT count(*) FROM symbols;") == 1201, "Batch lost rows");
        Check(Scalar<string>(database, "SELECT name FROM projects;") == "Batch'Marker", "Parameters with quotes changed");
        Throws<ArgumentOutOfRangeException>(() => new SqliteIndexStore().Save(index, folder.OtherDatabase, new SqliteWriteOptions { BatchSize = 0 }));
        Throws<ArgumentOutOfRangeException>(() => new SqliteIndexStore().Save(index, folder.OtherDatabase, new SqliteWriteOptions { BatchSize = 10001 }));
        Check(!File.Exists(folder.OtherDatabase), "Invalid options created a database");
        return Task.CompletedTask;
    }

    private static Task SqliteRollbackAsync()
    {
        using var folder = new StorageTestFolder();
        var store = new SqliteIndexStore();
        var original = StorageIndex("OldMarker");
        store.Save(original, folder.Database);
        var replacement = StorageIndex("NewMarker", 20);
        var graph = replacement.Projects.Single().Relationships;
        graph.Calls[0] = graph.Calls[0] with { TargetId = "missing-target" };
        var written = new List<SqliteWriteProgress>();
        var failure = Throws<SqliteException>(() => store.Save(replacement, folder.Database,
            new SqliteWriteOptions { BatchSize = 2, Progress = written.Add }));
        Check(failure.SqliteErrorCode == 19 && written.Any(p => p.Table == "symbol_references"), "Expected a late foreign-key failure after multiple batches");
        CheckOldSnapshot(folder.Database, original);

        // Force a real SQLite failure only at readiness publication, after FTS rebuild.
        using (var database = OpenDatabase(folder.Database)) ExecuteSql(database, """
            CREATE TRIGGER reject_new_snapshot BEFORE INSERT ON repository_metadata
            WHEN NEW.solution_path LIKE '%NewMarker%'
            BEGIN SELECT RAISE(ABORT,'Reject snapshot after FTS rebuild'); END;
            """);
        Throws<SqliteException>(() => store.Save(StorageIndex("NewMarker", 10), folder.Database));
        CheckOldSnapshot(folder.Database, original);
        Check(new SqliteIndexReader().SearchSymbols(folder.Database, "NewMarker").Count == 0, "Rolled-back FTS rebuild leaked new terms");

        replacement = StorageIndex("WrongContext");
        replacement.Projects.Add(new ProjectEntry { Id = "other-project", Name = "Other", Path = "Other.csproj", Language = "C#", Status = ProjectAnalysisStatus.Succeeded });
        replacement.Projects[0].Relationships.Targets.Values.Single().ProjectId = "other-project";
        Throws<SqliteException>(() => store.Save(replacement, folder.Database));
        CheckOldSnapshot(folder.Database, original);
        return Task.CompletedTask;
    }

    private static Task SqliteCancellationAsync()
    {
        using var folder = new StorageTestFolder();
        var store = new SqliteIndexStore();
        var original = StorageIndex("OldMarker");
        store.Save(original, folder.Database);
        using var cancellation = new CancellationTokenSource();
        Throws<OperationCanceledException>(() => store.Save(StorageIndex("Cancelled", 30), folder.Database,
            new SqliteWriteOptions { BatchSize = 2, Progress = p => { if (p.Table == "symbols") cancellation.Cancel(); } }, cancellation.Token));
        CheckOldSnapshot(folder.Database, original);
        Throws<OperationCanceledException>(() => store.Save(original, folder.OtherDatabase, cancellationToken: cancellation.Token));
        Check(!File.Exists(folder.OtherDatabase), "Pre-cancelled write touched output");
        Throws<IOException>(() => store.Save(StorageIndex("CallbackFailed"), folder.Database,
            new SqliteWriteOptions { Progress = p => { if (p.Table == "repository_metadata") throw new IOException("Simulated consumer failure after FTS rebuild"); } }));
        CheckOldSnapshot(folder.Database, original);
        return Task.CompletedTask;
    }

    private static Task SqliteOwnershipAsync()
    {
        using var folder = new StorageTestFolder();
        using (var foreign = OpenDatabase(folder.Database))
            ExecuteSql(foreign, "CREATE TABLE sqliteUserData(value TEXT); INSERT INTO sqliteUserData VALUES('preserve me');");
        var store = new SqliteIndexStore();
        Throws<InvalidDataException>(() => store.Save(StorageIndex("NewMarker"), folder.Database));
        using (var foreign = OpenDatabase(folder.Database))
        {
            Check(Scalar<string>(foreign, "SELECT value FROM sqliteUserData;") == "preserve me", "Foreign database modified");
            Check(Scalar<long>(foreign, "PRAGMA application_id;") == 0 && Scalar<string>(foreign, "PRAGMA journal_mode;") == "delete", "Foreign database header/journal changed");
        }
        store.Save(StorageIndex("Versioned"), folder.OtherDatabase);
        using (var owned = OpenDatabase(folder.OtherDatabase)) ExecuteSql(owned, "PRAGMA user_version=999;");
        Throws<InvalidDataException>(() => store.Save(StorageIndex("NewVersion"), folder.OtherDatabase));
        Throws<InvalidDataException>(() => new SqliteIndexReader().ReadMetadata(folder.OtherDatabase));
        using var future = OpenDatabase(folder.OtherDatabase);
        Check(Scalar<long>(future, "PRAGMA user_version;") == 999 && Scalar<string>(future, "SELECT name FROM projects;") == "Versioned", "Unsupported schema was rewritten");
        return Task.CompletedTask;
    }

    private static Task SqliteReadersAsync()
    {
        using var folder = new StorageTestFolder();
        var store = new SqliteIndexStore();
        store.Save(StorageIndex("OldMarker"), folder.Database);
        using var oldReader = OpenDatabase(folder.Database, readOnly: true);
        using var readTransaction = oldReader.BeginTransaction(deferred: true);
        Check(Scalar<long>(oldReader, "SELECT count(*) FROM symbols;", readTransaction) == 1, "Initial reader snapshot incorrect");
        store.Save(StorageIndex("NewMarker", 3), folder.Database);
        Check(Scalar<long>(oldReader, "SELECT count(*) FROM symbols;", readTransaction) == 1, "Reader observed a partial/new snapshot within its transaction");
        Check(Scalar<long>(oldReader, "SELECT count(*) FROM symbol_fts WHERE symbol_fts MATCH 'OldMarker';", readTransaction) == 1, "FTS and relational reader snapshots diverged");
        Check(new SqliteIndexReader().SearchSymbols(folder.Database, "NewMarker").Count == 3, "New reader cannot see committed replacement");
        return Task.CompletedTask;
    }

    private static async Task SqliteIncompleteAsync()
    {
        using var folder = new StorageTestFolder();
        using var workspace = new AdhocWorkspace();
        GraphProject(workspace, "Broken", "public class Broken { void Match(string value) {} void Match(System.Uri value) {} void Run() { Missing(); Match(null); } }");
        var index = await AnalyzeGraphAsync(workspace.CurrentSolution);
        index.WorkspaceIssues.Add(new WorkspaceIssue("Failure", "An unresolved project reference"));
        new SqliteIndexStore().Save(index, folder.Database, new SqliteWriteOptions { BatchSize = 2 });
        Check(new SqliteIndexReader().ReadMetadata(folder.Database).HasCompletenessIssues, "Incomplete snapshot appears complete after saving");
        using var database = OpenDatabase(folder.Database);
        Check(Scalar<long>(database, "SELECT error_count FROM projects;") > 0, "Compiler error count lost");
        Check(Scalar<string>(database, "SELECT status FROM projects;") == "CompilerErrors", "Compiler status lost");
        Check(Scalar<long>(database, "SELECT count(*) FROM target_candidates;") >= 2, "Ambiguous candidates lost");
        Check(Scalar<long>(database, "SELECT count(*) FROM symbol_targets WHERE resolution='Unresolved' AND reason IS NOT NULL;") >= 2, "Unresolved targets/reasons lost");
        Check(Scalar<long>(database, "SELECT count(*) FROM calls c JOIN symbol_targets t ON t.id=c.target_id WHERE t.resolution='Unresolved';") == 2, "Unresolved calls guessed or dropped");
    }

    private static Task SqliteOptionsAsync()
    {
        Check(AnalyzerOptions.TryParse(["solution.slnx"], out var baseline, out _) && baseline!.DatabasePath is null, "Legacy CLI must remain read-only analysis");
        Check(AnalyzerOptions.TryParse(["solution.slnx", "--database", "some folder/index.db", "--batch-size", "17"], out var options, out _) && options!.BatchSize == 17 && Path.IsPathFullyQualified(options.DatabasePath!), "CLI output/batch options invalid");
        foreach (var args in new[]
        {
            Array.Empty<string>(), ["--database", "file.db"], ["solution.slnx", "--database"],
            ["solution.slnx", "--batch-size", "2"], ["solution.slnx", "--database", "file.db", "--batch-size", "0"],
            ["solution.slnx", "--database", "file.db", "--database", "other.db"], ["solution.slnx", "--unknown", "value"],
            ["solution.slnx", "--database", "solution.slnx"]
        }) Check(!AnalyzerOptions.TryParse(args, out _, out _), "Invalid CLI arguments accepted");
        using var folder = new StorageTestFolder();
        var index = StorageIndex("Protected");
        var source = Path.Combine(folder.DirectoryPath, "source.cs");
        File.WriteAllText(source, "public class Preserve { }");
        index.Files.Add("protected-file", new SourceFileEntry("protected-file", source, "checksum"));
        Throws<ArgumentException>(() => new SqliteIndexStore().Save(index, source));
        Check(File.ReadAllText(source) == "public class Preserve { }", "Source input was overwritten");
        return Task.CompletedTask;
    }

    private static RepositoryIndex StorageIndex(string label, int symbolCount = 1, bool unicode = false)
    {
        var index = new RepositoryIndex { SolutionPath = Path.Combine(Root, label + ".slnx"), SourceRoot = Root };
        var project = new ProjectEntry
        {
            Id = "p-" + label, ContextKey = "context-" + label, Name = label, Path = label + ".csproj", Language = "C#",
            AssemblyName = label, TargetFramework = ".NETCoreApp,Version=v10.0", Status = ProjectAnalysisStatus.Succeeded,
            PreprocessorSymbols = ["NET10_0", "TRACE"], DocumentCount = 1, SyntaxTreeCount = 1, MetadataReferenceCount = 1
        };
        index.Projects.Add(project);
        index.Files.Add("file", new SourceFileEntry("file", label + ".cs", "content-checksum"));
        index.Declarations.Add("declaration", new DeclarationEntry("declaration", "file", 0, 100, 1, 1, 5, 1));
        index.ReferenceSites.Add("site", new ReferenceSite("site", "file", 10, 4, 2, 1, 2, 5));
        for (var i = 0; i < symbolCount; i++)
        {
            var name = unicode && i == 0 ? "Prüfen" : label + i;
            project.Symbols.Add(new SymbolEntry("symbol-" + label + i, "key-" + i, project.Id, name, label + "." + name,
                "void " + label + "." + name + "()", IndexedSymbolKind.Method, "Ordinary", "M:" + label + "." + name,
                label, label + ".Owner", "Public", ["declaration"]));
        }
        var first = project.Symbols[0];
        var target = new SymbolTarget
        {
            Id = "target-" + label, DefinitionKey = first.DefinitionKey, Name = first.Name, Signature = first.Signature,
            SymbolKind = "Method", DocumentationId = first.DocumentationId, AssemblyIdentity = label + ", Version=1.0.0.0",
            ProjectContextKey = project.ContextKey, ProjectId = project.Id, SymbolId = first.Id, Resolution = TargetResolution.Indexed
        };
        project.Relationships.Targets.Add(target.Id, target);
        project.Relationships.References.Add(new SymbolReferenceEntry("reference-" + label, project.Id, target.Id, target.Id, "site"));
        project.Relationships.Calls.Add(new CallEntry("call-" + label, project.Id, target.Id, target.Id, "site", CallKind.Invocation, CallDispatch.Static, false));
        return index;
    }

    private static void CheckOldSnapshot(string path, RepositoryIndex original)
    {
        var reader = new SqliteIndexReader();
        Check(reader.ReadMetadata(path).SolutionPath == original.SolutionPath, "Failed write replaced metadata");
        Check(reader.SearchSymbols(path, "OldMarker").Single().Id == original.Projects.Single().Symbols.Single().Id, "Failed write damaged old FTS/definitions");
        using var database = OpenDatabase(path);
        Check(Scalar<long>(database, "SELECT count(*) FROM projects;") == 1 && Scalar<long>(database, "SELECT count(*) FROM calls;") == 1 &&
            Scalar<string>(database, "PRAGMA integrity_check;") == "ok", "Failed write left partial tables or corruption");
    }

    private static TException Throws<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException ex) { return ex; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}");
    }

    private static SqliteConnection OpenDatabase(string path, bool readOnly = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate, Pooling = false, ForeignKeys = true }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private static T Scalar<T>(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return (T)Convert.ChangeType(command.ExecuteScalar()!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void ExecuteSql(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class StorageTestFolder : IDisposable
    {
        private readonly string parent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "storage-tests"));
        public string DirectoryPath { get; }
        public string Database => Path.Combine(DirectoryPath, "index.db");
        public string OtherDatabase => Path.Combine(DirectoryPath, "other.db");
        public StorageTestFolder()
        {
            DirectoryPath = Path.Combine(parent, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
        }
        public void Dispose()
        {
            var resolved = Path.GetFullPath(DirectoryPath);
            if (Path.GetDirectoryName(resolved) != parent || !Guid.TryParseExact(Path.GetFileName(resolved), "N", out _) ||
                (File.GetAttributes(resolved) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Refusing to remove an unexpected test directory.");
            Directory.Delete(resolved, recursive: true);
        }
    }
}
