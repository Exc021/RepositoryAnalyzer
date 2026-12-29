param(
    [Parameter(Mandatory = $true)][string]$SolutionPath,
    [Parameter(Mandatory = $true)][string]$DatabasePath,
    [string]$AnalyzerDll = (Join-Path $PSScriptRoot '../bin/Debug/net10.0/RepositoryAnalyzer.dll'),
    [string]$Name = 'repository-analyzer'
)
$ErrorActionPreference = 'Stop'
$resolvedSolution = [IO.Path]::GetFullPath($SolutionPath)
$resolvedDatabase = [IO.Path]::GetFullPath($DatabasePath)
$resolvedAnalyzer = [IO.Path]::GetFullPath($AnalyzerDll)
if (!(Test-Path -LiteralPath $resolvedSolution -PathType Leaf)) { throw "Solution not found: $resolvedSolution" }
if (!(Test-Path -LiteralPath $resolvedAnalyzer -PathType Leaf)) { throw "Build the analyzer first: $resolvedAnalyzer" }
if ($resolvedSolution -eq $resolvedDatabase) { throw 'Database and solution paths must differ.' }
# Pi merges this named entry into the current working directory's .pi/mcp.json.
# No model/provider or user-level Pi configuration is changed.
& pi mcp add $Name --local --exposure direct -- dotnet $resolvedAnalyzer serve --solution $resolvedSolution --database $resolvedDatabase
if ($LASTEXITCODE -ne 0) { throw 'Pi MCP registration failed.' }
