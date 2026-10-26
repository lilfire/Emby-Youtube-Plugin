param([Parameter(Mandatory=$true)][string]$Output,[string]$LinuxContainer,[switch]$KeepOnFailure)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$scripts=Join-Path $repo 'verification/PersonalChannels'
. (Join-Path $scripts 'NativeReadyHelpers.ps1')
if(-not $env:PERSONAL_YOUTUBE_TEST_ROOT -or (Test-Path (Join-Path $root 'data/data/youtube-personal')) -or (Test-Path $Output)){throw 'Fresh owned fixture and unused evidence path required'}
$plugin=Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll';$hash=(Get-FileHash $plugin).Hash
$installedPlugin=Join-Path $root 'data/plugins/Emby.YouTubePlugin.dll'
if($LinuxContainer){. (Join-Path $PSScriptRoot 'LinuxClientHelpers.ps1')}else{
    Copy-Item (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') (Join-Path $root 'data/plugins/FollowUpBFixture.dll')
}
$published=@{};$peers=@{};$cleanup=$null;$failure=$null;$listenerStarted=$false;$listenerStopped=$false
function Row($entry){$rows.Add($entry)|Out-Null;if(-not $entry.Pass){throw ('Push control failed: '+$entry.Label)}}
function State {Call 'FollowUpB/PushTransport' $admin Post @{Action='State'}}
function BeginProbe($device,$item,$pause=$false){Call 'FollowUpB/PushTransport' $admin Post @{Action='Begin';DeviceId=$device;ItemId=[long]$item;Pause=$pause}|Out-Null}
function StartPaused($device,$item){
    BeginProbe $device $item $true
    $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post,"$base/FollowUpB/PushSend")
    foreach($key in $admin.Keys){$message.Headers.TryAddWithoutValidation($key,[string]$admin[$key])|Out-Null}
    $message.Content=[Net.Http.StringContent]::new((@{DeviceId=$device;ItemId=[long]$item}|ConvertTo-Json),[Text.Encoding]::UTF8,'application/json')
    $task=$client.SendAsync($message)
    $deadline=[DateTime]::UtcNow.AddSeconds(8)
    do{$state=State;if($state.Paused){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
    Row @{Label="$device actual native request pauses before the final production HTTP guard";Pass=[bool]$state.Paused}
    return @{Task=$task;Message=$message;Before=$state;Gate=(Call 'FollowUpB/Events')}
}
function FinishPaused($pending,$label){
    Call 'FollowUpB/PushTransport' $admin Post @{Action='Release'}|Out-Null
    $response=$null
    try{$response=$pending.Task.GetAwaiter().GetResult();$response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()|Out-Null}
    finally{if($response){$response.Dispose()};$pending.Message.Dispose()}
    $state=State;$gate=Call 'FollowUpB/Events'
    Row @{Label=$label;Pass=$state.WireRequests -eq $pending.Before.WireRequests -and $gate.NativePushDenied -gt $pending.Gate.NativePushDenied;Gate=$gate}
}
try{
    if($LinuxContainer){
        Start-BLinuxClients|Out-Null
        $fixture=Get-Content (Join-Path $root 'client-state.json') -Raw|ConvertFrom-Json
    }else{
    & (Join-Path $scripts 'Start-NativeClientFixture.ps1')|Out-Null
    $fixture=Get-Content (Join-Path $scripts 'bin/native-client-state.json') -Raw|ConvertFrom-Json
    }
    Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
    $productionStartup=(Call 'PersonalChannelsFixture/ProductionServiceGate').Installed
    Row @{Label='Production boundaries are ready after removing competing legacy fixture hooks';Pass=[bool]$productionStartup}
    foreach($owner in @('a','b')){
        $u=@($fixture.Users|Where-Object Owner -eq $owner)[0]
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B push control`",Device=`"Isolated`",DeviceId=`"followup-b-control-$owner`",Version=`"1`""} Post @{Username=$u.Name;Pw=''}
        $subjects[$owner]=@{UserId=$u.UserId;Headers=@{'X-Emby-Token'=$login.AccessToken}}
        $policy=(Call "Users/$($u.UserId)").Policy;$policy.EnableAllFolders=$true
        Call "Users/$($u.UserId)/Policy" $admin Post $policy|Out-Null
        Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers Post @{ExpectedRevision=0;Channels=@('UC'+('a'*22))}|Out-Null
        $folder=(@($fixture.Libraries|Where-Object Owner -eq $owner)[0].Folder)
        $source=if($LinuxContainer){$folder+"/PrivateNativeVideo_${owner}_client.mp4"}else{Join-Path $folder "PrivateNativeVideo_${owner}_client.mp4"}
        $published[$owner]=Call 'FollowUpB/Publish' $admin Post @{OwnerUserId=$u.UserId;Source=$source;VideoId=$(if($owner -eq 'a'){'PushVideoA1'}else{'PushVideoB1'})}
        Row @{Label="$owner source attestation";Pass=[bool]$published[$owner].ContentProofRecorded}
    }
    $gate=Call 'FollowUpB/Events' $admin Post @{}
    Row @{Label='Audited native producers and final HTTP transport guard are installed';Pass=[bool]$gate.Installed;Gate=$gate}
    $infra=Call 'FollowUpB/PushTransport' $admin Post @{Action='Start'};$listenerStarted=$infra.Started
    Row @{Label='A task-owned loopback receiver and credential-stripping redirect are active';Pass=$infra.Started -and $infra.HooksInstalled}
    foreach($kind in @('Roku','Firebase','Wns')){foreach($owner in @('a','b')){
        $name=@($fixture.Users|Where-Object Owner -eq $owner)[0].Name
        $device='followup-b-push-'+$kind.ToLowerInvariant()+'-'+$owner
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B native $kind`",Device=`"Isolated`",DeviceId=`"$device`",Version=`"1`""} Post @{Username=$name;Pw=''}
        $headers=@{'X-Emby-Token'=$login.AccessToken}
        $peer=Call 'FollowUpB/PushAttach' $headers Post @{Kind=$kind}
        $peers[$kind+$owner]=@{Device=$device;Headers=$headers}
        Row @{Label="$owner $kind is the real native concrete controller enrolled by its native factory";Pass=$peer.BoundByNativeFactory -and $peer.NativeType -eq "Emby.Server.Implementations.Session.${kind}SessionController";NativeType=$peer.NativeType}
    }}
    $public=@($fixture.Libraries|Where-Object Owner -eq 'b')[0].VideoId
    foreach($kind in @('Roku','Firebase','Wns')){
        $device=$peers[$kind+'a'].Device
        BeginProbe $device $published.a.VideoId;$before=State;$gateBefore=Call 'FollowUpB/Events'
        $sent=Call 'FollowUpB/PushSend' $admin Post @{DeviceId=$device;ItemId=[long]$published.a.VideoId};$after=State;$gate=Call 'FollowUpB/Events'
        Row @{Label="$kind native owner command carries its exact private reference over real native HTTP to the loopback receiver";Pass=$sent.Completed -and $after.MatchingPrivateReferences -gt $before.MatchingPrivateReferences -and $gate.NativePushDispatches -gt $gateBefore.NativePushDispatches;Gate=$gate}
        $device=$peers[$kind+'b'].Device
        BeginProbe $device $published.a.VideoId;$before=State
        Call 'FollowUpB/PushSend' $admin Post @{DeviceId=$device;ItemId=[long]$published.a.VideoId}|Out-Null;$after=State
        Row @{Label="$kind foreign receiver gets neither private nor empty Play activity";Pass=$after.WireRequests -eq $before.WireRequests}
        BeginProbe $device $public;$before=State
        $sent=Call 'FollowUpB/PushSend' $admin Post @{DeviceId=$device;ItemId=[long]$public};$after=State
        Row @{Label="$kind foreign account still receives its public native control";Pass=$sent.Completed -and $after.MatchingPrivateReferences -gt $before.MatchingPrivateReferences}
    }
    foreach($kind in @('Roku','Firebase','Wns')){
        $pending=StartPaused $peers[$kind+'a'].Device $published.a.VideoId
        Call 'FollowUpB/PushTransport' $admin Post @{Action='MutateDestination'}|Out-Null
        FinishPaused $pending "$kind rejects an already constructed request for a different destination despite an unchanged current receiver proof"
    }
    foreach($kind in @('Roku','Firebase','Wns')){
        $pending=StartPaused $peers[$kind+'b'].Device $published.b.VideoId
        $revoke=Call 'FollowUpB/RevokeReceiverCredential' $peers[$kind+'b'].Headers Post @{}
        Row @{Label="$kind exact receiver credential is revoked while native session and account remain";Pass=$revoke.Inactive -and $revoke.SessionRetained -and $revoke.AccountRetained}
        FinishPaused $pending "$kind rechecks the exact revoked credential after its native async producer and before HTTP dispatch"
    }
    $pending=StartPaused $peers['Rokua'].Device $published.a.VideoId
    $p=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers
    Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$p.Revision}|Out-Null
    Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects.a.UserId}|Out-Null
    $active=Request "Users/$($subjects.a.UserId)" $peers['Rokua'].Headers
    Row @{Label='The paused native controller credential remains active after source retirement';Pass=$active.Status -eq 200;Status=$active.Status}
    FinishPaused $pending 'Source retirement after native request construction prevents the private HTTP dispatch'
    $gate=Call 'FollowUpB/Events';$completed=$true
}catch{$failure=$_.Exception.GetType().Name;throw}
finally{
    try{
        try{Call 'FollowUpB/PushTransport' $admin Post @{Action='Release'}|Out-Null}catch{}
        if($failure -and $KeepOnFailure){$cleanup=@{RetainedForDiagnosis=$true;ServerStopped=$false}}
        else{
            if($listenerStarted){try{$stopped=Call 'FollowUpB/PushTransport' $admin Post @{Action='Stop'};$listenerStopped=-not $stopped.Started}catch{}}
            foreach($owner in @('a','b')){if($subjects.ContainsKey($owner)){try{
                $p=Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers
                if($p.State -ne 'Deleted'){Call 'YouTubePlugin/MyProfile/Delete' $subjects[$owner].Headers Post @{ExpectedRevision=$p.Revision}|Out-Null}
                Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects[$owner].UserId}|Out-Null
            }catch{}}}
            if($LinuxContainer){Stop-BLinuxClients|Out-Null}else{& (Join-Path $scripts 'Start-NativeClientFixture.ps1') -Stop|Out-Null}
            $cleanupPath=if($LinuxContainer){Join-Path $root 'client-cleanup.json'}else{Join-Path $scripts 'bin/native-client-cleanup.json'}
        $cleanup=Get-Content $cleanupPath -Raw|ConvertFrom-Json
            $cleanup|Add-Member NoteProperty ListenerStopped $listenerStopped
        }
    }finally{
        $client.Dispose()
        @{Completed=$completed;ErrorType=$failure;Observations=$rows.ToArray();FinalGate=$gate;Cleanup=$cleanup;
          ArtifactMatched=(Get-FileHash $plugin).Hash -eq $hash -and (Get-FileHash $installedPlugin).Hash -eq $hash;
          Scope='Real native Roku/Firebase/WNS factories/controllers, native HTTP over controlled loopback; fake cached vendor authorization, credential-stripped redirects; no vendor cloud or physical-device claim'}|ConvertTo-Json -Depth 12|Set-Content -LiteralPath $Output -Encoding UTF8
    }
}
Write-Output ('Native push controls='+$rows.Count+'; completed='+$completed)
