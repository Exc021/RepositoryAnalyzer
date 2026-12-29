using RepositoryAnalyzer.Storage;

namespace RepositoryAnalyzer.Integration;

public sealed record McpOptions(string SolutionPath, string DatabasePath, int BatchSize = SqliteWriteOptions.DefaultBatchSize)
{
    public const string Usage = "RepositoryAnalyzer serve --solution <path> --database <path> [--batch-size <1..10000>]";
    public static McpOptions Parse(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || args[i] is not ("--solution" or "--database" or "--batch-size") ||
                string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal) || !values.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException(Usage);
        }
        if (!values.TryGetValue("--solution", out var solution) || !values.TryGetValue("--database", out var database))
            throw new ArgumentException(Usage);
        var cli = new List<string> { solution, "--database", database };
        if (values.TryGetValue("--batch-size", out var size)) cli.AddRange(["--batch-size", size]);
        if (!AnalyzerOptions.TryParse(cli.ToArray(), out var parsed, out var error)) throw new ArgumentException(error);
        if (!File.Exists(parsed!.SolutionPath)) throw new FileNotFoundException("Configured solution not found.", parsed.SolutionPath);
        return new McpOptions(parsed.SolutionPath, parsed.DatabasePath!, parsed.BatchSize);
    }
}
