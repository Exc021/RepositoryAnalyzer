using System.Globalization;
using Microsoft.Data.Sqlite;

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
