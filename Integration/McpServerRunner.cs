using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace RepositoryAnalyzer.Integration;

public static class McpServerRunner
{
    public static async Task<int> RunAsync(McpOptions options)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(logging => logging.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<RepositoryQueries>();
        builder.Services.AddSingleton<ReindexService>();
        builder.Services.AddMcpServer().WithStdioServerTransport().WithTools<RepositoryTools>();
        using var host = builder.Build();
        await host.RunAsync();
        return 0;
    }
}
