using Microsoft.Build.Locator;
using RepositoryAnalyzer.Tests;

MSBuildLocator.RegisterDefaults();
return await TestSuite.RunAsync(args);
