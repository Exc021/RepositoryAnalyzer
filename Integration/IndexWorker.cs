using System.Text.Json;
using RepositoryAnalyzer.Analysis;

namespace RepositoryAnalyzer.Integration;

public sealed record WorkerMessage(string Type, IndexingProgress? Progress = null, AnalysisRunResult? Result = null, string? Error = null);

public static class IndexWorker
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static async Task<int> RunAsync(McpOptions options)
    {
        using var cancellation = new CancellationTokenSource();
        // Console.In can perform synchronous reads even through ReadLineAsync. Keep
        // the control pipe off the analysis thread; process exit ends this listener.
        _ = Task.Run(() => Listen(cancellation));
        try
        {
            var result = await AnalysisRunner.RunDetailedAsync(options.SolutionPath, TextWriter.Synchronized(Console.Error),
                cancellation.Token, options.DatabasePath, options.BatchSize,
                p => Emit(new WorkerMessage("progress", p)));
            Emit(new WorkerMessage("completed", Result: result));
            return result.ExitCode;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Emit(new WorkerMessage("cancelled"));
            return 130;
        }
        catch (Exception ex)
        {
            Emit(new WorkerMessage("failed", Error: ex.Message));
            return 1;
        }
        finally
        {
            // The input listener also ends on parent EOF; do not keep an otherwise completed worker alive.
            await cancellation.CancelAsync();
        }
    }

    private static void Emit(WorkerMessage message) => Console.Out.WriteLine(JsonSerializer.Serialize(message, Json));
    private static void Listen(CancellationTokenSource cancellation)
    {
        try
        {
            var line = Console.In.ReadLine();
            if (line is null || line == "cancel") cancellation.Cancel();
        }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
    }
}
