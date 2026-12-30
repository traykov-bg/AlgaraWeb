# Reuse one private artifacts tree for local Codex builds. Ordinary IDE builds are unchanged.
[CmdletBinding()]
param(
    [switch]$Test,
    [string]$TestFilter,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'Temp\Algara-Codex'
if ([IO.Path]::GetPathRoot($root) -ne 'C:\') { throw 'The Algara review folder must be on C:.' }
$props = Join-Path $PSScriptRoot 'CodexBuild.props'
$project = 'Algara.UnitTests\Algara.UnitTests.csproj'
$assembly = Join-Path $root 'bin\Algara.UnitTests\cancellation\Algara.UnitTests.dll'
$results = Join-Path $root 'results'

Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $build = @('build', $project, '-c', 'Cancellation', '--artifacts-path', $root,
        "-p:CustomBeforeMicrosoftCommonProps=$props", '-v:minimal')
    if ($NoRestore) { $build += '--no-restore' }
    & dotnet @build
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }
    if (!(Test-Path -LiteralPath $assembly -PathType Leaf)) { throw "Missing $assembly" }

    if ($Test -or $TestFilter) {
        $tests = @('vstest', $assembly, "--ResultsDirectory:$results")
        if ($TestFilter) { $tests += "--TestCaseFilter:$TestFilter" }
        & dotnet @tests
        if ($LASTEXITCODE -ne 0) { throw "Tests failed ($LASTEXITCODE)." }
    }
}
finally {
    Pop-Location
}
