using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using RepositoryAnalyzer.Storage;

namespace RepositoryAnalyzer.Integration;

public sealed class RepositoryQueries(McpOptions options)
{
    public object SearchSymbols(string query, string? projectId = null, int limit = 20, int offset = 0, string? snapshot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        projectId = Optional(projectId);
        using var session = Open(snapshot);
        return Page(session, """
            SELECT s.id,s.project_id,p.name,p.target_framework,s.name,s.qualified_name,s.signature,s.kind,s.documentation_id
            FROM symbol_fts JOIN symbols s ON s.rowid=symbol_fts.rowid JOIN projects p ON p.id=s.project_id
            WHERE symbol_fts MATCH $query AND ($project IS NULL OR s.project_id=$project)
            ORDER BY bm25(symbol_fts,5.0,2.0,1.0,0.5,0.5),s.qualified_name,s.id LIMIT $limit OFFSET $offset;
            """, r => new { id = r.GetString(0), projectId = r.GetString(1), projectName = r.GetString(2),
                targetFramework = Text(r, 3), name = r.GetString(4), qualifiedName = r.GetString(5), signature = r.GetString(6),
                kind = r.GetString(7), documentationId = Text(r, 8) }, limit, offset, ("$query", query), ("$project", projectId));
    }

    public object GetDefinition(string symbolId, int limit = 20, int offset = 0, int relationshipOffset = 0, string? snapshot = null)
    {
        using var session = Open(snapshot);
        var symbol = RequireSymbol(session, symbolId);
        var declarations = Page(session, """
            SELECT d.id,d.file_id,f.path,d.span_start,d.span_length,d.start_line,d.start_column,d.end_line,d.end_column
            FROM symbol_declarations sd JOIN declarations d ON d.id=sd.declaration_id JOIN files f ON f.id=d.file_id
            WHERE sd.symbol_id=$id ORDER BY sd.ordinal LIMIT $limit OFFSET $offset;
            """, Location, limit, offset, ("$id", symbolId));
        var edges = EdgePage(session, "inheritance", "source_target_id", InheritanceFilter, limit, relationshipOffset, ("$id", symbolId));
        return new { session.Snapshot, symbol, declarations, relationships = edges };
    }

    public object FindReferences(string? symbolId = null, string? targetId = null, string? projectId = null,
        int limit = 20, int offset = 0, string? snapshot = null)
    {
        (symbolId, targetId, projectId) = (Optional(symbolId), Optional(targetId), Optional(projectId));
        using var session = Open(snapshot);
        SelectTarget(session, symbolId, targetId);
        return EdgePage(session, "symbol_references", "source_target_id",
            "(($symbol IS NOT NULL AND t.symbol_id=$symbol) OR ($target IS NOT NULL AND t.id=$target)) AND ($project IS NULL OR e.project_id=$project)",
            limit, offset, ("$symbol", symbolId), ("$target", targetId), ("$project", projectId));
    }

    public object GetCallers(string? symbolId = null, string? targetId = null, int limit = 20, int offset = 0, string? snapshot = null) =>
        Calls(symbolId, targetId, false, limit, offset, snapshot);
    public object GetCallees(string? symbolId = null, string? targetId = null, int limit = 20, int offset = 0, string? snapshot = null) =>
        Calls(symbolId, targetId, true, limit, offset, snapshot);

    private object Calls(string? symbolId, string? targetId, bool outgoing, int limit, int offset, string? snapshot)
    {
        (symbolId, targetId) = (Optional(symbolId), Optional(targetId));
        using var session = Open(snapshot);
        SelectTarget(session, symbolId, targetId);
        return EdgePage(session, "calls", "caller_target_id", CallFilter(outgoing),
            limit, offset, ("$symbol", symbolId), ("$target", targetId));
    }

