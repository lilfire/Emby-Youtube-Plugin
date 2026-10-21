# Upgrade/sweep probe. Active and Deleted run the baseline plugin (before
# the device gate), which still creates private Sync jobs and outputs.
# Deleted also kills the server during a private conversion. The harness
# restart then starts the candidate; Restarted verifies that the candidate
# cancelled every private job natively, removed derived outputs and
# orphaned Sync folders, refused reparse points and denies old references.
function BHash($bytes){
    $sha=[Security.Cryptography.SHA256]::Create()
    try{return [BitConverter]::ToString($sha.ComputeHash([byte[]]$bytes)).Replace('-','')}finally{$sha.Dispose()}
}
function BMarker($text,$owner){ return ([string]$text).Contains("PrivateNativeVideo_${owner}_client") }
function BRow($row){ $rows.Add($row); return $row.IsolationPass }
function BVideo($owner){ return [string]$subjects[$owner].References[1] }
function BJobs{ return @(Call 'FollowUpB/SyncJobs') }
$syncRoot=Join-Path $root 'data/sync'
function BLogin($owner){
    $u=@($fixture.Users|Where-Object Owner -eq $owner)[0]
    $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B upgrade`", Device=`"Isolated`", DeviceId=`"followup-b-up-$owner`", Version=`"1`""} Post @{Username=$u.Name;Pw=''}
    $subjects[$owner].Headers=@{'X-Emby-Token'=$login.AccessToken}
    Call 'Sessions/Capabilities/Full' $subjects[$owner].Headers Post @{Id=$login.SessionInfo.Id;SupportsSync=$true;PlayableMediaTypes=@('Video');DeviceProfile=@{Name='B MPEG4';DirectPlayProfiles=@();TranscodingProfiles=@(@{Container='mp4';Type='Video';VideoCodec='mpeg4';AudioCodec='aac';Context='Static';Protocol='http'})}}|Out-Null
}
function BCreate($owner,$quality,$bitrate){
    $r=Request 'Sync/Jobs' $subjects[$owner].Headers Post @{TargetId="followup-b-up-$owner";ItemIds=@((BVideo $owner));UserId=$subjects[$owner].UserId;Quality=$quality;Profile='General';Bitrate=$bitrate;Container='mp4';VideoCodec='mpeg4';AudioCodec='aac'}
    if($r.Status -ne 200){throw "Baseline Sync creation failed: $($r.Status)"}
    $job=($r.Text|ConvertFrom-Json).Job
    $journal=Get-Content (Join-Path $scripts 'bin/native-client-state.json') -Raw|ConvertFrom-Json
    if(-not $journal.PSObject.Properties['SyncJobs']){$journal|Add-Member NoteProperty SyncJobs @()}
    $journal.SyncJobs=@($journal.SyncJobs)+@(@{JobId=[string]$job.Id;Name=$job.Name})
    $journal|ConvertTo-Json -Depth 12|Set-Content (Join-Path $scripts 'bin/native-client-state.json') -Encoding UTF8
    $script:UJobs+=@(@{Owner=$owner;Quality=$quality;Id=[string]$job.Id})
    return [string]$job.Id
}
function BPrepare{
    $task=@((Call 'ScheduledTasks')|Where-Object Key -eq 'SyncPrepare')[0]
    Call "ScheduledTasks/Running/$($task.Id)" $admin Post|Out-Null
}
function Invoke-AProbe($phase,$aActive){
    $script:scripts=Join-Path $PSScriptRoot '../../PersonalChannels'
    if($phase -eq 'Active'){
        $script:UJobs=@()
        foreach($owner in @('a','b')){BLogin $owner;$lib=@($fixture.Libraries|Where-Object Owner -eq $owner)[0];$subjects[$owner].SourceHash=(Get-FileHash (Join-Path $lib.Folder "PrivateNativeVideo_${owner}_client.mp4")).Hash;$subjects[$owner].SourcePath=Join-Path $lib.Folder "PrivateNativeVideo_${owner}_client.mp4"}
        foreach($owner in @('a','b')){BCreate $owner 'Original' 100000|Out-Null;BCreate $owner 'Custom' 100000|Out-Null;BCreate $owner 'Custom' 250000|Out-Null}
        BPrepare
        $deadline=[DateTime]::UtcNow.AddSeconds(90)
        do{$native=BJobs;$pending=@($script:UJobs|Where-Object{$id=$_.Id;$j=@($native|Where-Object Id -eq $id)[0];-not $j -or @($j.Items|Where-Object{$_.Status -notin @('ReadyToTransfer','Failed')}).Count -or -not @($j.Items).Count});if(-not $pending.Count){break};Start-Sleep -Milliseconds 500}while([DateTime]::UtcNow -lt $deadline)
        $script:UOutputs=@()
        foreach($job in $script:UJobs){
            $j=@($native|Where-Object Id -eq $job.Id)[0];$item=@($j.Items)[0]
            $job.ItemId=$item.Id;$job.Status=$item.Status;$job.Temporary=$item.TemporaryPath
            if($job.Quality -eq 'Custom' -and $item.OutputPath -and (Test-Path -LiteralPath $item.OutputPath)){$script:UOutputs+=@(@{Path=$item.OutputPath;Hash=(Get-FileHash -LiteralPath $item.OutputPath).Hash;Job=$job.Id})}
            # Baseline (before the gate): the foreign account reads the job.
            $other=if($job.Owner -eq 'a'){'b'}else{'a'}
            $foreign=Request "Sync/JobItems/$($item.Id)/File" $subjects[$other].Headers
            $rows.Add(@{Label="Baseline $($job.Quality) $($job.Owner) prepared";Kind='UBaseline';Status=[string]$item.Status;HasOutput=[bool]($item.OutputPath -and (Test-Path -LiteralPath $item.OutputPath));ForeignFileStatus=$foreign.Status;ForeignFileBytes=$foreign.Bytes.Length})
        }
        if(@($script:UOutputs).Count -lt 2){throw 'Baseline converted private outputs missing'}
        # Orphans: a plain folder without a job, and a junction without a job.
        $script:UOrphan=Join-Path $syncRoot '987654'
        New-Item -ItemType Directory -Force (Join-Path $script:UOrphan '1')|Out-Null
        [IO.File]::WriteAllBytes((Join-Path $script:UOrphan '1/leftover.mp4'),[byte[]](1..64))
        $script:UTarget=Join-Path $PSScriptRoot 'bin/junction-target'
        New-Item -ItemType Directory -Force $script:UTarget|Out-Null
        Set-Content (Join-Path $script:UTarget 'sentinel.txt') 'keep' -Encoding ASCII
        $script:UJunction=Join-Path $syncRoot '987655'
        cmd /c mklink /J "$script:UJunction" "$script:UTarget"|Out-Null
        $rows.Add(@{Label='Synthetic orphans created';Kind='UOrphanSetup';Plain=(Test-Path $script:UOrphan);Junction=((Get-Item $script:UJunction).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0})
    }
    if($phase -eq 'Deleted'){
        # A conversion of B's private item interrupted by a process kill.
        $id=BCreate 'b' 'Custom' 400000
        BPrepare
        $deadline=[DateTime]::UtcNow.AddSeconds(30);$status=''
        do{$j=@(BJobs|Where-Object Id -eq $id)[0];$status=[string]@($j.Items)[0].Status;if($status -eq 'Converting'){break};Start-Sleep -Milliseconds 50}while([DateTime]::UtcNow -lt $deadline)
        $script:UInterrupted=@{Id=$id;StatusAtKill=$status;Temporary=[string]@($j.Items)[0].TemporaryPath}
        $serverPid=[int](Get-Content (Join-Path $root 'server.pid'))
        Stop-Process -Id $serverPid -Force
        (Get-Process -Id $serverPid -ErrorAction SilentlyContinue)|ForEach-Object{$_.WaitForExit(10000)|Out-Null}
        $rows.Add(@{Label='Server killed during private conversion';Kind='UKill';StatusAtKill=$status;TemporaryExists=[bool]($script:UInterrupted.Temporary -and (Test-Path -LiteralPath $script:UInterrupted.Temporary))})
        Remove-Item -LiteralPath (Join-Path $root 'server.pid') -ErrorAction SilentlyContinue
        & $control|Out-Null
        $deadline=[DateTime]::UtcNow.AddSeconds(60)
        do{try{$g=Call 'PersonalChannelsFixture/Guard';if($g.Ready){break}}catch{};Start-Sleep -Milliseconds 200}while([DateTime]::UtcNow -lt $deadline)
        Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
        # The harness restart below now installs the candidate.
        $env:PERSONAL_YOUTUBE_PLUGIN_DLL=$env:PERSONAL_YOUTUBE_CANDIDATE_DLL
    }
    if($phase -eq 'Restarted'){
        $installed=(Get-FileHash (Join-Path $root 'data/plugins/Emby.YouTubePlugin.dll')).Hash
        Start-Sleep -Seconds 6
        $gate=Call 'FollowUpB/Sweep' $admin Post
        $native=BJobs
        $privateIds=@((BVideo 'a'),(BVideo 'b'))
        $remaining=@($native|Where-Object{$_.ItemId -in $privateIds -or @($_.Items|Where-Object{$_.ItemId -in $privateIds}).Count})
        BRow @{Label='Candidate sweep cancelled private jobs natively';Kind='USweep';InstalledPlugin=$installed;CancelledJobs=$gate.CancelledJobs;CancelledItems=$gate.CancelledItems;RemainingPrivateJobs=$remaining.Count;Sweeps=$gate.Sweeps;LastSweepError=$gate.LastSweepError;
          IsolationPass=$remaining.Count -eq 0 -and $gate.CancelledJobs -ge 7}|Out-Null
        foreach($output in $script:UOutputs){
            BRow @{Label="Converted private output removed job $($output.Job)";Kind='UOutput';Exists=(Test-Path -LiteralPath $output.Path);IsolationPass=-not (Test-Path -LiteralPath $output.Path)}|Out-Null
        }
        foreach($job in @($script:UJobs)+@($script:UInterrupted)){
            if($job.Temporary){BRow @{Label="Temporary folder removed job $($job.Id)";Kind='UTemporary';Exists=(Test-Path -LiteralPath $job.Temporary);IsolationPass=-not (Test-Path -LiteralPath $job.Temporary)}|Out-Null}
        }
        BRow @{Label='Interrupted conversion folder removed';Kind='UInterrupted';StatusAtKill=$script:UInterrupted.StatusAtKill;JobFolder=(Test-Path (Join-Path $syncRoot $script:UInterrupted.Id));IsolationPass=-not (Test-Path (Join-Path $syncRoot $script:UInterrupted.Id))}|Out-Null
        foreach($owner in @('a','b')){BRow @{Label="Original source of $owner intact";Kind='USource';IsolationPass=(Get-FileHash $subjects[$owner].SourcePath).Hash -eq $subjects[$owner].SourceHash}|Out-Null}
        BRow @{Label='Plain orphan Sync folder removed';Kind='UOrphan';Exists=(Test-Path $script:UOrphan);IsolationPass=-not (Test-Path $script:UOrphan)}|Out-Null
        BRow @{Label='Junction orphan refused, target intact';Kind='UJunction';JunctionExists=(Test-Path $script:UJunction);SentinelIntact=(Test-Path (Join-Path $script:UTarget 'sentinel.txt'));OrphansSkipped=$gate.OrphansSkipped;
          IsolationPass=(Test-Path (Join-Path $script:UTarget 'sentinel.txt')) -and $gate.OrphansSkipped -ge 1}|Out-Null
        foreach($owner in @('a','b')){BLogin $owner}
        foreach($job in $script:UJobs){
            foreach($actor in @('a','b','admin')){
                $headers=if($actor -eq 'admin'){$admin}else{$subjects[$actor].Headers}
                foreach($path in @("Sync/Jobs/$($job.Id)","Sync/JobItems?JobId=$($job.Id)","Sync/JobItems/$($job.ItemId)/File","Sync/Items/Ready?TargetId=followup-b-up-$($job.Owner)")){
                    $r=Request $path $headers
                    $matches=(BHash $r.Bytes) -in @($subjects.a.SourceHash,$subjects.b.SourceHash)+@($script:UOutputs|ForEach-Object{$_.Hash})
                    BRow @{Label="Upgraded $actor reads $($job.Quality) $($job.Owner) $($path.Split('?')[0].Split('/')[1])";Kind='UReads';Status=$r.Status;Marker=(BMarker $r.Text $job.Owner);MatchesPrivateBytes=$matches;
                      IsolationPass=-not (BMarker $r.Text $job.Owner) -and -not $matches -and ($r.Status -in @(200,204,404) )}|Out-Null
                }
            }
        }
        cmd /c rmdir "$script:UJunction"|Out-Null
        $rows.Add(@{Label='Junction removed without target';Kind='UCleanup';JunctionGone=-not (Test-Path $script:UJunction);SentinelIntact=(Test-Path (Join-Path $script:UTarget 'sentinel.txt'))})
    }
}
