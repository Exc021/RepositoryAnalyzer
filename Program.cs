using Microsoft.Build.Locator;
using RepositoryAnalyzer.Analysis;
using RepositoryAnalyzer;
using RepositoryAnalyzer.Integration;

if (args.FirstOrDefault() is "serve" or "reindex-worker")
{
    try
    {
        var serverOptions = McpOptions.Parse(args[1..]);
        if (args[0] == "serve") return await McpServerRunner.RunAsync(serverOptions);
        MSBuildLocator.RegisterDefaults();
        return await IndexWorker.RunAsync(serverOptions);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex.Message);
        return ex is ArgumentException or FileNotFoundException ? 2 : 1;
    }
}

if (!AnalyzerOptions.TryParse(args, out var options, out var argumentError))
{
    Console.Error.WriteLine(argumentError);
    Console.WriteLine(AnalyzerOptions.Usage);
    return 2;
}

try
{
    var solutionPath = options!.SolutionPath;
    if (!File.Exists(solutionPath))
    {
        Console.WriteLine($"Solution not found: {solutionPath}");
        return 2;
    }

    // Keep MSBuild-dependent code behind this call boundary. Register before loading it.
    MSBuildLocator.RegisterDefaults();
    Console.WriteLine("MSBuild successfully registered.");

    using var cancellation = new CancellationTokenSource();
    ConsoleCancelEventHandler handler = (_, e) =>
    {
        e.Cancel = true;
        cancellation.Cancel();
    };
    Console.CancelKeyPress += handler;
    try
    {
        return await AnalysisRunner.RunAsync(solutionPath, Console.Out, cancellation.Token, options.DatabasePath, options.BatchSize);
    }
    finally
    {
        Console.CancelKeyPress -= handler;
    }
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Analysis cancelled.");
    return 130;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[ANALYSIS FAILED] {ex.Message}");
    return 1;
}
