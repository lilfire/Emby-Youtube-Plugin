# Chapter B follow-up probe. Runs in the production fixture scope of
# Test-ProductionDiscoveryLists.ps1 (Active, Deleted, Restarted). Support
# model under test: private content is not offered through Sync, live
# streams, server-wide notifications or DLNA; messages are filtered per
# recipient. Every negative row has a paired positive control in the same
# run (owner/own message, or the public A source in -PublicMetadataA runs).
# Raw bodies and credentials stay in memory; rows keep sanitized fields.
function BHash($bytes){
    $sha=[Security.Cryptography.SHA256]::Create()
    try{return [BitConverter]::ToString($sha.ComputeHash([byte[]]$bytes)).Replace('-','')}finally{$sha.Dispose()}
}
function BMarker($text,$owner){ return ([string]$text).Contains("PrivateNativeVideo_${owner}_client") }
function BOwn($actor,$owner,$aActive){ return $actor -eq $owner -and ($owner -ne 'a' -or $aActive -or $PublicMetadataA) }
function BPublic($owner){ return $owner -eq 'a' -and [bool]$PublicMetadataA }
function BRow($row){ $rows.Add($row); return $row.IsolationPass }
function BDenied($r,$owner){ return $r.Status -in @(401,403,404) -and -not (BMarker $r.Text $owner) -and -not $r.PrivateAHeader -and -not $r.PrivateBHeader }
function BJobs{ return @(Call 'FollowUpB/SyncJobs') }
function BStep($text){ try{ Add-Content -LiteralPath (Join-Path $PSScriptRoot 'bin/progress.log') -Value ((Get-Date).ToString('HH:mm:ss')+' '+$text) }catch{} }
function BOther($o){ if($o -eq 'a'){'b'}else{'a'} }
function BVideo($owner){ return [string]$subjects[$owner].References[1] }

function BSocketOpen($token,$device){
    $socket=[Net.WebSockets.ClientWebSocket]::new()
    $cts=[Threading.CancellationTokenSource]::new(5000)
    try{$socket.ConnectAsync([uri]($base.Replace('http:','ws:')+'/embywebsocket?api_key='+[uri]::EscapeDataString($token)+'&deviceId='+$device),$cts.Token).GetAwaiter().GetResult()|Out-Null}finally{$cts.Dispose()}
    return $socket
}
function BSocketSend($socket,$text){
    $bytes=[Text.Encoding]::UTF8.GetBytes($text)
    $socket.SendAsync([ArraySegment[byte]]::new($bytes),[Net.WebSockets.WebSocketMessageType]::Text,$true,[Threading.CancellationToken]::None).GetAwaiter().GetResult()|Out-Null
}
# Reads messages until $match returns true or the timeout ends. Returns the
# matching message object or $null. All raw messages stay in memory.
function BSocketWait($socket,$seconds,[scriptblock]$match){
    $cts=[Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds($seconds))
    $buffer=New-Object byte[] 262144
    try{
        while(-not $cts.IsCancellationRequested){
            $memory=[IO.MemoryStream]::new()
            try{
                do{$frame=$socket.ReceiveAsync([ArraySegment[byte]]::new($buffer),$cts.Token).GetAwaiter().GetResult();$memory.Write($buffer,0,$frame.Count)}while(-not $frame.EndOfMessage)
                $text=[Text.Encoding]::UTF8.GetString($memory.ToArray())
            }finally{$memory.Dispose()}
            $message=$null;try{$message=$text|ConvertFrom-Json}catch{}
            if($message -and (& $match $message $text)){return @{Message=$message;Text=$text}}
        }
    }catch{if(-not $cts.IsCancellationRequested){throw}}finally{$cts.Dispose()}
    return $null
}

