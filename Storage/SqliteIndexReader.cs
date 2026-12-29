using System.Globalization;
using Microsoft.Data.Sqlite;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Storage;

public sealed class SqliteIndexReader
{
    public StoredIndexMetadata ReadMetadata(string databasePath)
    {
        using var connection = Open(databasePath);
        using var transaction = connection.BeginTransaction(deferred: true);
        Validate(connection, transaction);
        return ReadMetadata(connection, transaction);
    }

    internal static StoredIndexMetadata ReadMetadata(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT solution_path,source_root,created_at_utc,analysis_elapsed_ticks,peak_working_set_bytes,has_completeness_issues FROM repository_metadata WHERE id=1;";
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidDataException("The database has no committed snapshot.");
        return new StoredIndexMetadata(reader.GetString(0), reader.GetString(1),
            DateTimeOffset.ParseExact(reader.GetString(2), "O", CultureInfo.InvariantCulture),
            TimeSpan.FromTicks(reader.GetInt64(3)), reader.GetInt64(4), reader.GetBoolean(5));
    }

    public IReadOnlyList<StoredSymbol> SearchSymbols(string databasePath, string query, int limit = 20, string? projectId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        using var connection = Open(databasePath);
        using var transaction = connection.BeginTransaction(deferred: true);
        Validate(connection, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT s.id,s.project_id,s.name,s.qualified_name,s.signature,s.kind,s.namespace,s.documentation_id
            FROM symbol_fts JOIN symbols AS s ON s.rowid=symbol_fts.rowid
            WHERE symbol_fts MATCH $query AND ($project IS NULL OR s.project_id=$project)
            ORDER BY bm25(symbol_fts,5.0,2.0,1.0,0.5,0.5),s.qualified_name,s.id LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$query", query);
        command.Parameters.AddWithValue("$project", (object?)projectId ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var results = new List<StoredSymbol>();
        while (reader.Read())
            results.Add(new StoredSymbol(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), Enum.Parse<IndexedSymbolKind>(reader.GetString(5)), reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        return results;
    }

    internal static SqliteConnection Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path), Mode = SqliteOpenMode.ReadOnly, Pooling = false, ForeignKeys = true
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    internal static void Validate(SqliteConnection connection, SqliteTransaction transaction)
    {
        SqliteSchema.Validate(connection, transaction, allowEmpty: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT storage_completed FROM repository_metadata WHERE id=1;";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("The database has no committed snapshot.");
    }
}