    public object GetDependencies(string? projectId = null, string direction = "outgoing", int limit = 20, int offset = 0, string? snapshot = null)
    {
        if (direction is not ("outgoing" or "incoming")) throw new ArgumentException("direction must be outgoing or incoming.");
        projectId = Optional(projectId);
        using var session = Open(snapshot);
        if (projectId is not null)
        {
            using var check = session.Command("SELECT count(*) FROM projects WHERE id=$id;", ("$id", projectId));
            if (Convert.ToInt64(check.ExecuteScalar()) == 0) throw new KeyNotFoundException("Project not found.");
        }
        var column = direction == "outgoing" ? "source_project_id" : "target_project_id";
        var page = Page(session, $"""
            SELECT d.id,d.source_project_id,p.name,p.target_framework,d.target_project_id,d.target_name,t.target_framework,
                d.target_path,d.resolution,d.embed_interop_types
            FROM project_dependencies d JOIN projects p ON p.id=d.source_project_id LEFT JOIN projects t ON t.id=d.target_project_id
            WHERE $project IS NULL OR d.{column}=$project ORDER BY d.id LIMIT $limit OFFSET $offset;
            """, r => new { id = r.GetString(0), sourceProjectId = r.GetString(1), sourceProjectName = r.GetString(2), sourceTargetFramework = Text(r, 3),
                targetProjectId = Text(r, 4), targetName = Text(r, 5), targetFramework = Text(r, 6), targetPath = Text(r, 7),
                resolution = r.GetString(8), embedInteropTypes = r.GetBoolean(9) }, limit, offset, ("$project", projectId));
        var items = page.Items.Select(d =>
        {
            var aliases = ReadStrings(session, "SELECT value FROM dependency_aliases WHERE dependency_id=$id ORDER BY ordinal LIMIT 101;", d.id, 100);
            return new { dependency = d, aliases = aliases.Items, hasMoreAliases = aliases.HasMore };
        }).ToArray();
        return new { page.Snapshot, items, page.Offset, page.Limit, page.HasMore };
    }

    public object ReadSource(string fileId, int startLine = 1, int lineCount = 80, string? snapshot = null)
    {
        if (startLine is < 1 or > 2_000_000 || lineCount is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(startLine), "startLine: 1..2000000; lineCount: 1..200.");
        using var session = Open(snapshot);
        using var command = session.Command($"SELECT path,{(session.SchemaVersion >= 2 ? "encoding_name" : "NULL")} FROM files WHERE id=$id;", ("$id", fileId));
        using var catalog = command.ExecuteReader();
        if (!catalog.Read()) throw new KeyNotFoundException("Indexed file not found.");
        var relative = catalog.GetString(0);
        var encodingName = Text(catalog, 1);
        var path = Path.GetFullPath(Path.Combine(session.Metadata.SourceRoot, relative));
        // Linked sources outside SourceRoot are allowed only through their catalog ID.
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new IOException("Source file exceeds the 16 MiB read limit.");
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(encodingName ?? "utf-8", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        using var reader = new StreamReader(file, encoding, detectEncodingFromByteOrderMarks: true);
        var lines = new List<object>();
        var characters = 0;
        var truncated = false;
        for (var number = 1; number < startLine + lineCount; number++)
        {
            string? line;
            try { line = reader.ReadLine(); }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidDataException("Source cannot be decoded using the indexed encoding or the legacy UTF-8 default. Reindex the repository to refresh its encoding metadata.", ex);
            }
            if (line is null) break;
            if (number < startLine) continue;
            var remaining = 8_000 - characters;
            if (line.Length > remaining) { line = line[..remaining]; truncated = true; }
            lines.Add(new { number, text = line });
            characters += line.Length;
            if (truncated || characters >= 8_000) { truncated = true; break; }
        }
        if (lines.Count == 0) throw new ArgumentOutOfRangeException(nameof(startLine), "No source lines at this position.");
        return new { session.Snapshot, fileId, path = relative, startLine, lines, truncated,
            encoding = reader.CurrentEncoding.WebName, encodingSource = encodingName is null ? "legacy_utf8_or_bom_reindex_for_other_encodings" : "indexed_with_bom_detection",
            sourceVersion = "current_file_not_verified_against_index" };
    }

    public object GetSnapshotStatus(int projectLimit = 20, int projectOffset = 0)
    {
        if (!File.Exists(options.DatabasePath)) return new { available = false, error = (string?)null };
        using var session = Open(null);
        var projects = Page(session, """
            SELECT id,name,target_framework,status,error_count,warning_count FROM projects ORDER BY name,id LIMIT $limit OFFSET $offset;
            """, r => new { id = r.GetString(0), name = r.GetString(1), targetFramework = Text(r, 2), status = r.GetString(3),
            errors = r.GetInt32(4), warnings = r.GetInt32(5) }, projectLimit, projectOffset);
        using var diagnostics = session.Command("SELECT count(*) FROM workspace_issues WHERE kind='Failure';");
        return new { available = true, session.Snapshot, solutionPath = session.Metadata.SolutionPath, projects,
            workspaceFailures = Convert.ToInt64(diagnostics.ExecuteScalar()) };
    }

