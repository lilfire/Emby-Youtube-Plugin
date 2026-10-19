# J3: hard-kill the actual isolated Windows Emby while the production worker
# is Buffering through the real yt-dlp. Controlled catalog transport, real
# public upstream media, synthetic accounts. No Lilflix, no Google API.
param([switch]$RequireStagedFile)
$PSScriptRootJ=$PSScriptRoot
. (Join-Path $PSScriptRootJ '../../PersonalChannels/NativeReadyHelpers.ps1')
$fixtureScripts=Join-Path $repository 'verification/PersonalChannels'
$profileRoot=[IO.Path]::GetFullPath((Join-Path $root 'data/data/youtube-personal'))
$bufferRoot=Join-Path $profileRoot 'buffer'
$output=Join-Path $PSScriptRootJ $(if($RequireStagedFile){'WINDOWS-BUFFERING-KILL-STAGED-EVIDENCE.json'}else{'WINDOWS-BUFFERING-KILL-EVIDENCE.json'})
$stage='setup';$workerStarted=$false;$failure=$null;$orphans=@()
if(Get-Process EmbyServer -ErrorAction SilentlyContinue){throw 'An Emby process is active'}
if(Test-Path -LiteralPath $profileRoot){throw 'Buffering kill test requires absent isolated profiles'}
function Row($label,$pass,$values=@{}){ $r=@{Label=$label;Pass=[bool]$pass}+$values; $rows.Add($r); if(-not $pass){throw $label} }
function WaitJob($state,$minutes=3){
    $deadline=[DateTime]::UtcNow.AddMinutes($minutes)
    do{ $job=Call 'YouTubePlugin/MyJob' $subjects.a.Headers; if($job.State -eq $state){return $job}
        if($job.State -eq 'Failed'){throw ('Job failed: '+$job.ErrorCode)}; Start-Sleep -Milliseconds 200 }while([DateTime]::UtcNow -lt $deadline)
    throw ('Job did not reach '+$state)
}
function ToolProcesses(){
    # Only media-tool processes whose command line references this isolated profile root.
    @(Get-CimInstance Win32_Process | Where-Object { $_.Name -in @('yt-dlp.exe','ffmpeg.exe','ffprobe.exe','node.exe') -and $_.CommandLine -and
        $_.CommandLine.Replace('/','\').Contains($profileRoot) })
}
function StageFiles(){ if(Test-Path -LiteralPath $bufferRoot){@(Get-ChildItem -LiteralPath $bufferRoot -Recurse -File -Force)}else{@()} }
function StartServer($beforeBoot){
    & $control|Out-Null
    $deadline=[DateTime]::UtcNow.AddSeconds(40)
    do{try{$guard=Call 'PersonalChannelsFixture/Guard';if($guard.Ready -and $guard.BootId -ne $beforeBoot){break}}catch{};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
    if(-not $guard.Ready -or $guard.BootId -eq $beforeBoot){throw 'Isolated server restart not verified'}
    $mode=Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}
    if($mode.ExperimentalEnabled -or -not $mode.Production.Installed){throw 'Production controls unavailable'}
    $started=Call 'PersonalChannelsFixture/PersonalJobs' $admin Post @{}
    $script:workerStarted=$started.Started
    if(-not $script:workerStarted){throw 'Production worker did not start'}
}
try{
    & (Join-Path $fixtureScripts 'Start-NativeClientFixture.ps1')|Out-Null
    $journal=Get-Content (Join-Path $fixtureScripts 'bin/native-client-state.json') -Raw|ConvertFrom-Json
    foreach($actor in @('a','b')){
        $user=@($journal.Users|Where-Object Owner -eq $actor)[0]
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"J buffering kill`", Device=`"Isolated`", DeviceId=`"j-buffer-$actor`", Version=`"1`""} Post @{Username=$user.Name;Pw=''}
        if($login.User.Id -ne $user.UserId -or $login.User.Policy.IsAdministrator){throw 'Wrong test identity'}
        $subjects[$actor]=@{UserId=$user.UserId;Headers=@{'X-Emby-Token'=$login.AccessToken}}
    }
    $bMedia=@($journal.Files|Where-Object{$_ -like '*PrivateNativeVideo_b_client.mp4'})[0]
    $bHashBefore=(Get-FileHash -LiteralPath $bMedia).Hash
    $mode=Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}
    if($mode.ExperimentalEnabled -or -not $mode.Production.Installed){throw 'Production controls unavailable'}
    $workerStarted=(Call 'PersonalChannelsFixture/PersonalJobs' $admin Post @{}).Started
    $draft=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers Post @{ExpectedRevision=0;Channels=@()}
    $media=Join-Path $profileRoot ('media/'+$subjects.a.UserId+'/'+$draft.CollectionId.Replace('-','')+'/'+$draft.GenerationId.Replace('-',''))
    $journal.Libraries+=@(@{Owner='j-buffer';Name=('YouTube '+$draft.GenerationId.Replace('-',''));LibraryId='';Folder=$media;PlannedRenameName=('YouTube '+$draft.GenerationId.Replace('-',''))})
    $journal|ConvertTo-Json -Depth 12|Set-Content -LiteralPath (Join-Path $fixtureScripts 'bin/native-client-state.json') -Encoding UTF8

    $stage='kill during Buffering'
    $saved=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers Post @{ExpectedRevision=$draft.Revision;Channels=@('UC'+('a'*22));ApiKey='synthetic-alpha-personal-key'}
    $serverPid=[int](Get-Content -LiteralPath (Join-Path $root 'server.pid'))
    $server=Get-Process -Id $serverPid
    if($server.Path -ne [IO.Path]::GetFullPath((Join-Path $root 'server/system/EmbyServer.exe'))){throw 'Refusing to interrupt an unrelated process'}
    $deadline=[DateTime]::UtcNow.AddMinutes(2);$tools=@();$job=$null
    do{
        $job=Call 'YouTubePlugin/MyJob' $subjects.a.Headers
        if($job.State -in @('Ready','Failed')){throw ('Buffering window missed: '+$job.State)}
        if($job.State -eq 'Buffering'){ $tools=@(ToolProcesses); if($tools.Count -and (-not $RequireStagedFile -or @(StageFiles).Count)){break} }
        Start-Sleep -Milliseconds 50
    }while([DateTime]::UtcNow -lt $deadline)
    $stagedAtKill=@(StageFiles)
    Row 'Production job Buffering with live real downloader child' ($job.State -eq 'Buffering' -and $tools.Count -gt 0 -and (-not $RequireStagedFile -or $stagedAtKill.Count)) @{StagedFilesAtKill=$stagedAtKill.Count;StagedNames=@($stagedAtKill|ForEach-Object{[IO.Path]::GetExtension($_.Name)});Tools=@($tools|ForEach-Object Name);ParentIsServer=@($tools|Where-Object ParentProcessId -eq $serverPid).Count -gt 0}
    $beforeBoot=(Call 'PersonalChannelsFixture/Guard').BootId
    Stop-Process -Id $serverPid -Force
    Row 'Isolated EmbyServer hard-killed during Buffering' ($server.WaitForExit(10000))
    $workerStarted=$false
    $afterKill=@(ToolProcesses)
    $rows.Add(@{Label='Media-tool processes alive immediately after server kill';Count=$afterKill.Count;Names=@($afterKill|ForEach-Object Name)})
    $watch=[Diagnostics.Stopwatch]::StartNew()
    while(@(ToolProcesses).Count -and $watch.Elapsed.TotalSeconds -lt 60){Start-Sleep -Milliseconds 250}
    $orphans=@(ToolProcesses)
    $rows.Add(@{Label='Orphaned media-tool processes after 60 s';Count=@($orphans).Count;ExitedWithinSeconds=[Math]::Round($watch.Elapsed.TotalSeconds,1);Requirement='Informational: no process-tree kill exists for hard parent kill'})
    foreach($p in $orphans){ Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue }  # Test cleanup only.
    $staged=@(StageFiles)
    $rows.Add(@{Label='Staging left by killed Buffering';Files=$staged.Count;Bytes=($staged|Measure-Object Length -Sum).Sum})
    Row 'No personal native library published before kill' (-not (Test-Path -LiteralPath $media))

    $stage='restart and recovery'
    & $control -Stop|Out-Null
    StartServer $beforeBoot
    $job=WaitJob 'Ready'
    $profile=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers
    Row 'Recovery republishes same generation after kill (no journal entry yet)' ($profile.GenerationId -eq $saved.GenerationId -and $job.TotalVideos -eq 1 -and $job.LibraryId)
    $left=@(StageFiles)
    Row 'Killed Buffering staging removed after recovery' ($left.Count -eq 0) @{Files=$left.Count}
    $items=Call "Users/$($subjects.a.UserId)/Items?ParentId=$($job.LibraryId)&Recursive=true&IncludeItemTypes=Video" $subjects.a.Headers
    Row 'Exactly one recovered video' ($items.Items.Count -eq 1)
    $video=$items.Items[0].Id
    $own=Request "Videos/$video/stream.mp4?Static=true" $subjects.a.Headers
    $foreign=Request "Videos/$video/stream.mp4?Static=true" $subjects.b.Headers
    Row 'Recovered owner playback and foreign denial' ($own.Status -eq 200 -and $own.Bytes.Length -gt 1000 -and $foreign.Status -eq 404) @{Owner=$own.Status;Foreign=$foreign.Status}
    $foreignViews=Call "Users/$($subjects.b.UserId)/Views" $subjects.b.Headers
    Row 'B views do not disclose recovered A library' ([string]$job.LibraryId -notin @($foreignViews.Items|ForEach-Object Id))
    Row 'B media unchanged' ((Get-FileHash -LiteralPath $bMedia).Hash -eq $bHashBefore)
    $managed=[IO.Path]::GetFullPath((Join-Path $profileRoot 'media'))+'\'
    $personal=@((Call 'Library/VirtualFolders/Query' $admin).Items|Where-Object{$_.Locations.Count -eq 1 -and [IO.Path]::GetFullPath($_.Locations[0]).StartsWith($managed)})
    Row 'Single personal native library after recovery' ($personal.Count -eq 1)

    $stage='profile deletion'
    Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$profile.Revision}|Out-Null
    $deleted=WaitJob 'Deleted'
    $revoked=Request "Videos/$video/stream.mp4?Static=true" $subjects.a.Headers
    Row 'Deletion revokes recovered video' ($deleted.State -eq 'Deleted' -and $revoked.Status -eq 404 -and -not (Test-Path -LiteralPath $media))
    $completed=$true
}catch{$failure=$_.Exception.Message;throw}finally{
    try{
        if($workerStarted){try{Call 'PersonalChannelsFixture/PersonalJobs' $admin Delete|Out-Null}catch{}}
        foreach($p in ToolProcesses){ Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue }
        & (Join-Path $fixtureScripts 'Start-NativeClientFixture.ps1') -Stop|Out-Null
        if(Test-Path -LiteralPath $profileRoot){
            if(-not $profileRoot.StartsWith([IO.Path]::GetFullPath($root)+'\')){throw 'Unsafe profile cleanup'}
            if(@(Get-ChildItem -LiteralPath $profileRoot -Recurse -Force|Where-Object{($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0}).Count){throw 'Link in profile root'}
            [IO.Directory]::Delete($profileRoot,$true)
        }
    }finally{
        $client.Dispose()
        @{Completed=$completed;Failure=$failure;LastStage=$stage;Observations=$rows.ToArray();
          PluginSHA256=(Get-FileHash (Join-Path $root 'data/plugins/Emby.YouTubePlugin.dll') -ErrorAction SilentlyContinue).Hash;
          RepoPluginSHA256=(Get-FileHash (Join-Path $repository 'bin/Release/net6.0/Emby.YouTubePlugin.dll')).Hash;
          EmbyVersion='4.10.1.0';Platform='Windows 10 x64';
          Cleanup=@{ServerStopped=-not (Get-Process EmbyServer -ErrorAction SilentlyContinue);ProfilesRemoved=-not (Test-Path -LiteralPath $profileRoot);ToolProcessesGone=@(ToolProcesses).Count -eq 0};
          Scope='Actual isolated Windows Emby, production JobRuntime/VideoBuffer with real yt-dlp/FFmpeg/Node against a public test video; controlled catalog transport; Stop-Process -Force on EmbyServer during Buffering.'}|ConvertTo-Json -Depth 8|Set-Content $output -Encoding UTF8
    }
}
Write-Output ('Windows buffering kill observations='+$rows.Count)