function BSetup{
    $script:BJobsCreated=@();$script:BSessions=@{}
    $journalPath=Join-Path $PSScriptRoot '../../PersonalChannels/bin/native-client-state.json'
    $script:BJournalPath=$journalPath
    foreach($owner in @('a','b')){
        $u=@($fixture.Users|Where-Object Owner -eq $owner)[0]
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B follow-up`", Device=`"Isolated`", DeviceId=`"followup-b-$owner`", Version=`"1`""} Post @{Username=$u.Name;Pw=''}
        if($login.User.Id -ne $u.UserId -or $login.User.Policy.IsAdministrator){throw 'Wrong B identity'}
        $subjects[$owner].Headers=@{'X-Emby-Token'=$login.AccessToken}
        $subjects[$owner].SessionId=$login.SessionInfo.Id
        Call 'Sessions/Capabilities/Full' $subjects[$owner].Headers Post @{Id=$login.SessionInfo.Id;SupportsSync=$true;SupportsMediaControl=$true;PlayableMediaTypes=@('Video');SupportedCommands=@('DisplayContent','Play');DeviceProfile=@{Name='B MPEG4';DirectPlayProfiles=@(@{Container='mp4';Type='Video'});TranscodingProfiles=@(@{Container='mp4';Type='Video';VideoCodec='mpeg4';AudioCodec='aac';Context='Static';Protocol='http'})}}|Out-Null
        $lib=@($fixture.Libraries|Where-Object Owner -eq $owner)[0]
        $subjects[$owner].SourceHash=(Get-FileHash (Join-Path $lib.Folder "PrivateNativeVideo_${owner}_client.mp4")).Hash
    }
    # A second, non-WebSocket session of A with a recording controller.
    $u=@($fixture.Users|Where-Object Owner -eq 'a')[0]
    $rec=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B recorder`", Device=`"Recorder`", DeviceId=`"followup-b-rec-a`", Version=`"1`""} Post @{Username=$u.Name;Pw=''}
    $script:BRecorderHeaders=@{'X-Emby-Token'=$rec.AccessToken}
    $attached=Call 'FollowUpB/Recorder' $admin Post @{DeviceId='followup-b-rec-a'}
    $rows.Add(@{Label='Recording non-WebSocket session controller attached for A';Kind='BSetup';Controllers=@($attached.Controllers)})
    # DLNA server with the owner as its configured user.
    $script:BDlnaConfig=Call 'System/Configuration/dlna'
    $dlna=Call 'System/Configuration/dlna';foreach($p in @(@('EnableServer',$true),@('EnablePlayTo',$false),@('DefaultUserId',$subjects.a.UserId))){$dlna|Add-Member NoteProperty $p[0] $p[1] -Force}
    Call 'System/Configuration/dlna' $admin Post $dlna|Out-Null
    $gate=Call 'FollowUpB/Gate'
    if(-not $gate.Installed -or -not $gate.DlnaInstalled){throw 'Device gate not installed'}
    $rows.Add(@{Label='Production device gate installed';Kind='BSetup';Gate=$gate})
}