    // Both directions start from the target indexes; an OR across the two joins would scan all edges.
    internal const string InheritanceFilter = """
        e.id IN (SELECT id FROM inheritance WHERE source_target_id IN (SELECT id FROM symbol_targets WHERE symbol_id=$id)
            UNION SELECT id FROM inheritance WHERE target_id IN (SELECT id FROM symbol_targets WHERE symbol_id=$id))
        """;
    internal static string CallFilter(bool outgoing)
    {
        var side = outgoing ? "s" : "t";
        return $"($symbol IS NOT NULL AND {side}.symbol_id=$symbol) OR ($target IS NOT NULL AND {side}.id=$target)";
    }

    internal static string EdgeSql(string table, string sourceColumn, string filter)
    {
        var kind = table == "symbol_references" ? "'Reference'" : "e.kind";
        var extra = table == "calls" ? "e.dispatch,e.is_implicit" : "NULL,NULL";
        // A filter on the source excludes edges without one. The inner join lets SQLite start at that source.
        var sourceJoin = filter.Contains("s.symbol_id", StringComparison.Ordinal) ? "JOIN" : "LEFT JOIN";
        return $"""
            SELECT e.id,{kind},e.{sourceColumn},e.target_id,v.id,v.file_id,f.path,v.span_start,v.span_length,
                v.start_line,v.start_column,v.end_line,v.end_column,{extra}
            FROM {table} e {sourceJoin} symbol_targets s ON s.id=e.{sourceColumn} JOIN symbol_targets t ON t.id=e.target_id
            JOIN reference_sites v ON v.id=e.site_id JOIN files f ON f.id=v.file_id
            WHERE {filter} ORDER BY e.id LIMIT $limit OFFSET $offset;
            """;
    }

    private QueryPage<RelationshipInfo> EdgePage(Session session, string table, string sourceColumn, string filter,
        int limit, int offset, params (string, object?)[] parameters)
    {
        var rows = Page(session, EdgeSql(table, sourceColumn, filter), r => (Id: r.GetString(0), Kind: r.GetString(1), Source: Text(r, 2), Target: r.GetString(3),
                Location: new SourceLocation(r.GetString(4), r.GetString(5), r.GetString(6), r.GetInt32(7), r.GetInt32(8),
                    r.GetInt32(9), r.GetInt32(10), r.GetInt32(11), r.GetInt32(12)), Dispatch: Text(r, 13),
                Implicit: r.IsDBNull(14) ? (bool?)null : r.GetBoolean(14)), limit, offset, parameters);
        var cache = new Dictionary<string, TargetInfo>(StringComparer.Ordinal);
        TargetInfo Target(string id) => cache.TryGetValue(id, out var target) ? target : cache[id] = ReadTarget(session, id);
        return new QueryPage<RelationshipInfo>(rows.Snapshot, rows.Items.Select(r => new RelationshipInfo(r.Id, r.Kind,
            r.Source is null ? null : Target(r.Source), Target(r.Target), r.Location, r.Dispatch, r.Implicit)).ToArray(), offset, limit, rows.HasMore);
    }

