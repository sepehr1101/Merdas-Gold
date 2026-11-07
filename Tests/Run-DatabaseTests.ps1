[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($env:MERDAS_TEST_SQL)) {
    throw 'Set MERDAS_TEST_SQL to a SQL Server connection with create-database permission. Tests use isolated temporary databases; do not use application credentials.'
}

$projectPath = Join-Path $PSScriptRoot 'MerdasGold.Tests/MerdasGold.Tests.csproj'
$resultsPath = Join-Path $PSScriptRoot '../artifacts/database-test-results'
& dotnet test $projectPath --filter 'Category=Database' --logger 'trx;LogFileName=database-tests.trx' --results-directory $resultsPath --nologo -m:1 -nodeReuse:false -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw "Database test run failed (exit code $LASTEXITCODE). Check SQL connectivity and the test results." }