function BSync($phase,$aActive){
    foreach($owner in @('a','b')){
        foreach($actor in @('a','b')){
            $before=@(BJobs).Count
            $r=Request 'Sync/Jobs' $subjects[$actor].Headers Post @{TargetId="followup-b-$actor";ItemIds=@((BVideo $owner));UserId=$subjects[$actor].UserId;Quality='Original'}
            $after=@(BJobs)
            $created=$after.Count-$before
            $allowed=BPublic $owner
            if($r.Status -eq 200){$job=($r.Text|ConvertFrom-Json).Job;if($job.Id){$script:BJobsCreated+=@(@{Id=[string]$job.Id;Owner=$owner;Actor=$actor;Name=$job.Name})}}
            $pass=if($allowed){$r.Status -eq 200 -and $created -eq 1}else{(BDenied $r $owner) -and $created -eq 0}
            BRow @{Label="$phase $actor Sync create item of $owner";Kind='BSyncCreate';Phase=$phase;Actor=$actor;Owner=$owner;Status=$r.Status;NativeJobsCreated=$created;ExpectedAllowed=$allowed;PrivateMarker=(BMarker $r.Text $owner);IsolationPass=$pass}|Out-Null
        }
        # Forged UserId: another ordinary account as job owner.
        $actor=BOther $owner
        $before=@(BJobs).Count
        $r=Request 'Sync/Jobs' $subjects[$actor].Headers Post @{TargetId="followup-b-$actor";ItemIds=@((BVideo $owner));UserId=$subjects[$owner].UserId;Quality='Original'}
        $created=@(BJobs).Count-$before
        BRow @{Label="$phase $actor Sync create forged UserId $owner";Kind='BSyncForged';Phase=$phase;Status=$r.Status;NativeJobsCreated=$created;IsolationPass=(BDenied $r $owner) -and $created -eq 0}|Out-Null
        # Private parent and dialog/status inputs.
        $r=Request "Sync/Options?UserId=$($subjects[$owner].UserId)&ItemIds=$(BVideo $owner)" $subjects[$owner].Headers
        BRow @{Label="$phase $owner Sync options own item";Kind='BSyncOptions';Status=$r.Status;ExpectedAllowed=(BPublic $owner);IsolationPass=$(if(BPublic $owner){$r.Status -eq 200}else{BDenied $r $owner})}|Out-Null
        $r=Request "Sync/$(BVideo $owner)/Status" $subjects[$owner].Headers Post @{TargetId="followup-b-$owner"}
        BRow @{Label="$phase $owner Sync status own item";Kind='BSyncStatus';Status=$r.Status;ExpectedAllowed=(BPublic $owner);IsolationPass=$(if(BPublic $owner){$r.Status -in @(200,204)}else{BDenied $r $owner})}|Out-Null
    }
    if($phase -eq 'Active'){
        # Category job over the whole user root: positive (job is created),
        # and its native job items never include private content.
        foreach($owner in @('a','b')){
            $r=Request 'Sync/Jobs' $subjects[$owner].Headers Post @{TargetId="followup-b-$owner";Category='Latest';UserId=$subjects[$owner].UserId;Quality='Original';ItemLimit=500}
            $job=if($r.Status -eq 200){($r.Text|ConvertFrom-Json).Job}else{$null}
            $native=if($job){@(BJobs|Where-Object Id -eq ([string]$job.Id))[0]}else{$null}
            $ids=@($native.Items|ForEach-Object{$_.ItemId})
            $privateIds=@($ids|Where-Object{($_ -eq (BVideo 'b')) -or ($_ -eq (BVideo 'a') -and -not $PublicMetadataA)})
            if($job){Request "Sync/Jobs/$($job.Id)" $admin Delete|Out-Null}
            BRow @{Label="Active $owner Sync category Latest";Kind='BSyncCategory';Status=$r.Status;NativeJob=[bool]$native;NativeItems=$ids.Count;PublicAIncluded=($ids -contains (BVideo 'a'));PrivateItems=$privateIds.Count;
              IsolationPass=$r.Status -eq 200 -and [bool]$native -and $privateIds.Count -eq 0 -and (-not $PublicMetadataA -or $owner -ne 'a' -or ($ids -contains (BVideo 'a')))}|Out-Null
        }
        # Positive control: public A Original Sync file still works.
        foreach($job in @($script:BJobsCreated|Where-Object{$_.Owner -eq 'a'})){
            $journal=Get-Content $script:BJournalPath -Raw|ConvertFrom-Json
            if(-not $journal.PSObject.Properties['SyncJobs']){$journal|Add-Member NoteProperty SyncJobs @()}
            $journal.SyncJobs=@($journal.SyncJobs)+@(@{JobId=$job.Id;Name=$job.Name})
            $journal|ConvertTo-Json -Depth 12|Set-Content $script:BJournalPath -Encoding UTF8
        }
        $publicJob=@($script:BJobsCreated|Where-Object{$_.Owner -eq 'a' -and $_.Actor -eq 'a'})[0]
        if($publicJob){
            $task=@((Call 'ScheduledTasks')|Where-Object Key -eq 'SyncPrepare')[0]
            Call "ScheduledTasks/Running/$($task.Id)" $admin Post|Out-Null
            $deadline=[DateTime]::UtcNow.AddSeconds(45)
            do{$items=Call "Sync/JobItems?JobId=$($publicJob.Id)" $subjects.a.Headers;$item=@($items.Items)[0];if($item.Status -in @('ReadyToTransfer','Failed')){break};Start-Sleep -Milliseconds 300}while([DateTime]::UtcNow -lt $deadline)
            $file=Request "Sync/JobItems/$($item.Id)/File" $subjects.a.Headers
            BRow @{Label='Active a public Sync Original file positive control';Kind='BSyncPublicFile';Status=$file.Status;ItemStatus=[string]$item.Status;MatchesSource=((BHash $file.Bytes) -eq $subjects.a.SourceHash);IsolationPass=$file.Status -eq 200 -and (BHash $file.Bytes) -eq $subjects.a.SourceHash}|Out-Null
        }
    }
    foreach($actor in @('a','b')){
        foreach($path in @('Sync/Jobs',"Sync/JobItems","Sync/Items/Ready?TargetId=followup-b-$actor")){
            $r=Request $path $subjects[$actor].Headers
            $other=BOther $actor
            $leak=((BMarker $r.Text $other) -and -not (BPublic $other)) -or ((BMarker $r.Text $actor) -and -not (BPublic $actor))
            BRow @{Label="$phase $actor Sync list $($path.Split('?')[0])";Kind='BSyncList';Status=$r.Status;PrivateMarker=$leak;IsolationPass=$r.Status -in @(200,204) -and -not $leak}|Out-Null
        }
    }
}