    private static TargetInfo ReadTarget(Session session, string id)
    {
        using var command = session.Command($"SELECT id,name,signature,symbol_kind,project_id,symbol_id,resolution,assembly_identity,reason,{(session.SchemaVersion >= 2 ? "has_binding_error" : "0")} FROM symbol_targets WHERE id=$id;", ("$id", id));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new KeyNotFoundException("Target not found.");
        var candidates = ReadStrings(session, "SELECT candidate_id FROM target_candidates WHERE target_id=$id ORDER BY ordinal LIMIT 11;", id, 10);
        return new TargetInfo(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), Text(reader, 4), Text(reader, 5),
            reader.GetString(6), Text(reader, 7), Text(reader, 8), candidates.Items, candidates.HasMore, reader.GetBoolean(9));
    }

    private static object RequireSymbol(Session session, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var command = session.Command("""
            SELECT s.id,s.project_id,p.name,p.target_framework,s.name,s.qualified_name,s.signature,s.kind,s.detail_kind,
                s.documentation_id,s.namespace,s.containing_type,s.accessibility FROM symbols s JOIN projects p ON p.id=s.project_id WHERE s.id=$id;
            """, ("$id", id));
        using var r = command.ExecuteReader();
        if (!r.Read()) throw new KeyNotFoundException("Symbol not found in this snapshot.");
        return new { id = r.GetString(0), projectId = r.GetString(1), projectName = r.GetString(2), targetFramework = Text(r, 3),
            name = r.GetString(4), qualifiedName = r.GetString(5), signature = r.GetString(6), kind = r.GetString(7), detailKind = r.GetString(8),
            documentationId = Text(r, 9), @namespace = r.GetString(10), containingType = Text(r, 11), accessibility = r.GetString(12) };
    }

    private static void SelectTarget(Session session, string? symbolId, string? targetId)
    {
        if (string.IsNullOrWhiteSpace(symbolId) == string.IsNullOrWhiteSpace(targetId)) throw new ArgumentException("Specify exactly one of symbolId or targetId.");
        if (symbolId is not null) RequireSymbol(session, symbolId);
        else ReadTarget(session, targetId!);
    }

    private static (IReadOnlyList<string> Items, bool HasMore) ReadStrings(Session session, string sql, string id, int limit)
    {
        using var command = session.Command(sql, ("$id", id));
        using var reader = command.ExecuteReader();
        var list = new List<string>();
        while (reader.Read()) list.Add(reader.GetString(0));
        var more = list.Count > limit;
        if (more) list.RemoveAt(list.Count - 1);
        return (list, more);
    }

    private static SourceLocation Location(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetInt32(4),
        r.GetInt32(5), r.GetInt32(6), r.GetInt32(7), r.GetInt32(8));
    private static string? Text(SqliteDataReader r, int index) => r.IsDBNull(index) ? null : r.GetString(index);
    private static QueryPage<T> Page<T>(Session session, string sql, Func<SqliteDataReader, T> convert, int limit, int offset, params (string, object?)[] parameters)
    {
        if (limit is < 1 or > 100 || offset is < 0 or > 100_000) throw new ArgumentOutOfRangeException(nameof(limit), "limit: 1..100; offset: 0..100000.");
        using var command = session.Command(sql, parameters);
        command.Parameters.AddWithValue("$limit", limit + 1);
        command.Parameters.AddWithValue("$offset", offset);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(convert(reader));
        var more = rows.Count > limit;
        if (more) rows.RemoveAt(rows.Count - 1);
        return new QueryPage<T>(session.Snapshot, rows, offset, limit, more);
    }

    // Models often send "" for optional arguments they do not want to set.
    internal static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private Session Open(string? expected)
    {
        expected = Optional(expected);
        var session = new Session(options);
        if (expected is not null && session.Snapshot.Id != expected)
        {
            session.Dispose();
            throw new InvalidOperationException("Snapshot changed; repeat the search against the current snapshot.");
        }
        return session;
    }

    private sealed class Session : IDisposable
    {
        private readonly SqliteConnection connection;
        private readonly SqliteTransaction transaction;
        public StoredIndexMetadata Metadata { get; }
        public SnapshotInfo Snapshot { get; }
        public int SchemaVersion { get; }
        public Session(McpOptions options)
        {
            connection = SqliteIndexReader.Open(options.DatabasePath);
            try
            {
                transaction = connection.BeginTransaction(deferred: true);
                SqliteIndexReader.Validate(connection, transaction);
                SchemaVersion = SqliteSchema.ReadVersion(connection, transaction);
                Metadata = SqliteIndexReader.ReadMetadata(connection, transaction);
                if (!SamePath(Metadata.SolutionPath, options.SolutionPath)) throw new InvalidDataException("The configured database belongs to another solution.");
                Snapshot = new SnapshotInfo(Metadata.CreatedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), Metadata.CreatedAtUtc, Metadata.HasCompletenessIssues);
            }
            catch { connection.Dispose(); throw; }
        }
        public SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
            return command;
        }
        public void Dispose() { transaction.Dispose(); connection.Dispose(); }
    }

    internal static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
