using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace RepositoryAnalyzer.Integration;

[McpServerToolType]
public sealed class RepositoryTools(RepositoryQueries queries, ReindexService indexing)
{
    [McpServerTool(Name = "search_symbols", ReadOnly = true, Idempotent = true, OpenWorld = false),
        Description("Search indexed definitions with FTS5 (e.g. name:Run*). Returns project/target IDs, signatures and snapshot. Limit 1..100; page with offset and snapshot ID.")]
    public CallToolResult SearchSymbols(string query, string? projectId = null, int limit = 20, int offset = 0, string? snapshot = null) =>
        Execute(() => queries.SearchSymbols(query, projectId, limit, offset, snapshot));

    [McpServerTool(Name = "get_definition", ReadOnly = true, Idempotent = true, OpenWorld = false),
        Description("Read a definition by symbolId. Includes paged partial declaration locations and inheritance/override/implementation edges; use fileId with read_source for code.")]
    public CallToolResult GetDefinition(string symbolId, int limit = 20, int offset = 0, int relationshipOffset = 0, string? snapshot = null) =>
        Execute(() => queries.GetDefinition(symbolId, limit, offset, relationshipOffset, snapshot));

    [McpServerTool(Name = "find_references", ReadOnly = true, Idempotent = true, OpenWorld = false),
        Description("Find exact symbol usages across consuming projects. Specify exactly one of symbolId or targetId. Ambiguous candidates are not treated as exact references.")]
    public CallToolResult FindReferences(string? symbolId = null, string? targetId = null, string? projectId = null, int limit = 20, int offset = 0, string? snapshot = null) =>
        Execute(() => queries.FindReferences(symbolId, targetId, projectId, limit, offset, snapshot));

    [McpServerTool(Name = "get_callers", ReadOnly = true, Idempotent = true, OpenWorld = false),
        Description("Find incoming static call sites. Specify one of symbolId or targetId. Preserves virtual/delegate/runtime flags and actual local-function/lambda callers.")]
    public CallToolResult GetCallers(string? symbolId = null, string? targetId = null, int limit = 20, int offset = 0, string? snapshot = null) =>
        Execute(() => queries.GetCallers(symbolId, targetId, limit, offset, snapshot));

    [McpServerTool(Name = "get_callees", ReadOnly = true, Idempotent = true, OpenWorld = false),
        Description("Find outgoing static call sites for one symbolId or targetId. Includes external/unresolved/runtime-bound targets; targetId allows following non-indexed local functions.")]
    public CallToolResult GetCallees(string? symbolId = null, string? targetId = null, int limit = 20, int offset = 0, string? snapshot = null) =>
        Execute(() => queries.GetCallees(symbolId, targetId, limit, offset, snapshot));

    [McpServerTool(Name = "get_dependencies", ReadOnly = true, Idempotent = true, OpenWorld = false),
        Description("Read project dependencies, aliases and target contexts. Optional projectId and direction outgoing/incoming; omit projectId to list all project edges.")]
    public CallToolResult GetDependencies(string? projectId = null, string direction = "outgoing", int limit = 20, int offset = 0, string? snapshot = null) =>
        Execute(() => queries.GetDependencies(projectId, direction, limit, offset, snapshot));

    [McpServerTool(Name = "read_source", ReadOnly = true, OpenWorld = false),
        Description("Read current code only by indexed fileId, never an arbitrary path. startLine is 1-based; lineCount 1..200. At most 8000 characters; content is not verified against the index snapshot.")]
    public CallToolResult ReadSource(string fileId, int startLine = 1, int lineCount = 80, string? snapshot = null) =>
        Execute(() => queries.ReadSource(fileId, startLine, lineCount, snapshot));

    [McpServerTool(Name = "reindex_repository", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false),
        Description("Explicitly start reindexing the configured trusted solution in a separate local process. Returns immediately with a job ID; poll get_index_status. Existing snapshot stays readable until commit. No path/command arguments accepted.")]
    public CallToolResult ReindexRepository() => Execute(() => indexing.Start());

    [McpServerTool(Name = "get_index_status", ReadOnly = true, OpenWorld = false),
        Description("Read current snapshot health/time, project IDs/targets and the last reindex job. completed_with_issues means a new snapshot was committed with analysis diagnostics; failed means no confirmed new snapshot. Freshness is not checked.")]
    public CallToolResult GetIndexStatus(string? jobId = null, int projectLimit = 20, int projectOffset = 0) => Execute(() =>
    {
        jobId = RepositoryQueries.Optional(jobId);
        var job = indexing.Current;
        if (jobId is not null && job?.Id != jobId) throw new KeyNotFoundException("Job not found in this server session.");
        object snapshot;
        try { snapshot = queries.GetSnapshotStatus(projectLimit, projectOffset); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        { snapshot = new { available = false, error = ex.Message }; }
        return new { snapshot, job };
    });

    private static CallToolResult Execute(Func<object> action)
    {
        try
        {
            var json = JsonSerializer.SerializeToElement(action(), IndexWorker.Json);
            var text = json.GetRawText();
            if (Encoding.UTF8.GetByteCount(text) > 65_536) throw new ArgumentException("Response exceeds 64 KiB; reduce limit or source lineCount.");
            return new CallToolResult { Content = [new TextContentBlock { Text = text }], StructuredContent = json };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or IOException or InvalidDataException or
            UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = ex.Message }] };
        }
    }
}