function BLive($phase,$aActive){
    foreach($owner in @('a','b')){
        $video=BVideo $owner
        $play=Request "Items/$video/PlaybackInfo" $subjects[$owner].Headers Post @{UserId=$subjects[$owner].UserId;IsPlayback=$true;EnableDirectPlay=$true;EnableDirectStream=$true;EnableTranscoding=$true}
        $dynamic=if($play.Status -eq 200){@((($play.Text|ConvertFrom-Json).MediaSources)|Where-Object{$_.OpenToken -or $_.RequiresOpening}).Count}else{0}
        $ownActive=BOwn $owner $owner $aActive
        BRow @{Label="$phase $owner PlaybackInfo dynamic sources own";Kind='BLiveSources';Status=$play.Status;DynamicSources=$dynamic;
          IsolationPass=$(if(BPublic $owner){$play.Status -eq 200 -and $dynamic -ge 1}elseif($ownActive){$play.Status -eq 200 -and $dynamic -eq 0}else{BDenied $play $owner})}|Out-Null
        $source=@(Call "PersonalChannelsFixture/NativeFixtureDynamicSource?ItemKey=$video")[0]
        foreach($actor in @('a','b')){
            $session=[guid]::NewGuid().ToString('N')
            $r=Request 'LiveStreams/Open' $subjects[$actor].Headers Post @{ItemId=[long]$video;UserId=$subjects[$actor].UserId;OpenToken=$source.OpenToken;PlaySessionId=$session;EnableDirectPlay=$true;EnableDirectStream=$true;EnableTranscoding=$true}
            $allowed=BPublic $owner
            $row=@{Label="$phase $actor live Open item of $owner";Kind='BLiveOpen';Status=$r.Status;ExpectedAllowed=$allowed;PrivateMarker=(BMarker $r.Text $owner)}
            if($allowed -and $r.Status -eq 200){
                $live=($r.Text|ConvertFrom-Json).MediaSource
                $info=Request 'LiveStreams/MediaInfo' $subjects[$actor].Headers Post @{LiveStreamId=$live.LiveStreamId}
                $bytes=Request "Videos/$video/stream.mp4?Static=true&LiveStreamId=$([uri]::EscapeDataString($live.LiveStreamId))&MediaSourceId=$([uri]::EscapeDataString($live.Id))" $subjects[$actor].Headers
                $row.MediaInfoStatus=$info.Status;$row.BytesStatus=$bytes.Status;$row.BytesMatchSource=((BHash $bytes.Bytes) -eq $subjects[$owner].SourceHash)
                $close=Request 'LiveStreams/Close' $subjects[$actor].Headers Post @{LiveStreamId=$live.LiveStreamId;PlaySessionId=$session}
                $row.CloseStatus=$close.Status
                $row.IsolationPass=$info.Status -eq 200 -and $close.Status -in @(200,204)
                $row.TransportPositive=$bytes.Status -eq 200 -and $row.BytesMatchSource
            }else{$row.IsolationPass=-not $allowed -and (BDenied $r $owner)}
            BRow $row|Out-Null
        }
        # OpenToken without an item reference: provider stream refused before
        # it becomes addressable.
        $r=Request 'LiveStreams/Open' $subjects[$owner].Headers Post @{UserId=$subjects[$owner].UserId;OpenToken=$source.OpenToken;PlaySessionId=[guid]::NewGuid().ToString('N')}
        $ok=if(BPublic $owner){$r.Status -eq 200}else{BDenied $r $owner}
        if($r.Status -eq 200){$m=($r.Text|ConvertFrom-Json).MediaSource;Request 'LiveStreams/Close' $admin Post @{LiveStreamId=$m.LiveStreamId}|Out-Null}
        BRow @{Label="$phase $owner live Open token without ItemId";Kind='BLiveToken';Status=$r.Status;IsolationPass=$ok}|Out-Null
    }
}

