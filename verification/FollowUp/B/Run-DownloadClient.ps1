param([Parameter(Mandatory=$true)][string]$Output,[switch]$KeepOnFailure)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$scripts=Join-Path $repo 'verification/PersonalChannels'
. (Join-Path $scripts 'NativeReadyHelpers.ps1')
if(-not $env:PERSONAL_YOUTUBE_TEST_ROOT -or (Test-Path (Join-Path $root 'data/data/youtube-personal')) -or (Test-Path $Output)){throw 'Fresh owned fixture and unused output required'}
$plugin=Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll';$hash=(Get-FileHash $plugin).Hash
Copy-Item (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') (Join-Path $root 'data/plugins/FollowUpBFixture.dll')
$downloadScript=Join-Path $PSScriptRoot 'DownloadClient.py'
$published=@{};$downloads=@{};$processes=[Collections.Generic.List[object]]::new();$failure=$null;$cleanup=$null
function Row($entry){$rows.Add($entry)|Out-Null;if(-not $entry.Pass){throw ('Download-client control failed: '+$entry.Label)}}
function WaitReady {
    $deadline=[DateTime]::UtcNow.AddSeconds(60)
    do{try{Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null;if((Call 'FollowUpB/Gate').Installed){return}}catch{};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
    throw 'Owned server did not become ready'
}
function StartClient($owner,$source,$quality,$cache,$device){
    $username=@($fixture.Users|Where-Object Owner -eq $owner)[0].Name
    $arguments=@('"'+$downloadScript+'"','--server',$base,'--username',$username,'--device-id',$device,'--source',$source,'--quality',$quality,'--cache','"'+$cache+'"','--wait','120')
    $process=Start-Process -FilePath (Get-Command python).Source -ArgumentList $arguments -WindowStyle Hidden -RedirectStandardOutput ($cache+'.stdout.json') -RedirectStandardError ($cache+'.stderr.log') -PassThru
    # Keep the Windows process handle while polling; PowerShell otherwise
    # may lose ExitCode after a short-lived child has already exited.
    $process.Handle|Out-Null
    $processes.Add($process);return $process
}
try{
    & (Join-Path $scripts 'Start-NativeClientFixture.ps1')|Out-Null
    $fixture=Get-Content (Join-Path $scripts 'bin/native-client-state.json') -Raw|ConvertFrom-Json
    Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
    foreach($owner in @('a','b')){
        $u=@($fixture.Users|Where-Object Owner -eq $owner)[0]
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B client controls`",Device=`"Isolated`",DeviceId=`"b-client-control-$owner`",Version=`"1`""} Post @{Username=$u.Name;Pw=''}
        $subjects[$owner]=@{UserId=$u.UserId;Headers=@{'X-Emby-Token'=$login.AccessToken}}
        $policy=(Call "Users/$($u.UserId)").Policy;$policy.EnableAllFolders=$true
        Call "Users/$($u.UserId)/Policy" $admin Post $policy|Out-Null
        Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers Post @{ExpectedRevision=0;Channels=@('UC'+('a'*22))}|Out-Null
        $source=Join-Path (@($fixture.Libraries|Where-Object Owner -eq $owner)[0].Folder) "PrivateNativeVideo_${owner}_client.mp4"
        $published[$owner]=Call 'FollowUpB/Publish' $admin Post @{OwnerUserId=$u.UserId;Source=$source;VideoId=$(if($owner -eq 'a'){'ClientTestA'}else{'ClientTestB'})}
        Row @{Label="$owner original source is attested";Pass=[bool]$published[$owner].ContentProofRecorded}
    }
    $sourceHash=(Get-FileHash $published.a.VideoPath).Hash
    foreach($quality in @('Original','Custom')){
        $cache=Join-Path $root ('download-'+$quality.ToLowerInvariant())
        $device='b-real-client-a-'+$quality.ToLowerInvariant()
        $process=StartClient 'a' $published.a.VideoId $quality $cache $device
        $manifest=Join-Path $cache 'download.json';$deadline=[DateTime]::UtcNow.AddSeconds(20)
        do{if(Test-Path $manifest){break};if($process.HasExited){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
        Row @{Label="$quality client authenticates, registers and queues a real job";Pass=Test-Path $manifest}
        $task=@((Call 'ScheduledTasks')|Where-Object Key -eq 'SyncPrepare')[0]
        if($task.State -ne 'Running'){Call "ScheduledTasks/Running/$($task.Id)" $admin Post|Out-Null}
        $deadline=[DateTime]::UtcNow.AddSeconds(120)
        do{if($process.HasExited){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
        $process.Refresh()
        Row @{Label="$quality real client completes native transfer and acknowledgement";Pass=$process.HasExited -and $process.ExitCode -eq 0}
        $download=Get-Content $manifest -Raw|ConvertFrom-Json
        $file=[IO.Path]::GetFullPath((Join-Path $cache $download.File))
        if(-not $file.StartsWith([IO.Path]::GetFullPath($cache)+[IO.Path]::DirectorySeparatorChar)){throw 'Cache path escaped owned client directory'}
        $valid=$download.Stage -eq 'Cached' -and $download.ReportedTransferred -and $download.Owner -eq $subjects.a.UserId -and (Get-FileHash $file).Hash -eq $download.SHA256
        Row @{Label="$quality client persists exact bytes in an atomic local cache";Pass=$valid -and $(if($quality -eq 'Original'){$download.SHA256 -eq $sourceHash}else{$download.SHA256 -ne $sourceHash});Bytes=$download.Length}
        $probe=& (Join-Path $root 'server/system/ffprobe.exe') -v error -select_streams v:0 -show_entries stream=codec_name -of json $file|ConvertFrom-Json
        Row @{Label="$quality downloaded cache is actual playable video";Pass=$LASTEXITCODE -eq 0 -and @($probe.streams).Count -eq 1 -and $probe.streams[0].codec_name -eq $(if($quality -eq 'Original'){'h264'}else{'mpeg4'});Codec=$probe.streams[0].codec_name}
        Row @{Label="$quality acknowledgement preserves the published original";Pass=(Test-Path $published.a.VideoPath) -and (Get-FileHash $published.a.VideoPath).Hash -eq $sourceHash}
        $r=Request "Sync/Items/Ready?TargetId=$device" $subjects.b.Headers
        Row @{Label="Foreign account cannot poll $quality real-client target";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
        $r=Request "Sync/JobItems/$($download.ItemId)/Transferred" $subjects.b.Headers Post @{}
        Row @{Label="Foreign account cannot acknowledge $quality client job";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
        $downloads[$quality]=@{Cache=$cache;Hash=$download.SHA256;ItemId=$download.ItemId}
    }
    $profile=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers
    Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$profile.Revision}|Out-Null
    Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects.a.UserId}|Out-Null
    foreach($owner in @('a','b')){
        $cache=Join-Path $root ('denied-download-'+$owner)
        $process=StartClient $owner $published.a.VideoId 'Original' $cache ('b-denied-client-'+$owner)
        $deadline=[DateTime]::UtcNow.AddSeconds(15)
        do{if($process.HasExited){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
        Row @{Label="$owner actual client cannot download the retired source";Pass=$process.HasExited -and $process.ExitCode -ne 0 -and -not (Test-Path (Join-Path $cache 'download.json'))}
    }
    & $control -Stop|Out-Null
    foreach($quality in @('Original','Custom')){
        $text=& python $downloadScript --cache $downloads[$quality].Cache --offline
        $read=$text|ConvertFrom-Json
        Row @{Label="$quality client reads its cached video with the native server stopped";Pass=$LASTEXITCODE -eq 0 -and $read.Offline -and $read.Verified -and $read.SHA256 -eq $downloads[$quality].Hash;Bytes=$read.Bytes}
    }
    & $control|Out-Null;WaitReady
    Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
    foreach($quality in @('Original','Custom')){
        $r=Request "Sync/JobItems/$($downloads[$quality].ItemId)/File" $subjects.a.Headers
        Row @{Label="Restart does not restore delivery for retired $quality client file";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
    }
    $completed=$true
}catch{$failure=$_.Exception.GetType().Name;throw}
finally{
    try{
        foreach($process in $processes){if(-not $process.HasExited){Stop-Process -Id $process.Id}}
        if($failure -and $KeepOnFailure){$cleanup=@{RetainedForDiagnosis=$true;ServerStopped=$false}}else{
        foreach($owner in @('a','b')){if($subjects.ContainsKey($owner)){try{
            $p=Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers
            if($p.State -ne 'Deleted'){Call 'YouTubePlugin/MyProfile/Delete' $subjects[$owner].Headers Post @{ExpectedRevision=$p.Revision}|Out-Null}
            Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects[$owner].UserId}|Out-Null
        }catch{}}}
        try{Call 'FollowUpB/Sweep' $admin Post|Out-Null}catch{}
        & (Join-Path $scripts 'Start-NativeClientFixture.ps1') -Stop|Out-Null
        $cleanup=Get-Content (Join-Path $scripts 'bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
        }
    }finally{
        $client.Dispose()
        @{Completed=$completed;ErrorType=$failure;Observations=$rows.ToArray();Cleanup=$cleanup;
          ArtifactMatched=(Get-FileHash $plugin).Hash -eq $hash -and (Get-FileHash (Join-Path $root 'data/plugins/Emby.YouTubePlugin.dll')).Hash -eq $hash;
          Scope='Working verification CLI download client: actual native registration, jobs, Ready polling, disk cache, transfer acknowledgement and offline playback bytes; not an official Emby app'}|ConvertTo-Json -Depth 10|Set-Content $Output -Encoding UTF8
    }
}
Write-Output ('Download client controls='+$rows.Count+'; completed='+$completed)
