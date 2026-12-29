using System.Diagnostics;
using System.Text.Json;
using RepositoryAnalyzer.Analysis;
using RepositoryAnalyzer.Storage;

namespace RepositoryAnalyzer.Integration;

public sealed record ReindexJob(string Id, string Status, string Phase, DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc = null, int CompletedProjects = 0, int TotalProjects = 0, long RowsWritten = 0,
    int? ExitCode = null, string? Error = null, DateTimeOffset? SnapshotCreatedAtUtc = null);

public sealed class ReindexService(McpOptions options) : IDisposable
{
    private readonly object gate = new();
    private ReindexJob? job;
    private Task? running;
    private Process? process;
    private bool disposed;

    public ReindexJob? Current { get { lock (gate) return job; } }

    public ReindexJob Start()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (running is { IsCompleted: false }) return job!;
            // Never replace a different solution's configured database through a tool call.
            if (File.Exists(options.DatabasePath))
            {
                using var connection = SqliteIndexReader.Open(options.DatabasePath);
                if (SqliteSchema.Validate(connection, null, allowEmpty: true))
                {
                    var existing = new SqliteIndexReader().ReadMetadata(options.DatabasePath);
                    if (!RepositoryQueries.SamePath(existing.SolutionPath, options.SolutionPath))
                        throw new InvalidDataException("The configured database belongs to another solution.");
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(options.DatabasePath)!);
            FileStream lease;
            try { lease = new FileStream(options.DatabasePath + ".reindex.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) { throw new InvalidOperationException("Another server is already reindexing this database.", ex); }
            job = new ReindexJob(Guid.NewGuid().ToString("N"), "running", "queued", DateTimeOffset.UtcNow);
            running = Task.Run(() => RunAsync(lease));
            return job;
        }
    }

    public async Task WaitForCompletionAsync(CancellationToken cancellationToken = default)
    {
        Task? task;
        lock (gate) task = running;
        if (task is not null) await task.WaitAsync(cancellationToken);
    }

    private async Task RunAsync(FileStream lease)
    {
        using (lease)
        {
            var errors = new Queue<string>();
            WorkerMessage? completion = null;
            try
            {
                var start = new ProcessStartInfo("dotnet")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(options.SolutionPath)!
                };
                foreach (var argument in new[] { typeof(SqliteIndexStore).Assembly.Location, "reindex-worker", "--solution", options.SolutionPath,
                    "--database", options.DatabasePath, "--batch-size", options.BatchSize.ToString(System.Globalization.CultureInfo.InvariantCulture) })
                    start.ArgumentList.Add(argument);
                using var child = new Process { StartInfo = start };
                lock (gate)
                {
                    if (disposed) { Finish("failed", "Server stopped before indexing started.", null); return; }
                    child.Start();
                    process = child;
                }
                var stderr = DrainErrorsAsync(child, errors);
                while (await child.StandardOutput.ReadLineAsync() is { } line)
                {
                    WorkerMessage? message;
                    try { message = JsonSerializer.Deserialize<WorkerMessage>(line, IndexWorker.Json); }
                    catch (JsonException) { continue; }
                    if (message?.Type == "progress" && message.Progress is { } progress)
                        lock (gate) job = job! with { Phase = progress.Phase, CompletedProjects = progress.CompletedProjects,
                            TotalProjects = progress.TotalProjects, RowsWritten = progress.RowsWritten };
                    else if (message?.Type is "completed" or "failed" or "cancelled") completion = message;
                }
                await child.WaitForExitAsync();
                await stderr;
                lock (gate) process = null;
                if (completion?.Type == "completed" && completion.Result is { SnapshotCommitted: true, SnapshotCreatedAtUtc: { } timestamp } result &&
                    child.ExitCode == result.ExitCode)
                {
                    var stored = new SqliteIndexReader().ReadMetadata(options.DatabasePath);
                    if (stored.CreatedAtUtc != timestamp || !RepositoryQueries.SamePath(stored.SolutionPath, options.SolutionPath))
                        throw new InvalidDataException("The committed snapshot does not match the worker result.");
                    lock (gate) job = job! with { Status = stored.HasCompletenessIssues ? "completed_with_issues" : "completed",
                        Phase = "finished", FinishedAtUtc = DateTimeOffset.UtcNow, ExitCode = child.ExitCode, SnapshotCreatedAtUtc = timestamp };
                }
                else Finish("failed", completion?.Error ?? completion?.Result?.Error ??
                    (completion?.Type == "cancelled" ? "Indexing cancelled during server shutdown." : string.Join("\n", errors)), child.ExitCode);
            }
            catch (Exception ex) { Finish("failed", ex.Message, null); }
            finally { lock (gate) process = null; }
        }
    }

    private static async Task DrainErrorsAsync(Process process, Queue<string> lines)
    {
        while (await process.StandardError.ReadLineAsync() is { } line)
        {
            // Preserve diagnostics on stderr without ever putting them on MCP stdout.
            await Console.Error.WriteLineAsync(line);
            lines.Enqueue(line.Length > 512 ? line[..512] : line);
            if (lines.Count > 10) lines.Dequeue();
        }
    }

    private void Finish(string status, string? error, int? exitCode)
    {
        lock (gate) job = job! with { Status = status, Phase = "finished", FinishedAtUtc = DateTimeOffset.UtcNow,
            ExitCode = exitCode, Error = string.IsNullOrEmpty(error) ? "Worker did not publish a committed snapshot." : error };
    }

    public void Dispose()
    {
        Task? task;
        Process? child;
        lock (gate) { disposed = true; task = running; child = process; }
        if (child is not null)
            try { child.StandardInput.WriteLine("cancel"); child.StandardInput.Flush(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        if (task is not null && !task.Wait(TimeSpan.FromSeconds(10)) && child is not null)
        {
            try { child.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            task.Wait(TimeSpan.FromSeconds(5));
        }
    }
}
