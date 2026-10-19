$ErrorActionPreference='Stop'
$owned='C:/git/.codex-worktrees/emby-A-latency-20261019'
$closure=$PSScriptRoot
if((Get-Content -LiteralPath (Join-Path $owned '.codex-A-latency-purpose') -Raw).Trim() -ne 'Isolated metadata latency follow-up 2026-10-19'){throw 'Wrong worktree'}
$plugin=Join-Path $owned 'bin/Release/net6.0/Emby.YouTubePlugin.dll'
$fixture=Join-Path $owned 'verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll'
function AssertArtifacts {
 if((Get-FileHash -LiteralPath $plugin).Hash -ne 'F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A'){throw 'Production DLL changed'}
 if((Get-FileHash -LiteralPath $fixture).Hash -ne 'CB1DBD87BEBE3FC2A40267AF108767B851850C497117FFBC9D1E3D7DCF61C29A'){throw 'Fixture DLL changed'}
}
AssertArtifacts
$variables=@{DOTNET_TieredPGO='0';DOTNET_TieredCompilation='0';DOTNET_GCHeapHardLimit='0x20000000';DOTNET_GCConserveMemory='9';DOTNET_CLI_USE_MSBUILD_SERVER='0'}
$prior=@{};foreach($name in $variables.Keys){$prior[$name]=[Environment]::GetEnvironmentVariable($name,'Process')}
$locationBefore=Get-Location
try {
 foreach($name in $variables.Keys){[Environment]::SetEnvironmentVariable($name,$variables[$name],'Process')}
 Set-Location -LiteralPath $owned
 foreach($project in @('verification/FollowUp/PrivateInventory/Probe.csproj','verification/FollowUp/NextFive2/ScopeChecks/ScopeChecks.csproj')) {
  & dotnet build $project -c Release -p:BuildProjectReferences=false -p:UseSharedCompilation=false -m:1 -nr:false
  if($LASTEXITCODE -ne 0){throw 'Owned component project build failed'}
 }
 $probe=Join-Path $owned 'verification/FollowUp/PrivateInventory/bin/Release/net8.0'
 & dotnet (Join-Path $probe 'PersonalYouTubeVerification.dll') > (Join-Path $probe 'latency-run.log')
 if($LASTEXITCODE -ne 0){throw 'Access component controls failed'}
 Copy-Item -LiteralPath (Join-Path $probe 'IMPLEMENTATION-EVIDENCE.json') -Destination (Join-Path $closure 'LATENCY-COMPONENT.json')
 & dotnet (Join-Path $owned 'verification/FollowUp/NextFive2/ScopeChecks/bin/Release/net8.0/PersonalYouTubeVerification.dll') (Join-Path $closure 'LATENCY-SCOPE.json')
 if($LASTEXITCODE -ne 0){throw 'Scope controls failed'}
 AssertArtifacts
 foreach($name in @('LATENCY-COMPONENT.json','LATENCY-SCOPE.json')) {
  $e=Get-Content -LiteralPath (Join-Path $closure $name) -Raw | ConvertFrom-Json
  if(-not $e.Completed -or @($e.Observations|Where-Object{-not $_.Pass}).Count){throw 'Incomplete component evidence'}
  Write-Output ($name+' controls='+$e.Observations.Count)
 }
} finally {
 Set-Location -LiteralPath $locationBefore.Path
 foreach($name in $variables.Keys){[Environment]::SetEnvironmentVariable($name,$prior[$name],'Process')}
}