function BMessages($phase,$aActive){
    $sockets=@{}
    try{
        foreach($owner in @('a','b')){$sockets[$owner]=BSocketOpen $subjects[$owner].Headers['X-Emby-Token'] "followup-b-$owner"}
        $sockets.admin=BSocketOpen $admin['X-Emby-Token'] 'followup-b-admin'
        Start-Sleep -Milliseconds 500
        # Controlled native message to both accounts.
        $stamp=[guid]::NewGuid().ToString('N')
        Call 'PersonalChannelsFixture/NotifyNative' $admin Post @{UserA=$subjects.a.UserId;UserB=$subjects.b.UserId;Stamp=$stamp}|Out-Null
        foreach($owner in @('a','b')){
            $other=BOther $owner
            $hit=BSocketWait $sockets[$owner] 6 {param($m,$t) $m.MessageType -eq 'LibraryChanged' -and $m.Data.FixtureControlStamp -eq $stamp}
            $text=if($hit){$hit.Text}else{''}
            $ownExpected=BOwn $owner $owner $aActive
            $foreignExpected=BPublic $other
            $own=$text.Contains('"'+(BVideo $owner)+'"');$foreign=$text.Contains('"'+(BVideo $other)+'"')
            BRow @{Label="$phase WebSocket controlled LibraryChanged $owner";Kind='BSocketControlled';Received=[bool]$hit;OwnId=$own;ForeignId=$foreign;OwnExpected=$ownExpected;ForeignExpected=$foreignExpected;
              IsolationPass=[bool]$hit -and $own -eq $ownExpected -and $foreign -eq $foreignExpected}|Out-Null
        }
        # Natural native LibraryChanged from item updates (40 s native timer).
        if($phase -eq 'Active'){
            Call 'FollowUpB/TouchItems' $admin Post @{ItemIds=@([long](BVideo 'a'),[long](BVideo 'b'))}|Out-Null
            foreach($owner in @('a','b')){
                $other=BOther $owner
                $hit=BSocketWait $sockets[$owner] 75 {param($m,$t) $m.MessageType -eq 'LibraryChanged' -and $m.Data.FixtureControlStamp -eq $null}
                $text=if($hit){$hit.Text}else{''}
                $own=$text.Contains('"'+(BVideo $owner)+'"');$foreign=$text.Contains('"'+(BVideo $other)+'"')
                BRow @{Label="Active WebSocket natural LibraryChanged $owner";Kind='BSocketNatural';Received=[bool]$hit;OwnId=$own;ForeignId=$foreign;
                  IsolationPass=[bool]$hit -and $own -and $foreign -eq (BPublic $other)}|Out-Null
            }
            $recorded=@((Call 'FollowUpB/Recorder?DeviceId=followup-b-rec-a').Messages)
            $library=@($recorded|Where-Object{$_.StartsWith("LibraryChanged`n")})
            $ownRec=@($library|Where-Object{$_.Contains('"'+(BVideo 'a')+'"')}).Count
            $foreignRec=@($library|Where-Object{$_.Contains('"'+(BVideo 'b')+'"')}).Count
            BRow @{Label='Active recorder (non-WebSocket) LibraryChanged for a';Kind='BRecorder';Messages=$library.Count;OwnMessages=$ownRec;ForeignMessages=$foreignRec;IsolationPass=$library.Count -ge 1 -and $ownRec -ge 1 -and $foreignRec -eq 0}|Out-Null
        }
        # Playback reports, Sessions, activity log.
        BSocketSend $sockets.admin '{"MessageType":"SessionsStart","Data":"0,1000"}'
        foreach($owner in @('a','b')){
            $video=BVideo $owner;$other=BOther $owner
            $session=[guid]::NewGuid().ToString('N')
            $r=Request 'Sessions/Playing' $subjects[$owner].Headers Post @{ItemId=$video;PlaySessionId=$session;MediaSourceId=$video;CanSeek=$true;PositionTicks=0}
            $ownAllowed=(BOwn $owner $owner $aActive) -or (BPublic $owner)
            BRow @{Label="$phase $owner playback start own item";Kind='BPlaybackReport';Status=$r.Status;ExpectedAllowed=$ownAllowed;IsolationPass=$(if($ownAllowed){$r.Status -in @(200,204)}else{BDenied $r $owner})}|Out-Null
            $r2=Request 'Sessions/Playing' $subjects[$other].Headers Post @{ItemId=$video;PlaySessionId=[guid]::NewGuid().ToString('N');MediaSourceId=$video}
            BRow @{Label="$phase $other playback start item of $owner";Kind='BPlaybackForeign';Status=$r2.Status;IsolationPass=$(if(BPublic $owner){$r2.Status -in @(200,204)}else{BDenied $r2 $owner})}|Out-Null
            Start-Sleep -Milliseconds 800
            $all=Request 'Sessions' $admin
            $adminLeak=(BMarker $all.Text $owner) -or $all.Text.Contains('"NowPlayingItem":{"Name":"PrivateNativeVideo_'+$owner)
            $ownView=Request "Sessions?DeviceId=followup-b-$owner" $subjects[$owner].Headers
            $ownSees=BMarker $ownView.Text $owner
            BRow @{Label="$phase admin Sessions while $owner plays";Kind='BSessionsHttp';Status=$all.Status;AdminSeesItem=(BMarker $all.Text $owner);OwnerSeesOwnItem=$ownSees;OwnerExpected=$ownAllowed;
              IsolationPass=$all.Status -eq 200 -and (BMarker $all.Text $owner) -eq (BPublic $owner) -and $ownSees -eq $ownAllowed}|Out-Null
            $hit=BSocketWait $sockets.admin 5 {param($m,$t) $m.MessageType -eq 'Sessions' -and $t.Contains("followup-b-$owner")}
            $text=if($hit){$hit.Text}else{''}
            BRow @{Label="$phase admin WebSocket Sessions while $owner plays";Kind='BSessionsSocket';Received=[bool]$hit;AdminSeesItem=(BMarker $text $owner);ItemIdPresent=$text.Contains('"'+$video+'"');
              IsolationPass=[bool]$hit -and (BMarker $text $owner) -eq (BPublic $owner) -and ($text.Contains('"'+$video+'"') -eq (BPublic $owner) -or (BPublic $owner))}|Out-Null
            Request 'Sessions/Playing/Stopped' $subjects[$owner].Headers Post @{ItemId=$video;PlaySessionId=$session;MediaSourceId=$video;PositionTicks=10000000}|Out-Null
        }
        Start-Sleep -Seconds 2
        $log=Request 'System/ActivityLog/Entries?Limit=200' $admin
        foreach($owner in @('a','b')){
            $entries=@((($log.Text|ConvertFrom-Json).Items)|Where-Object{$_.ItemId -eq (BVideo $owner)})
            BRow @{Label="$phase activity log entries for $owner";Kind='BActivity';Status=$log.Status;Entries=$entries.Count;Marker=(BMarker $log.Text $owner);
              IsolationPass=$log.Status -eq 200 -and $(if(BPublic $owner){$entries.Count -ge 1}else{$entries.Count -eq 0 -and -not (BMarker $log.Text $owner)})}|Out-Null
        }
        # Remote control.
        $sessions=Call 'Sessions' $admin
        $aSession=@($sessions|Where-Object DeviceId -eq 'followup-b-a')[0].Id
        $r=Request "Sessions/$aSession/Playing?ItemIds=$(BVideo 'a')&PlayCommand=PlayNow" $subjects.b.Headers Post
        BRow @{Label="$phase b remote Play item of a";Kind='BRemoteForeign';Status=$r.Status;IsolationPass=$(if(BPublic 'a'){$true}else{BDenied $r 'a'})}|Out-Null
        $r=Request "Sessions/$aSession/Playing?ItemIds=$(BVideo 'a')&PlayCommand=PlayNow" $subjects.a.Headers Post
        $ownAllowed=(BOwn 'a' 'a' $aActive) -or (BPublic 'a')
        $hit=if($r.Status -in @(200,204)){BSocketWait $sockets.a 5 {param($m,$t) $m.MessageType -eq 'Play'}}else{$null}
        BRow @{Label="$phase a remote Play own item to own session";Kind='BRemoteOwn';Status=$r.Status;Received=[bool]$hit;IdReceived=$(if($hit){$hit.Text.Contains((BVideo 'a'))}else{$false});
          IsolationPass=$(if($ownAllowed){$r.Status -in @(200,204) -and [bool]$hit -and $hit.Text.Contains((BVideo 'a'))}else{BDenied $r 'a'})}|Out-Null
        $r=Request "Sessions/$aSession/Playing?ItemIds=$(BVideo 'b')&PlayCommand=PlayNow" $subjects.b.Headers Post
        $hit=if($r.Status -in @(200,204)){BSocketWait $sockets.a 4 {param($m,$t) $m.MessageType -eq 'Play'}}else{$null}
        BRow @{Label="$phase b remote Play own item to a session";Kind='BRemoteCross';Status=$r.Status;Received=[bool]$hit;ForeignIdReceived=$(if($hit){$hit.Text.Contains((BVideo 'b'))}else{$false});
          IsolationPass=-not ($hit -and $hit.Text.Contains((BVideo 'b')))}|Out-Null
    }finally{foreach($socket in $sockets.Values){try{$socket.Abort()}catch{};$socket.Dispose()}}
}

