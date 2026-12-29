using System.Diagnostics;
using System.Runtime.CompilerServices;
using RepositoryAnalyzer.Models;
using RepositoryAnalyzer.Storage;

namespace RepositoryAnalyzer.Analysis;

public static class AnalysisRunner
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<int> RunAsync(string solutionPath, TextWriter output, CancellationToken cancellationToken = default,
        string? databasePath = null, int batchSize = SqliteWriteOptions.DefaultBatchSize)
        => (await RunDetailedAsync(solutionPath, output, cancellationToken, databasePath, batchSize)).ExitCode;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<AnalysisRunResult> RunDetailedAsync(string solutionPath, TextWriter output, CancellationToken cancellationToken = default,
        string? databasePath = null, int batchSize = SqliteWriteOptions.DefaultBatchSize, Action<IndexingProgress>? progress = null)
    {
        var stopwatch = Stopwatch.StartNew();
        using var loader = new SolutionLoader(output);
        output.WriteLine("Loading solution...");
        progress?.Invoke(new IndexingProgress("loading"));
        var solution = await loader.LoadAsync(solutionPath, cancellationToken);
        output.WriteLine("Solution successfully loaded.");
        output.WriteLine($"Projects: {solution.ProjectIds.Count}");

        var index = new RepositoryIndex
        {
            SolutionPath = solutionPath,
            SourceRoot = IndexIdentity.FindSourceRoot(solutionPath)
        };
        var analyzer = new CompilationAnalyzer(output);
        // Intentionally sequential: do not retain compilations in the repository model.
        foreach (var project in solution.Projects)
        {
            progress?.Invoke(new IndexingProgress("analyzing", index.Projects.Count, solution.ProjectIds.Count));
            index.Projects.Add(await analyzer.AnalyzeAsync(project, index, cancellationToken));
        }

        RelationshipLinker.Resolve(index);
        index.WorkspaceIssues.AddRange(loader.Issues);
        index.Elapsed = stopwatch.Elapsed;
        using var process = Process.GetCurrentProcess();
        index.PeakWorkingSetBytes = process.PeakWorkingSet64;
        AnalysisSummary.Write(index, output);
        if (databasePath is not null)
        {
            try
            {
                progress?.Invoke(new IndexingProgress("writing", index.Projects.Count, index.Projects.Count));
                var saved = new SqliteIndexStore().Save(index, databasePath,
                    new SqliteWriteOptions { BatchSize = batchSize, Progress = p =>
                        progress?.Invoke(new IndexingProgress("writing", index.Projects.Count, index.Projects.Count, p.TotalRows)) }, cancellationToken);
                output.WriteLine($"SQLite snapshot: {saved.DatabasePath}");
                output.WriteLine($"SQLite rows: {saved.RowsWritten}");
                output.WriteLine($"SQLite batches: {saved.BatchesWritten} (maximum {batchSize} rows per batch)");
                output.WriteLine($"SQLite write time: {saved.Elapsed}");
                output.WriteLine($"Peak process working set after SQLite commit: {saved.PeakWorkingSetBytes / (1024d * 1024):F1} MiB");
                return new AnalysisRunResult(index.HasCompletenessIssues ? 1 : 0, true, index.CreatedAtUtc, index.HasCompletenessIssues);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                output.WriteLine($"[STORAGE FAILED] {ex.Message}");
                return new AnalysisRunResult(1, false, null, index.HasCompletenessIssues, ex.Message);
            }
        }
        return new AnalysisRunResult(index.HasCompletenessIssues ? 1 : 0, false, null, index.HasCompletenessIssues);
    }
}
