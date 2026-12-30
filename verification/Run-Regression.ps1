# Run from an isolated checkout. All providers use synthetic data.
[CmdletBinding()]
param(
    [string]$DashboardPath,
    [string]$ServerSystem,
    [string]$BaselinePlugin,
    [switch]$IncludeStress,
    [switch]$Quick
)

$ErrorActionPreference = 'Stop'
if ($Quick -and $IncludeStress) { throw 'Choose either quick checks or the full suite with stress tests.' }
if ($DashboardPath) { $DashboardPath = (Resolve-Path -LiteralPath $DashboardPath).Path }
if ($BaselinePlugin) { $BaselinePlugin = (Resolve-Path -LiteralPath $BaselinePlugin).Path }
if ($ServerSystem) { $ServerSystem = (Resolve-Path -LiteralPath $ServerSystem).Path }
Push-Location (Split-Path $PSScriptRoot)
try {
    $out = Join-Path (Get-Location) ('verification/bin/regression-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $out | Out-Null
    Write-Host "Regression results in $out"
    $failed = @()
    $passed = @()
    function Invoke-RegressionStep([string]$Name, [string[]]$Arguments) {
        Write-Host "Running $Name"
        $log = Join-Path $out "$Name.log"
        # Windows PowerShell turns redirected stderr into NativeCommandError.
        # Record that output and use the child process exit code as the verdict.
        $ErrorActionPreference = 'Continue'
        & dotnet @Arguments *> $log
        $ErrorActionPreference = 'Stop'
        if ($LASTEXITCODE -ne 0) {
            Get-Content $log -Tail 15 | Out-Host
            $script:failed += $Name
        } else {
            Get-Content $log -Tail 1 | ForEach-Object { Write-Host $_.Substring(0,[Math]::Min($_.Length,160)) }
            $script:passed += $Name
        }
    }
    function Invoke-ComponentSuite([string]$Project, [string[]]$Parameters = @()) {
        $name = Split-Path $Project -Leaf
        Invoke-RegressionStep $name (@('run','--project',"verification/FollowUp/$Project.csproj",'-c','Release','-p:NuGetAudit=false','--') + $Parameters)
    }
    Invoke-RegressionStep Build @('build','Emby-Youtube-Plugin.sln','-c','Release','-p:NuGetAudit=false','--nologo')
    if ($failed) { throw 'Cannot test a failed build.' }
    $dll = 'bin/Release/net6.0/Emby.YouTubePlugin.dll'
    $hash = (Get-FileHash $dll).Hash
    $watch = @('run','--project','verification/WatchState','-c','Release','--no-build')
    $store = @('run','--project','verification/PersonalYouTubeStore','-c','Release','--no-build')
    Invoke-RegressionStep WatchState $watch
    Invoke-RegressionStep Profiles $store
    Copy-Item verification/PersonalYouTubeStore/bin/results.json "$out/profiles.json"
    if ($DashboardPath) {
        Invoke-RegressionStep WebDetails ($watch + @('--','--details',$DashboardPath,"$out/item.js"))
    } else { Write-Host 'Skipped Emby Web module check (supply -DashboardPath).' }
    if ($BaselinePlugin) {
        $compare = $watch + @('--','--compare',$BaselinePlugin)
        if ($DashboardPath) { $compare += $DashboardPath }
        Invoke-RegressionStep Compatibility $compare
    }
    if ($ServerSystem) {
        & "$PSScriptRoot/Regression/Invoke-EmbySmoke.ps1" -PluginPath $dll -ServerSystem $ServerSystem |
            Set-Content "$out/emby.json" -Encoding UTF8
        $passed += 'EmbyAssemblies'
    }
    if (!$Quick) {
        Invoke-RegressionStep TransferLeases ($store + @('--','--transfer-leases'))
        Copy-Item verification/PersonalYouTubeStore/bin/results.json "$out/leases.json"
        Invoke-ComponentSuite A/Coverage/Coverage
        Invoke-ComponentSuite B/LiveHistory/LiveHistory @("$out/history","$out/history.json")
        Invoke-ComponentSuite B/Outbound/Outbound @("$out/outbound.json")
        Invoke-ComponentSuite B/Provenance/Provenance @("$out/provenance.json")
        Invoke-ComponentSuite PrivateInventory/Probe
        Invoke-ComponentSuite E/E @("$out/recovery")
        Invoke-ComponentSuite F/StoreChecks
        Invoke-ComponentSuite G/Uploads/Uploads
        Invoke-ComponentSuite I/Validation
        Invoke-ComponentSuite J/J @("$out/compatibility.json")
        Invoke-ComponentSuite PrivateInventory/CrashRecovery/CrashRecovery @("$out/crash.json")
        Invoke-ComponentSuite NextFive2/MetadataChecks/MetadataChecks @("$out/metadata.json")
        Invoke-ComponentSuite NextFive2/ScopeChecks/ScopeChecks @("$out/scopes.json")
    }
    if ($IncludeStress) {
        Invoke-ComponentSuite G/Closure/Closure @('--output',"$out/stress.json")
        if ($passed -contains 'Closure') {
            $result = Get-Content -LiteralPath "$out/stress.json" -Raw -Encoding UTF8 | ConvertFrom-Json
            if (!$result.Complete -or !$result.Cleanup.FixtureRemoved -or !$result.Cleanup.AllTrackedProcessesExited -or
                $result.ProductionDLLSHA256 -ne $hash) { throw 'Incomplete stress test, cleanup or mismatched build.' }
        }
    }
    if ((Get-FileHash $dll).Hash -ne $hash) { throw 'Plugin changed during regression.' }
    [pscustomobject]@{PluginSHA256=$hash; Passed=$passed; Failed=$failed; Quick=$Quick.IsPresent; Stress=$IncludeStress.IsPresent; Dashboard=[bool]$DashboardPath; ServerAssemblies=[bool]$ServerSystem; Baseline=[bool]$BaselinePlugin} |
        ConvertTo-Json | Set-Content (Join-Path $out 'summary.json') -Encoding UTF8
    if ($failed) { throw "Regression failed ($($failed -join ', '))" }
    Write-Host "Passed $($passed.Count) steps including build. Plugin SHA256 $hash"
} finally { Pop-Location }