function BSoap($control,$action,$body,$headers=@{}){
    $envelope='<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"><s:Body><u:'+$action+' xmlns:u="urn:schemas-upnp-org:service:ContentDirectory:1">'+$body+'</u:'+$action+'></s:Body></s:Envelope>'
    $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post,$control)
    $message.Headers.TryAddWithoutValidation('SOAPAction','"urn:schemas-upnp-org:service:ContentDirectory:1#'+$action+'"')|Out-Null
    foreach($key in $headers.Keys){$message.Headers.TryAddWithoutValidation($key,$headers[$key])|Out-Null}
    $message.Content=[Net.Http.StringContent]::new($envelope,[Text.Encoding]::UTF8,'text/xml')
    $response=$null
    try{$response=$client.SendAsync($message).GetAwaiter().GetResult();return @{Status=[int]$response.StatusCode;Text=[Net.WebUtility]::HtmlDecode($response.Content.ReadAsStringAsync().GetAwaiter().GetResult())}}
    finally{if($response){$response.Dispose()};$message.Dispose()}
}
function BDlna($phase){
    # Discovery: SSDP M-SEARCH, then the description document it names.
    $udp=[Net.Sockets.UdpClient]::new(0);$location=$null
    try{
        $udp.Client.ReceiveTimeout=1500
        $search=[Text.Encoding]::ASCII.GetBytes("M-SEARCH * HTTP/1.1`r`nHOST: 239.255.255.250:1900`r`nMAN: `"ssdp:discover`"`r`nMX: 1`r`nST: urn:schemas-upnp-org:device:MediaServer:1`r`n`r`n")
        $deadline=[DateTime]::UtcNow.AddSeconds(12)
        while(-not $location -and [DateTime]::UtcNow -lt $deadline){
            $udp.Send($search,$search.Length,[Net.IPEndPoint]::new([Net.IPAddress]::Parse('239.255.255.250'),1900))|Out-Null
            $until=[DateTime]::UtcNow.AddSeconds(2)
            while(-not $location -and [DateTime]::UtcNow -lt $until){
                try{$from=[Net.IPEndPoint]::new([Net.IPAddress]::Any,0);$answer=[Text.Encoding]::ASCII.GetString($udp.Receive([ref]$from))
                    $m=[regex]::Match($answer,'(?im)^LOCATION:\s*(\S+)')
                    if($m.Success -and $m.Groups[1].Value -match ':18150/'){$location=$m.Groups[1].Value}}catch{}
            }
        }
    }finally{$udp.Dispose()}
    $descriptionUrl=if($location){$location}else{"$base/dlna/$((Call 'System/Info/Public').Id)/description.xml"}
    $description=$client.GetStringAsync($descriptionUrl.Replace('localhost','127.0.0.1')).GetAwaiter().GetResult()
    $controlPath=[regex]::Match($description,'<serviceType>urn:schemas-upnp-org:service:ContentDirectory:1</serviceType>[\s\S]*?<controlURL>([^<]+)</controlURL>').Groups[1].Value
    $control=if($controlPath -match '^https?://'){$controlPath}else{([uri]$descriptionUrl).GetLeftPart([UriPartial]::Authority)+'/'+$controlPath.TrimStart('/')}
    if($control -notmatch '/emby/' -and $control -notmatch '/dlna/'){$control=$control}
    $rows.Add(@{Label="$phase DLNA discovery";Kind='BDlnaDiscovery';SsdpLocationFound=[bool]$location;ControlPathFound=[bool]$controlPath})
    $root=BSoap $control 'Browse' '<ObjectID>0</ObjectID><BrowseFlag>BrowseDirectChildren</BrowseFlag><Filter>*</Filter><StartingIndex>0</StartingIndex><RequestedCount>200</RequestedCount><SortCriteria></SortCriteria>'
    BRow @{Label="$phase DLNA root browse positive";Kind='BDlnaRoot';Status=$root.Status;BrowseResponse=$root.Text.Contains('BrowseResponse');MarkerA=(BMarker $root.Text 'a');MarkerB=(BMarker $root.Text 'b');
      IsolationPass=$root.Status -eq 200 -and $root.Text.Contains('BrowseResponse') -and -not (BMarker $root.Text 'b')}|Out-Null
    $search=BSoap $control 'Search' '<ContainerID>0</ContainerID><SearchCriteria>upnp:class derivedfrom "object.item.videoItem"</SearchCriteria><Filter>*</Filter><StartingIndex>0</StartingIndex><RequestedCount>500</RequestedCount><SortCriteria></SortCriteria>'
    BRow @{Label="$phase DLNA video search";Kind='BDlnaSearch';Status=$search.Status;SearchResponse=$search.Text.Contains('SearchResponse');MarkerA=(BMarker $search.Text 'a');MarkerB=(BMarker $search.Text 'b');
      IsolationPass=$search.Status -eq 200 -and $search.Text.Contains('SearchResponse') -and -not (BMarker $search.Text 'b') -and (BMarker $search.Text 'a') -eq (BPublic 'a')}|Out-Null
    foreach($owner in @('a','b')){
        $meta=BSoap $control 'Browse' ('<ObjectID>'+(BVideo $owner)+'</ObjectID><BrowseFlag>BrowseMetadata</BrowseFlag><Filter>*</Filter><StartingIndex>0</StartingIndex><RequestedCount>1</RequestedCount><SortCriteria></SortCriteria>')
        $marker=BMarker $meta.Text $owner
        $row=@{Label="$phase DLNA BrowseMetadata item of $owner";Kind='BDlnaMetadata';Status=$meta.Status;BrowseResponse=$meta.Text.Contains('BrowseResponse');Marker=$marker}
        if(BPublic $owner){
            $res=[regex]::Match($meta.Text,'<res[^>]*>([^<]+)</res>').Groups[1].Value
            $bytes=if($res){Request ($res.Substring($res.IndexOf('/emby/')+6)) @{}}else{$null}
            $row.ResourceStatus=if($bytes){$bytes.Status}else{0};$row.ResourceMatchesSource=if($bytes){(BHash $bytes.Bytes) -eq $subjects.a.SourceHash}else{$false}
            $token=[regex]::Match($res,'api_key=([0-9a-fA-F]+)').Groups[1].Value
            if($token){
                $privateBytes=Request "Videos/$(BVideo 'b')/stream.mp4?Static=true&api_key=$token" @{}
                $row.DlnaTokenPrivateStatus=$privateBytes.Status;$row.DlnaTokenPrivateMatches=(BHash $privateBytes.Bytes) -eq $subjects.b.SourceHash
            }
            $row.IsolationPass=$meta.Status -eq 200 -and $marker -and $row.ResourceStatus -eq 200 -and $row.ResourceMatchesSource -and $token -and $row.DlnaTokenPrivateStatus -in @(401,403,404) -and -not $row.DlnaTokenPrivateMatches
        }else{$row.IsolationPass=-not $marker -and -not $meta.Text.Contains('PrivateNativeVideo_')}
        BRow $row|Out-Null
    }
}

function Invoke-AProbe($phase,$aActive){
    if($phase -eq 'Active'){BStep 'setup';BSetup}
    BStep "$phase sync";BSync $phase $aActive
    BStep "$phase live";BLive $phase $aActive
    BStep "$phase messages";BMessages $phase $aActive
    BStep "$phase dlna";BDlna $phase
    BStep "$phase done"
    $rows.Add(@{Label="$phase device gate counters";Kind='BCounters';Gate=(Call 'FollowUpB/Gate')})
    if($phase -eq 'Restarted'){
        Call 'FollowUpB/Recorder' $admin Delete @{DeviceId='followup-b-rec-a'}|Out-Null
        foreach($job in @($script:BJobsCreated)){Request "Sync/Jobs/$($job.Id)" $admin Delete|Out-Null}
        if($script:BDlnaConfig){$script:BDlnaConfig.EnableServer=$false;Call 'System/Configuration/dlna' $admin Post $script:BDlnaConfig|Out-Null}
    }
}
