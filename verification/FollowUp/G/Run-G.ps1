# Run the current synthetic jobs, storage and tool-process checks. Keep the
# historical failure evidence under G/ intact, even on a failed test run.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$folder = Join-Path $PSScriptRoot ('bin/stress-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder | Out-Null
$file = Join-Path $folder 'results.json'
& dotnet run --project (Join-Path $PSScriptRoot 'Closure/Closure.csproj') -c Release -p:NuGetAudit=false -- --output $file
if ($LASTEXITCODE -ne 0) { throw "Storage and queue regressions failed. See $file" }
$report = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
if (!$report.Complete -or !$report.Cleanup.FixtureRemoved -or !$report.Cleanup.AllTrackedProcessesExited) {
    throw "Incomplete stress run or cleanup. See $file"
}
Write-Host "Passed $($report.Observations.Count) checks. Evidence in $file"
