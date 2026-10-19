$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$scripts=Join-Path $repo 'verification/PersonalChannels'
$isolated=Join-Path $repo 'verification/WatchState/bin/emby-isolated'
if(Get-Process EmbyServer -ErrorAction SilentlyContinue){throw 'An Emby process is active'}
if(Get-NetTCPConnection -LocalPort 18096 -State Listen -ErrorAction SilentlyContinue){throw 'Isolated port is occupied'}
$previous=$env:PERSONAL_YOUTUBE_A_PROBE
$started=[DateTime]::UtcNow
$resultFile=Join-Path $scripts 'bin/production-discovery-protected-results.json'
try{
    $env:PERSONAL_YOUTUBE_A_PROBE=Join-Path $repo 'verification/FollowUp/ItemListGate404/Probe-LoggedIn.ps1'
    & (Join-Path $scripts 'Test-ProductionDiscoveryLists.ps1') -RequireIsolation
}finally{
    $env:PERSONAL_YOUTUBE_A_PROBE=$previous
    $deadline=[DateTime]::UtcNow.AddSeconds(10)
    do{$running=@(Get-Process EmbyServer -ErrorAction SilentlyContinue);if(-not $running.Count){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
    if((Test-Path $resultFile) -and (Get-Item $resultFile).LastWriteTimeUtc -ge $started){
        $result=Get-Content $resultFile -Raw|ConvertFrom-Json
        $cleanup=Get-Content (Join-Path $scripts 'bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
        $evidence=@{
            DateUtc=[DateTime]::UtcNow.ToString('o');SourceCommit=(git -C $repo rev-parse HEAD)
            PluginHash=(Get-FileHash (Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll')).Hash
            NativePluginHash=(Get-FileHash (Join-Path $isolated 'data/plugins/Emby.YouTubePlugin.dll')).Hash
            FixtureHash=(Get-FileHash (Join-Path $scripts 'bin/Release/net6.0/PersonalChannelsFixture.dll')).Hash
            EmbyVersion='4.10.1.0';Platform='Windows';Result=$result
            NativeCleanup=$cleanup;ServerStopped=$running.Count -eq 0
            ProfilesRemoved=-not (Test-Path (Join-Path $isolated 'data/data/youtube-personal'))
            FixtureRemoved=-not (Test-Path (Join-Path $isolated 'data/plugins/PersonalChannelsFixture.dll'))
            Scope='Actual native production Items/Views/Latest, repeated and empty sources, two owners, spoofed subject, persisted profile deletion and restart. Repetition alone is not proof of a native result-cache hit. No Lilflix or Google.'
        }
        $evidence|ConvertTo-Json -Depth 14|Set-Content (Join-Path $PSScriptRoot 'WINDOWS-EVIDENCE.json') -Encoding UTF8
        if(-not $evidence.ServerStopped -or -not $evidence.ProfilesRemoved -or -not $evidence.FixtureRemoved -or
            -not $cleanup.UsersGone -or -not $cleanup.LibrariesGone -or -not $cleanup.MediaGone -or
            $evidence.PluginHash -ne $evidence.NativePluginHash){throw 'Evidence readback failed: cleanup or loaded DLL hash'}
    }
}

