<#
.SYNOPSIS
    Builds the solution and, only if the build succeeded, runs the tests (ADR §223).

.DESCRIPTION
    The inner loop in one command. A build error stops here, so a stale test assembly is never run: `dotnet test --no-build` after a
    failed build silently tests the last good build. By default it runs the fast loop (no Integration or Timing tests, ADR §199);
    -Full runs everything, as CI and the pre-commit check do.

.EXAMPLE
    ./build/check.ps1                     # build, then the fast tests
.EXAMPLE
    ./build/check.ps1 -Full               # build, then every test
.EXAMPLE
    ./build/check.ps1 -Filter "FullyQualifiedName~Totem"
.EXAMPLE
    ./build/check.ps1 -MaxCpu 2           # a loaded machine: fewer build nodes
#>
param(
    [switch]$Full,
    [string]$Filter,
    [int]$MaxCpu = 0
)

$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $build = @('build', 'zenith.sln', '-c', 'Release', '--nologo', '-v', 'q')
    if ($MaxCpu -gt 0) { $build += "-m:$MaxCpu" }
    & dotnet @build
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'Build failed: no tests were run.' -ForegroundColor Red
        exit $LASTEXITCODE
    }

    $test = @('test', 'zenith.sln', '-c', 'Release', '--nologo', '--no-build')
    if ($Filter) { $test += @('--filter', $Filter) }
    elseif (-not $Full) { $test += @('--filter', 'Category!=Integration&Category!=Timing') }
    & dotnet @test
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
