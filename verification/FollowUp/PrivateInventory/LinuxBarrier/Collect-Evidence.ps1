$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$scripts=Join-Path $repo 'verification/PersonalChannels'
$isolated=Join-Path $repo 'verification/WatchState/bin/emby-isolated'
$native=Get-Content (Join-Path $scripts 'bin/production-discovery-metadata-source-inventory-protected-results.json') -Raw|ConvertFrom-Json
$component=Get-Content (Join-Path $PSScriptRoot '../bin/Release/net8.0/IMPLEMENTATION-EVIDENCE.json') -Raw|ConvertFrom-Json
$runtime=Get-Content (Join-Path $PSScriptRoot 'CANDIDATE-RUNTIME.json') -Raw|ConvertFrom-Json
$contract=Get-Content (Join-Path $PSScriptRoot 'CONTRACT-EVIDENCE.json') -Raw|ConvertFrom-Json
$cleanup=Get-Content (Join-Path $scripts 'bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
$hash=(Get-FileHash (Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll')).Hash
$nativeHash=(Get-FileHash (Join-Path $isolated 'data/plugins/Emby.YouTubePlugin.dll')).Hash
if(-not $native.Completed -or $native.Observations.Count -ne 119 -or @($native.Observations|Where-Object {$_.PSObject.Properties['IsolationPass'] -and -not $_.IsolationPass}).Count){throw 'Native regression failed'}
if(-not $component.Completed -or $component.Observations.Count -ne 46 -or @($component.Observations|Where-Object {-not $_.Pass}).Count -or -not $component.TestDataGone){throw 'Component regression failed'}
if($hash -ne $nativeHash -or $hash -ne $component.ProductionDLLSHA256 -or $hash -ne $runtime.PluginSHA256){throw 'Candidate DLL identity mismatch'}
if($runtime.NativeSHA256 -ne $contract.LinuxNativeSHA256 -or $runtime.ControllerSHA256 -ne $contract.LinuxControllerSHA256){throw 'Linux contract/runtime identity mismatch'}
$stopped=-not [bool](Get-Process EmbyServer -ErrorAction SilentlyContinue)
$profilesGone=-not (Test-Path (Join-Path $isolated 'data/data/youtube-personal'))
$fixtureGone=-not (Test-Path (Join-Path $isolated 'data/plugins/PersonalChannelsFixture.dll'))
$containers=@(docker container ls -a --format '{{.Names}}')
if($LASTEXITCODE -ne 0){throw 'Container readback failed'}
$containerGone='emby-youtube-linux-source-barrier' -notin $containers -and 'emby-youtube-linux-barrier-contract' -notin $containers
if(-not $stopped -or -not $profilesGone -or -not $fixtureGone -or -not $containerGone -or -not $cleanup.UsersGone -or -not $cleanup.LibrariesGone -or -not $cleanup.MediaGone){throw 'Cleanup readback failed'}
$native|ConvertTo-Json -Depth 18|Set-Content (Join-Path $PSScriptRoot 'WINDOWS-NATIVE-EVIDENCE.json') -Encoding UTF8
$component|ConvertTo-Json -Depth 14|Set-Content (Join-Path $PSScriptRoot 'COMPONENT-EVIDENCE.json') -Encoding UTF8
$source=@('src/Emby/Native/PersonalYouTubeNativeSourceBarrier.cs','src/Emby/Discovery/PersonalYouTubeItemListGate.cs','verification/FollowUp/PrivateInventory/NativeContract/Program.cs','verification/FollowUp/PrivateInventory/LinuxBarrier/Program.cs')|ForEach-Object {
    @{File=$_;SHA256=(Get-FileHash (Join-Path $repo $_)).Hash}
}
@{
    Completed=$true;SourceCommit=(git -C $repo rev-parse HEAD);WorkingTreeCandidate=$true
    DateUtc=[DateTime]::UtcNow.ToString('o');PluginSHA256=$hash;WindowsNativePluginSHA256=$nativeHash
    WindowsNativeObservations=$native.Observations.Count;ComponentObservations=$component.Observations.Count
    LinuxRuntimeObservations=$runtime.Observations.Count;NativeCleanup=$cleanup
    SeparateReadback=@{ServerStopped=$stopped;ProfilesGone=$profilesGone;FixtureGone=$fixtureGone;ProbeContainersGone=$containerGone}
    Source=$source;LilflixChanged=$false;LinuxNativeHttpVerified=$false
    Scope='Exact Linux binary contracts and production Harmony boundary probe; actual Windows native HTTP regression. Linux native DB/HTTP and automatic scope-pair recovery remain open.'
}|ConvertTo-Json -Depth 10|Set-Content (Join-Path $PSScriptRoot 'SUMMARY.json') -Encoding UTF8
Write-Output 'Hashes, completed matrices and separate cleanup readback verified.'
