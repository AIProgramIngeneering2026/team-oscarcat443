param(
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$results = Join-Path $repo ('TestResults/coverage/' + [Guid]::NewGuid().ToString('N'))
$project = Join-Path $repo 'tests/Oscar.Sla.Core.Tests/Oscar.Sla.Core.Tests.csproj'
$settings = Join-Path $repo 'tests/coverage.runsettings'
$arguments = @('test', $project, '--configuration', 'Release', '--collect', 'XPlat Code Coverage',
    '--settings', $settings, '--results-directory', $results)
if ($NoRestore) {
    $arguments += '--no-restore'
}

& dotnet @arguments
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$reports = @(Get-ChildItem -LiteralPath $results -Recurse -Filter 'coverage.cobertura.xml' -File)
if ($reports.Count -ne 1) {
    throw "Expected one Cobertura report in $results, found $($reports.Count)."
}

$report = [xml](Get-Content -LiteralPath $reports[0].FullName -Raw)
$coverage = $report.DocumentElement
if ($coverage.Name -ne 'coverage') {
    throw "Invalid Cobertura report: $($reports[0].FullName)"
}

$minimums = [ordered]@{ lines = 85; branches = 70 }
$belowMinimum = $false
foreach ($metric in $minimums.Keys) {
    $valid = [int]$coverage.GetAttribute("$metric-valid")
    $covered = [int]$coverage.GetAttribute("$metric-covered")
    if ($valid -le 0 -or $covered -lt 0 -or $covered -gt $valid) {
        throw "Invalid Cobertura counters for $metric."
    }

    $actual = 100.0 * $covered / $valid
    $minimum = $minimums[$metric]
    Write-Host ('Core {0} coverage: {1:F2}% ({2}/{3}), minimum {4}%' -f $metric, $actual, $covered, $valid, $minimum)
    if ($actual -lt $minimum) {
        $belowMinimum = $true
    }
}

if ($belowMinimum) {
    throw 'Core coverage is below the required minimum.'
}
