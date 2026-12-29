using System.Globalization;
using RepositoryAnalyzer.Storage;

namespace RepositoryAnalyzer;

public sealed record AnalyzerOptions(string SolutionPath, string? DatabasePath, int BatchSize)
{
    public const string Usage = "Usage: RepositoryAnalyzer <solution-path> [--database <path>] [--batch-size <1..10000>]";

    public static bool TryParse(string[] args, out AnalyzerOptions? options, out string? error)
    {
        options = null;
        error = null;
        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]) || args[0].StartsWith("--", StringComparison.Ordinal))
        {
            error = "A solution path is required.";
            return false;
        }
        string? database = null;
        int? batch = null;
        for (var i = 1; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                error = $"Missing value for {args[i]}.";
                return false;
            }
            switch (args[i])
            {
                case "--database" when database is null:
                    database = args[i + 1];
                    break;
                case "--batch-size" when batch is null:
                    if (!int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                        value is < 1 or > SqliteWriteOptions.MaximumBatchSize)
                    {
                        error = $"Batch size must be between 1 and {SqliteWriteOptions.MaximumBatchSize}.";
                        return false;
                    }
                    batch = value;
                    break;
                default:
                    error = $"Unknown or repeated option: {args[i]}.";
                    return false;
            }
        }
        if (batch is not null && database is null)
        {
            error = "--batch-size requires --database.";
            return false;
        }
        try
        {
            var solution = Path.GetFullPath(args[0]);
            database = database is null ? null : Path.GetFullPath(database);
            if (string.Equals(solution, database, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                error = "The database path must differ from the solution path.";
                return false;
            }
            options = new AnalyzerOptions(solution, database, batch ?? SqliteWriteOptions.DefaultBatchSize);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = ex.Message;
            return false;
        }
    }
}
