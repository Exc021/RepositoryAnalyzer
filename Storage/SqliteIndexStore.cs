using System.Diagnostics;
using Microsoft.Data.Sqlite;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Storage;

public sealed class SqliteIndexStore
{
    public SqliteWriteResult Save(RepositoryIndex index, string databasePath, SqliteWriteOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        options ??= new SqliteWriteOptions();
        if (options.BatchSize is < 1 or > SqliteWriteOptions.MaximumBatchSize)
            throw new ArgumentOutOfRangeException(nameof(options), $"Batch size must be between 1 and {SqliteWriteOptions.MaximumBatchSize}.");
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(databasePath);
        ProtectInputs(index, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var stopwatch = Stopwatch.StartNew();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false,
            ForeignKeys = true, DefaultTimeout = 30
        }.ToString());
        connection.Open();
        // Check ownership before changing journal settings or creating any persistent tables.
        SqliteSchema.Validate(connection, null, allowEmpty: true);
        Execute(connection, null, "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;");
        using var transaction = connection.BeginTransaction();
        SqliteSchema.Validate(connection, transaction, allowEmpty: true);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            Execute(connection, transaction, "CREATE VIRTUAL TABLE temp.fts5_probe USING fts5(value); DROP TABLE temp.fts5_probe;");
        }
        catch (SqliteException ex) when (ex.Message.Contains("no such module", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("The loaded SQLite library does not support FTS5. The snapshot was not replaced.", ex);
        }
        SqliteSchema.Upgrade(connection, transaction);
        Execute(connection, transaction, SqliteSchema.Create);
        Execute(connection, transaction, SqliteSchema.Clear);
        long rows = 0;
        var batches = 0;
        SqliteTableRows? metadata = null;
        foreach (var table in SqliteIndexRows.Tables(index))
        {
            if (table.Table == "repository_metadata") { metadata = table; continue; }
            WriteTable(table);
        }
        cancellationToken.ThrowIfCancellationRequested();
        Execute(connection, transaction, "INSERT INTO symbol_fts(symbol_fts) VALUES('rebuild');");
        Execute(connection, transaction, "INSERT INTO symbol_fts(symbol_fts,rank) VALUES('integrity-check',1);");
        using (var check = connection.CreateCommand())
        {
            check.Transaction = transaction;
            check.CommandText = "PRAGMA foreign_key_check;";
            using var reader = check.ExecuteReader();
            if (reader.Read()) throw new InvalidDataException("The snapshot contains invalid foreign keys.");
        }
        // Publish readiness metadata only after the graph and FTS index have been checked.
        WriteTable(metadata ?? throw new InvalidOperationException("Missing snapshot metadata."));
        Execute(connection, transaction, $"PRAGMA application_id={SqliteSchema.ApplicationId}; PRAGMA user_version={SqliteSchema.Version};");
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        using var process = Process.GetCurrentProcess();
        return new SqliteWriteResult(path, rows, batches, stopwatch.Elapsed, process.PeakWorkingSet64);

        void WriteTable(SqliteTableRows table)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var count = table.Columns.Split(',').Length;
            var parameters = Enumerable.Range(0, count).Select(i => "$p" + i).ToArray();
            command.CommandText = $"INSERT INTO {table.Table} ({table.Columns}) VALUES ({string.Join(',', parameters)});";
            foreach (var name in parameters) command.Parameters.Add(new SqliteParameter(name, DBNull.Value));
            command.Prepare();
            foreach (var batch in table.Rows.Chunk(options.BatchSize))
            {
                foreach (var row in batch)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    for (var i = 0; i < count; i++) command.Parameters[i].Value = row[i] ?? DBNull.Value;
                    command.ExecuteNonQuery();
                }
                rows += batch.Length;
                batches++;
                options.Progress?.Invoke(new SqliteWriteProgress(table.Table, batch.Length, rows, batches));
            }
        }
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void ProtectInputs(RepositoryIndex index, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var inputs = index.Files.Values.Select(f => Path.Combine(index.SourceRoot, f.Path))
            .Concat(index.Projects.Select(p => Path.Combine(index.SourceRoot, p.Path)))
            .Append(index.SolutionPath);
        if (inputs.Any(input => string.Equals(Path.GetFullPath(input), path, comparison)))
            throw new ArgumentException("The database path must not point at an analyzed solution, project or source file.", nameof(path));
    }
}
