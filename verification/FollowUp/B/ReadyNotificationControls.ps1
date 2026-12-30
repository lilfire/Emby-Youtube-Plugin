# Sourced by Run-EventsCore: actual native producer plus controlled empty
# activity, paired with owner Ready jobs and an unchanged working B owner.
function Invoke-BReadyNotifications {
    $script:readyWsJobs=@{}
    foreach($owner in @('a','b')){
        $headers=@{'X-Emby-Token'=$wsSubjects[$owner].Token}
        Call 'Sessions/Capabilities/Full' $headers Post @{Id=$wsSubjects[$owner].SessionId;SupportsSync=$true;PlayableMediaTypes=@('Video')}|Out-Null
        $created=Call 'Sync/Jobs' $headers Post @{TargetId="followup-b-ws-$owner";ItemIds=@($published[$owner].VideoId);UserId=$subjects[$owner].UserId;Quality='Original'}
        $script:readyWsJobs[$owner]=[string]$(if($created.Job){$created.Job.Id}else{$created.Id})
    }
    $deadline=[DateTime]::UtcNow.AddSeconds(90)
    do{
        $native=Call 'FollowUpB/SyncJobs'
        $ready=@($native|Where-Object{[string]$_.Id -in @($script:readyWsJobs.Values) -and @($_.Items|Where-Object Status -eq 'ReadyToTransfer').Count -eq 1})
        if($ready.Count -eq 2){break};Start-Sleep -Milliseconds 150
    }while([DateTime]::UtcNow -lt $deadline)
    Row @{Label='Both native WebSocket devices have actual private Ready jobs';Pass=$ready.Count -eq 2}
    $starts=@{}
    foreach($owner in @('a','b')){$starts[$owner]=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$owner").Messages).Count}
    $notification=@((Call 'ScheduledTasks')|Where-Object Key -eq 'SyncDownloadNotification')[0]
    Call "ScheduledTasks/Running/$($notification.Id)" $admin Post|Out-Null
    $deadline=[DateTime]::UtcNow.AddSeconds(15)
    do{
        $delivered=@('a','b'|Where-Object{@((Call "FollowUpB/Recorder?DeviceId=followup-b-$_").Messages|Select-Object -Skip $starts[$_]|Where-Object{$_.StartsWith("SyncItemsReady`n")}).Count -gt 0})
        if($delivered.Count -eq 2){break};Start-Sleep -Milliseconds 100
    }while([DateTime]::UtcNow -lt $deadline)
    foreach($owner in @('a','b')){
        Row @{Label="$owner receives the real native empty Ready notification on its bound recorder";Pass=$owner -in $delivered;Probe=(Call "FollowUpB/ReadyProbe?DeviceId=followup-b-$owner");Task=@((Call 'ScheduledTasks')|Where-Object Key -eq 'SyncDownloadNotification')[0]}
        $message=WaitSocket $sockets[$owner] {param($m) $m.MessageType -eq 'SyncItemsReady'}
        Row @{Label="$owner receives the real native empty Ready notification through the WebSocket writer";Pass=$message -and $message.Data -eq ''}
    }
    # A UI admin has no Ready target/job. Force the same native device send,
    # then a public marker: the empty activity must not reach its socket.
    Call 'FollowUpB/EmitReady' $admin Post @{DeviceId='followup-b-ws-admin'}|Out-Null
    $stamp=[guid]::NewGuid().ToString();$script:readyAdminLeak=$false
    Call 'FollowUpB/AdminControl' $admin Post @{Stamp=$stamp}|Out-Null
    $marker=WaitSocket $sockets.admin {param($m) if($m.MessageType -eq 'SyncItemsReady'){$script:readyAdminLeak=$true};$m.MessageType -eq 'BPublicControl' -and $m.Data.Stamp -eq $stamp}
    Row @{Label='An authenticated admin with no Ready job gets a public marker and no empty Ready activity';Pass=$marker -and -not $script:readyAdminLeak}
}
function Invoke-BReadyRetirement {
    # Drain A's socket through a positive public fence before retirement.
    $stamp=[guid]::NewGuid().ToString()
    Call 'FollowUpB/Emit' $admin Post @{UserIds=@($subjects.a.UserId);ItemIds=@();Stamp=$stamp;Public=$true}|Out-Null
    $fence=WaitSocket $sockets.a {param($m) $m.MessageType -eq 'BPublicControl' -and $m.Data.Stamp -eq $stamp}
    Row @{Label='The active A Ready socket reaches a public fence before source retirement';Pass=[bool]$fence}
    $p=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers
    Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$p.Revision}|Out-Null
    Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects.a.UserId}|Out-Null
    $start=@((Call 'FollowUpB/Recorder?DeviceId=followup-b-a').Messages).Count
    foreach($device in @('followup-b-a','followup-b-ws-a')){Call 'FollowUpB/EmitReady' $admin Post @{DeviceId=$device}|Out-Null}
    $stamp=[guid]::NewGuid().ToString();$script:retiredReadyLeak=$false
    Call 'FollowUpB/Emit' $admin Post @{UserIds=@($subjects.a.UserId);ItemIds=@();Stamp=$stamp;Public=$true}|Out-Null
    $marker=WaitSocket $sockets.a {param($m) if($m.MessageType -eq 'SyncItemsReady'){$script:retiredReadyLeak=$true};$m.MessageType -eq 'BPublicControl' -and $m.Data.Stamp -eq $stamp}
    $messages=@((Call 'FollowUpB/Recorder?DeviceId=followup-b-a').Messages|Select-Object -Skip $start)
    Row @{Label='Retired source cannot produce empty Ready activity on the still authenticated recorder';Pass=@($messages|Where-Object{$_.StartsWith("SyncItemsReady`n")}).Count -eq 0 -and @($messages|Where-Object{$_.Contains($stamp)}).Count -eq 1}
    Row @{Label='Retired source cannot produce empty Ready activity on the still authenticated WebSocket';Pass=$marker -and -not $script:retiredReadyLeak}
    $bName=@($fixture.Users|Where-Object Owner -eq 'b')[0].Name
    $empty=Call 'Users/AuthenticateByName' @{Authorization='MediaBrowser Client="B Ready empty device",Device="Isolated",DeviceId="followup-b-empty-b",Version="1"'} Post @{Username=$bName;Pw=''}
    $emptyHeaders=@{'X-Emby-Token'=$empty.AccessToken}
    Call 'Sessions/Capabilities/Full' $emptyHeaders Post @{Id=$empty.SessionInfo.Id;SupportsSync=$true;PlayableMediaTypes=@('Video')}|Out-Null
    Call 'FollowUpB/Recorder' $admin Post @{DeviceId='followup-b-empty-b'}|Out-Null
    Row @{Label='A second real B device without a job binds its own native receiver credential';Pass=[bool](Call 'FollowUpB/BindRecorder' $emptyHeaders Post @{DeviceId='followup-b-empty-b'}).Bound}
    Call 'FollowUpB/EmitReady' $admin Post @{DeviceId='followup-b-empty-b'}|Out-Null
    Call 'FollowUpB/EmitReady' $admin Post @{DeviceId='followup-b-ws-b'}|Out-Null
    $message=WaitSocket $sockets.b {param($m) $m.MessageType -eq 'SyncItemsReady'}
    $stamp=[guid]::NewGuid().ToString()
    Call 'FollowUpB/Emit' $admin Post @{UserIds=@($subjects.b.UserId);ItemIds=@();Stamp=$stamp;Public=$true}|Out-Null
    $messages=@((Call 'FollowUpB/Recorder?DeviceId=followup-b-empty-b').Messages)
    Row @{Label='The remaining B Ready job still notifies its exact WebSocket device';Pass=[bool]$message}
    Row @{Label='A B device with no remaining Ready item gets a public marker without borrowing another B device readiness';Pass=@($messages|Where-Object{$_.StartsWith("SyncItemsReady`n")}).Count -eq 0 -and @($messages|Where-Object{$_.Contains($stamp)}).Count -eq 1}
    Call 'FollowUpB/Recorder?DeviceId=followup-b-empty-b' $admin Delete|Out-Null
}
