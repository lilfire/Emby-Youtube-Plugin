param([Parameter(Mandatory=$true)][string]$Output,[string]$LinuxContainer,[switch]$WebSocket,[switch]$Jobs,[switch]$Sessions,[switch]$Revoke,[switch]$Forwarders,[switch]$Credentials,[switch]$Ready,[switch]$Formats,[switch]$WriterRaces)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$scripts=Join-Path $repo 'verification/PersonalChannels'
. (Join-Path $scripts 'NativeReadyHelpers.ps1')
if(-not $env:PERSONAL_YOUTUBE_TEST_ROOT -or (Test-Path (Join-Path $root 'data/data/youtube-personal')) -or (Test-Path $Output)){throw 'Fresh owned fixture and unused evidence path required'}
$plugin=Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll'
$hash=(Get-FileHash $plugin).Hash
$installedPlugin=Join-Path $root 'data/plugins/Emby.YouTubePlugin.dll'
if($LinuxContainer){. (Join-Path $PSScriptRoot 'LinuxClientHelpers.ps1')}else{
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') -Destination (Join-Path $root 'data/plugins/FollowUpBFixture.dll')
}
$published=@{};$failure=$null;$cleanup=$null;$gate=$null;$sockets=@{};$wsSubjects=@{};$adminTestUser=$null;$adminUserGone=$true
function Row($entry){$rows.Add($entry)|Out-Null;if(-not $entry.Pass){throw ('B event control failed: '+$entry.Label)}}
function ActorHeaders($actor){if($actor -eq 'serverkey'){$admin}elseif($actor -eq 'admin'){@{'X-Emby-Token'=$wsSubjects.admin.Token}}else{$subjects[$actor].Headers}}
if($Revoke -and (-not $Sessions -or $Jobs)){throw 'Session revocation requires Sessions without Jobs'}
if($Credentials -and $Revoke){throw 'Credential control needs an active publication'}
if($Ready -and (-not $Jobs -or -not $WebSocket -or $Credentials -or $Revoke)){throw 'Ready controls require Jobs and WebSocket with active credentials/publication'}
if($Formats -and -not $Sessions){throw 'Session format controls require Sessions'}
if($WriterRaces -and (-not $Revoke -or -not $Formats)){throw 'Session writer races require Revoke and Formats'}
. (Join-Path $PSScriptRoot 'ReadyNotificationControls.ps1')
. (Join-Path $PSScriptRoot 'SessionWriterControls.ps1')
function OpenSocket($owner){
    $socket=[Net.WebSockets.ClientWebSocket]::new()
    $cts=[Threading.CancellationTokenSource]::new(5000)
    try{$socket.ConnectAsync([uri]($base.Replace('http:','ws:')+'/embywebsocket?api_key='+[uri]::EscapeDataString($wsSubjects[$owner].Token)+'&deviceId=followup-b-ws-'+$owner),$cts.Token).GetAwaiter().GetResult()|Out-Null}finally{$cts.Dispose()}
    return $socket
}
function WaitSocket($socket,[scriptblock]$match,[int]$timeout=20000){
    $cts=[Threading.CancellationTokenSource]::new($timeout)
    $buffer=New-Object byte[] 262144
    try{
        while(-not $cts.IsCancellationRequested){
            $memory=[IO.MemoryStream]::new()
            try{
                do{$frame=$socket.ReceiveAsync([ArraySegment[byte]]::new($buffer),$cts.Token).GetAwaiter().GetResult();$memory.Write($buffer,0,$frame.Count)}while(-not $frame.EndOfMessage)
                $text=[Text.Encoding]::UTF8.GetString($memory.ToArray())
            }finally{$memory.Dispose()}
            $message=$null;try{$message=$text|ConvertFrom-Json}catch{}
            if($message -and (& $match $message)){return $message}
        }
    }catch{if(-not $cts.IsCancellationRequested){throw}}finally{$cts.Dispose()}
    return $null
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
    $preparation=Get-Content (Join-Path $root 'preparation.json') -Raw|ConvertFrom-Json
    if($preparation.HardwareDetectionStartupDisabled){
        $software=Call 'FollowUpB/SoftwareFixture'
        Row @{Label='Marked software fixture verifies its isolated native GPU-probe suppression';Pass=$software.Configured -and $software.Installed;Fixture=$software}
    }
    foreach($owner in @('a','b')){
        $u=@($fixture.Users|Where-Object Owner -eq $owner)[0]
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B events closure`",Device=`"Isolated`",DeviceId=`"followup-b-$owner`",Version=`"1`""} Post @{Username=$u.Name;Pw=''}
        $subjects[$owner]=@{UserId=$u.UserId;Headers=@{'X-Emby-Token'=$login.AccessToken};SessionId=$login.SessionInfo.Id}
        $policy=(Call "Users/$($u.UserId)").Policy;$policy.EnableAllFolders=$true
        $policy.EnableRemoteControlOfOtherUsers=$true;$policy.EnableSharedDeviceControl=$true
        Call "Users/$($u.UserId)/Policy" $admin Post $policy|Out-Null
        $readPolicy=(Call "Users/$($u.UserId)").Policy
        Row @{Label="$owner has native permission to control other users and shared devices";Pass=[bool]$readPolicy.EnableRemoteControlOfOtherUsers -and [bool]$readPolicy.EnableSharedDeviceControl}
        Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers Post @{ExpectedRevision=0;Channels=@('UC'+('a'*22))}|Out-Null
        $folder=(@($fixture.Libraries|Where-Object Owner -eq $owner)[0].Folder)
        $source=if($LinuxContainer){$folder+"/PrivateNativeVideo_${owner}_client.mp4"}else{Join-Path $folder "PrivateNativeVideo_${owner}_client.mp4"}
        $published[$owner]=Call 'FollowUpB/Publish' $admin Post @{OwnerUserId=$u.UserId;Source=$source;VideoId=$(if($owner -eq 'a'){'EventVideoA'}else{'EventVideoB'})}
        Row @{Label="$owner source proof";Pass=[bool]$published[$owner].ContentProofRecorded}
        $attached=Call 'FollowUpB/Recorder' $admin Post @{DeviceId="followup-b-$owner"}
        Row @{Label="$owner non-WebSocket recorder attached";Pass=[bool]$attached.Attached}
        Row @{Label="$owner recorder bound to its actual native credential";Pass=[bool](Call 'FollowUpB/BindRecorder' $subjects[$owner].Headers Post @{DeviceId="followup-b-$owner"}).Bound}
    }
    $gate=Call 'FollowUpB/Events' $admin Post @{}
    Row @{Label='Native broadcast bridge and writer hooks installed';Pass=[bool]$gate.Installed;Gate=$gate}
    if($Sessions){
        $sessionGate=Call 'FollowUpB/Sessions' $admin Post @{}
        Row @{Label='Session HTTP snapshots and request guard installed';Pass=[bool]$sessionGate.Installed;Gate=$sessionGate}
    }
    if($WebSocket){foreach($owner in @('a','b')){
        $u=@($fixture.Users|Where-Object Owner -eq $owner)[0]
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B events WebSocket`",Device=`"Isolated`",DeviceId=`"followup-b-ws-$owner`",Version=`"1`""} Post @{Username=$u.Name;Pw=''}
        $wsSubjects[$owner]=@{Token=$login.AccessToken;SessionId=$login.SessionInfo.Id}
        $sockets[$owner]=OpenSocket $owner
    }
        if($Jobs -or $Sessions){
            $adminTestUser=Call 'Users/New' $admin Post @{Name='native-privacy-fixture-admin-b-events'}
            $adminUserGone=$false
            $policy=(Call "Users/$($adminTestUser.Id)" $admin).Policy;$policy.IsAdministrator=$true;$policy.EnableAllFolders=$true
            Call "Users/$($adminTestUser.Id)/Policy" $admin Post $policy|Out-Null
            $login=Call 'Users/AuthenticateByName' @{Authorization='MediaBrowser Client="B admin events",Device="Isolated",DeviceId="followup-b-ws-admin",Version="1"'} Post @{Username='native-privacy-fixture-admin-b-events';Pw=''}
            Row @{Label='Admin WebSocket uses an actual administrator account';Pass=$login.User.Id -eq $adminTestUser.Id -and [bool]$login.User.Policy.IsAdministrator}
            $wsSubjects.admin=@{Token=$login.AccessToken};$sockets.admin=OpenSocket 'admin'
            $publicStamp=[guid]::NewGuid().ToString()
            Call 'FollowUpB/AdminControl' $admin Post @{Stamp=$publicStamp}|Out-Null
            $public=WaitSocket $sockets.admin {param($m) $m.MessageType -eq 'BPublicControl' -and $m.Data.Stamp -eq $publicStamp}
            Row @{Label='Native admin UI-only broadcast has positive WebSocket delivery';Pass=[bool]$public}
        }
    }
    if($Forwarders){
        foreach($owner in @('a','b')){
            $beforeForward=[long](Call 'FollowUpB/Events').ForwardersEntered
            $policy=(Call "Users/$($subjects[$owner].UserId)").Policy;$policy.EnableLiveTvAccess=$true
            Call "Users/$($subjects[$owner].UserId)/Policy" $admin Post $policy|Out-Null
            $deadline=[DateTime]::UtcNow.AddSeconds(5)
            do{$afterForward=[long](Call 'FollowUpB/Events').ForwardersEntered;if($afterForward -gt $beforeForward){break};Start-Sleep -Milliseconds 50}while([DateTime]::UtcNow -lt $deadline)
            Row @{Label="$owner native user-policy producer enters the owned generic forwarder";Pass=$afterForward -gt $beforeForward}
        }
        foreach($owner in @('a','b')){
            $other=if($owner -eq 'a'){'b'}else{'a'};$start=@{}
            foreach($actor in @('a','b')){$start[$actor]=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$actor").Messages).Count}
            $stamp=[guid]::NewGuid().ToString();$beforeForward=[long](Call 'FollowUpB/Events').ForwardersEntered
            Call 'FollowUpB/ForwardTimer' $admin Post @{ItemId=[long]$published[$owner].VideoId;Stamp=$stamp}|Out-Null
            $deadline=[DateTime]::UtcNow.AddSeconds(5);$ownMessages=@()
            do{
                $ownMessages=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$owner").Messages|Select-Object -Skip $start[$owner]|Where-Object{$_ -like "TimerCreated`n*" -and $_.Contains($stamp)})
                if($ownMessages.Count){break};Start-Sleep -Milliseconds 50
            }while([DateTime]::UtcNow -lt $deadline)
            $otherMessages=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$other").Messages|Select-Object -Skip $start[$other]|Where-Object{$_.Contains($stamp)})
            Row @{Label="$owner recording producer uses the owned closed generic bridge";Pass=[long](Call 'FollowUpB/Events').ForwardersEntered -gt $beforeForward}
            Row @{Label="$owner native recording notification retains its private ProgramId";Pass=$ownMessages.Count -eq 1 -and [string](($ownMessages[0].Substring($ownMessages[0].IndexOf("`n")+1)|ConvertFrom-Json).ProgramId) -eq [string]$published[$owner].VideoId}
            Row @{Label="$other receives no empty/private recording activity for $owner";Pass=$otherMessages.Count -eq 0}
            if($WebSocket){
                $message=WaitSocket $sockets[$owner] {param($m) $m.MessageType -eq 'TimerCreated' -and $m.Data.Id -eq $stamp}
                Row @{Label="$owner actual WebSocket receives the native forwarded timer";Pass=$message -and [string]$message.Data.ProgramId -eq [string]$published[$owner].VideoId}
            }
        }
    }
    $emptyStarts=@{}
    foreach($owner in @('a','b')){$emptyStarts[$owner]=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$owner").Messages).Count}
    $emptyFactory=Call 'FollowUpB/Emit' $admin Post @{UserIds=@($subjects.a.UserId,$subjects.b.UserId);ItemIds=@([long]$published.a.VideoId,[long]$published.b.VideoId);Stamp=[guid]::NewGuid().ToString();Typed=$true;Factory=$true;NoRecipients=$true}
    Row @{Label='Native lazy factory is not evaluated without recipients';Pass=$emptyFactory.FactoryCalls -eq 0}
    foreach($owner in @('a','b')){
        $messages=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$owner").Messages|Select-Object -Skip $emptyStarts[$owner])
        Row @{Label="$owner has no recorder delivery from empty factory recipients";Pass=@($messages|Where-Object{$_.StartsWith("BEmptyFactory`n")}).Count -eq 0}
    }
    foreach($shape in @(@{Typed=$false;Factory=$false},@{Typed=$true;Factory=$false},@{Typed=$true;Factory=$true})){
        $typed=$shape.Typed;$factory=$shape.Factory
        $start=@{}
        foreach($owner in @('a','b')){$start[$owner]=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$owner").Messages).Count}
        $stamp=[guid]::NewGuid().ToString()
        $emitted=Call 'FollowUpB/Emit' $admin Post @{UserIds=@($subjects.a.UserId,$subjects.b.UserId);ItemIds=@([long]$published.a.VideoId,[long]$published.b.VideoId);Stamp=$stamp;Typed=$typed;Factory=$factory}
        if($factory){Row @{Label='Native lazy factory is evaluated exactly once across both users';Pass=$emitted.FactoryCalls -eq 1}}
        foreach($owner in @('a','b')){
            $other=if($owner -eq 'a'){'b'}else{'a'}
            $messages=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$owner").Messages|Select-Object -Skip $start[$owner])
            $own=$false;$foreign=$false
            foreach($message in $messages){
                if(-not $message.StartsWith("LibraryChanged`n")){continue}
                $payload=$message.Substring($message.IndexOf("`n")+1)|ConvertFrom-Json
                $ids=@($payload.ItemsAdded)+@($payload.ItemsUpdated)
                if($ids -contains [string]$published[$owner].VideoId){$own=$true}
                if($ids -contains [string]$published[$other].VideoId){$foreign=$true}
            }
            Row @{Label="$owner mixed recipient filtering Typed=$typed Factory=$factory";Pass=$own -and -not $foreign;OwnDelivered=$own;ForeignDelivered=$foreign;Messages=$messages.Count}
            if($WebSocket){
                $message=WaitSocket $sockets[$owner] {param($m) $m.MessageType -eq 'LibraryChanged' -and $(if($typed){@($m.Data.ItemsAdded) -contains [string]$published[$owner].VideoId}else{$m.Data.FixtureControlStamp -eq $stamp})}
                $ids=@($message.Data.ItemsAdded)+@($message.Data.ItemsUpdated)
                Row @{Label="$owner WebSocket mixed filtering Typed=$typed Factory=$factory";Pass=$message -and $ids -contains [string]$published[$owner].VideoId -and $ids -notcontains [string]$published[$other].VideoId}
            }
        }
    }
    # Establish natural delivery positives while both publications are active.
    if($WebSocket){
        $secretStamp=[guid]::NewGuid().ToString();$controlStamp=[guid]::NewGuid().ToString()
        Call 'FollowUpB/Emit' $admin Post @{UserIds=@($subjects.a.UserId,$subjects.b.UserId);ItemIds=@([long]$published.a.VideoId);Stamp=$secretStamp}|Out-Null
        Call 'FollowUpB/Emit' $admin Post @{UserIds=@($subjects.a.UserId,$subjects.b.UserId);ItemIds=@([long]$published.b.VideoId);Stamp=$controlStamp}|Out-Null
        $ownA=WaitSocket $sockets.a {param($m) $m.MessageType -eq 'LibraryChanged' -and $m.Data.FixtureControlStamp -eq $secretStamp}
        Row @{Label='Private-only A message has actual owner WebSocket delivery';Pass=[bool]$ownA}
        $script:foreignActivity=$false
        $ownB=WaitSocket $sockets.b {param($m) if($m.Data.FixtureControlStamp -eq $secretStamp){$script:foreignActivity=$true};$m.MessageType -eq 'LibraryChanged' -and $m.Data.FixtureControlStamp -eq $controlStamp}
        Row @{Label='B sees own control and no empty activity event for A';Pass=$ownB -and -not $script:foreignActivity}
        foreach($owner in @('a','b')){
            $attached=Call 'FollowUpB/Recorder' $admin Post @{DeviceId="followup-b-$owner"}
            Row @{Label="$owner recorder retains explicit native credential binding";Pass=[bool](Call 'FollowUpB/BindRecorder' $subjects[$owner].Headers Post @{DeviceId="followup-b-$owner"}).Bound}
            Row @{Label="$owner recorder native stored controller remains concrete";Pass=@($attached.Controllers|Where-Object{$_ -eq 'RecipientController'}).Count -eq 0 -and @($attached.Controllers|Where-Object{$_ -eq 'RecordingController'}).Count -eq 1 -and @($attached.Controllers|Where-Object{$_ -eq 'WebSocketController'}).Count -eq 0}
            $wsAttached=Call 'FollowUpB/Recorder' $admin Post @{DeviceId="followup-b-ws-$owner"}
            Row @{Label="$owner WebSocket-session recorder has its exact credential";Pass=[bool](Call 'FollowUpB/BindRecorder' @{'X-Emby-Token'=$wsSubjects[$owner].Token} Post @{DeviceId="followup-b-ws-$owner"}).Bound}
            Row @{Label="$owner WebSocket native stored controller remains concrete";Pass=@($wsAttached.Controllers|Where-Object{$_ -eq 'RecipientController'}).Count -eq 0 -and @($wsAttached.Controllers|Where-Object{$_ -eq 'WebSocketController'}).Count -eq 1}
            # Recorder attachment prepends a successful native fallback.
            # Remove this inspection adapter before natural WebSocket sends.
            Call "FollowUpB/Recorder?DeviceId=followup-b-ws-$owner" $admin Delete|Out-Null
            $sockets[$owner].Abort();$sockets[$owner].Dispose();$sockets[$owner]=OpenSocket $owner
        }
        $naturalStart=@{}
        foreach($owner in @('a','b')){$naturalStart[$owner]=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$owner").Messages).Count}
        $touched=Call 'FollowUpB/TouchItems' $admin Post @{ItemIds=@([long]$published.a.VideoId,[long]$published.b.VideoId)}
        Row @{Label='Actual native ItemUpdated invoked for both published sources';Pass=$touched.Touched -eq 2}
        foreach($owner in @('a','b')){
            $other=if($owner -eq 'a'){'b'}else{'a'}
            # Native LibraryChangedNotifier batches changes on a 40 s timer.
            # An initial add and metadata edit in the same native batch may
            # be coalesced into ItemsAdded. Both are natural library events.
            $message=WaitSocket $sockets[$owner] {param($m) $m.MessageType -eq 'LibraryChanged' -and -not $m.Data.FixtureControlStamp -and (@($m.Data.ItemsAdded)+@($m.Data.ItemsUpdated)) -contains [string]$published[$owner].VideoId} 55000
            $ids=@($message.Data.ItemsAdded)+@($message.Data.ItemsUpdated)+@($message.Data.ItemsRemoved)+@($message.Data.CollectionFolders)+@($message.Data.FoldersAddedTo)+@($message.Data.FoldersRemovedFrom)
            Row @{Label="$owner natural native library notification";Pass=$message -and $ids -contains [string]$published[$owner].VideoId -and $ids -notcontains [string]$published[$other].VideoId -and $ids -notcontains [string]$published[$other].RootId -and $ids -notcontains [string]$published[$other].PhysicalFolderId;
                OwnAdded=(@($message.Data.ItemsAdded) -contains [string]$published[$owner].VideoId);OwnUpdated=(@($message.Data.ItemsUpdated) -contains [string]$published[$owner].VideoId)}
            $recordDeadline=[DateTime]::UtcNow.AddSeconds(5)
            do{
                $recorded=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$owner").Messages|Select-Object -Skip $naturalStart[$owner])
                $own=$false;$foreign=$false
                foreach($record in $recorded){
                    if(-not $record.StartsWith("LibraryChanged`n")){continue}
                    $payload=$record.Substring($record.IndexOf("`n")+1)|ConvertFrom-Json
                    if($payload.FixtureControlStamp){continue}
                    $ids=@($payload.ItemsAdded)+@($payload.ItemsUpdated)+@($payload.ItemsRemoved)+@($payload.CollectionFolders)+@($payload.FoldersAddedTo)+@($payload.FoldersRemovedFrom)
                    if($ids -contains [string]$published[$owner].VideoId){$own=$true}
                    if($ids -contains [string]$published[$other].VideoId -or $ids -contains [string]$published[$other].RootId -or $ids -contains [string]$published[$other].PhysicalFolderId){$foreign=$true}
                }
                if($own -or $foreign){break};Start-Sleep -Milliseconds 50
            }while([DateTime]::UtcNow -lt $recordDeadline)
            Row @{Label="$owner natural native non-WebSocket notification";Pass=$own -and -not $foreign;OwnDelivered=$own;ForeignDelivered=$foreign;Messages=$recorded.Count}
        }
    }
    if($Sessions){
        # The original fixture video has no personal publication binding.
        # Public session metadata must keep working for all native actors.
        $publicLibrary=@($fixture.Libraries|Where-Object Owner -eq 'a')[0]
        $publicItems=Call "Items?ParentId=$($publicLibrary.LibraryId)&Recursive=true&IncludeItemTypes=Video&Limit=1"
        $publicItem=@($publicItems.Items)[0]
        if(-not $publicItem -or $publicItem.Id -in @($published.a.VideoId,$published.b.VideoId)){throw 'Independent public fixture video required'}
        $publicPlay=[guid]::NewGuid().ToString('N')
        $r=Request 'Sessions/Playing' $subjects.a.Headers Post @{ItemId=$publicItem.Id;PlaySessionId=$publicPlay;MediaSourceId=$publicItem.Id;CanSeek=$true;NowPlayingQueue=@(@{Id=[long]$publicItem.Id})}
        Row @{Label='Owner reports public fixture playback';Pass=$r.Status -in @(200,204);Status=$r.Status}
        $publicActors=@('a','b','serverkey');if($wsSubjects.ContainsKey('admin')){$publicActors+=@('admin')}
        foreach($actor in $publicActors){
            $r=Request "Sessions?Id=$($subjects.a.SessionId)&IncludeAllSessionsIfAdmin=true" (ActorHeaders $actor)
            $list=$null;try{$list=$r.Text|ConvertFrom-Json}catch{}
            $entry=@($list|Where-Object{$_.Id -eq $subjects.a.SessionId})
            Row @{Label="$actor retains public HTTP session metadata";Pass=$r.Status -eq 200 -and $entry.Count -eq 1 -and $entry[0].NowPlayingItem.Id -eq $publicItem.Id;Status=$r.Status}
            $r=Request "Sessions/PlayQueue?Id=$($subjects.a.SessionId)" (ActorHeaders $actor)
            $queue=$null;try{$queue=$r.Text|ConvertFrom-Json}catch{}
            Row @{Label="$actor retains public HTTP play queue";Pass=$r.Status -eq 200 -and @($queue.Items|Where-Object Id -eq $publicItem.Id).Count -eq 1;Status=$r.Status}
            if($Formats){
                foreach($route in @("Sessions?Id=$($subjects.a.SessionId)&IncludeAllSessionsIfAdmin=true&format=xml","Sessions/PlayQueue?Id=$($subjects.a.SessionId)&format=xml")){
                    $xml=Request $route (ActorHeaders $actor);$document=$null
                    try{$document=[xml]::new();$stream=[IO.MemoryStream]::new([byte[]]$xml.Bytes);try{$document.Load($stream)}finally{$stream.Dispose()}}catch{$document=$null}
                    $hits=@(if($document){$document.SelectNodes("//*[local-name()='Id' and text()='$($publicItem.Id)']")})
                    Row @{Label="$actor preserves public native XML session/queue serialization: $route";Pass=$xml.Status -eq 200 -and $document -and $hits.Count -gt 0 -and $xml.CacheControl -match 'no-store';Status=$xml.Status;XmlParsed=[bool]$document;IdMatches=$hits.Count;NoStore=[bool]($xml.CacheControl -match 'no-store')}
                }
            }
        }
        $r=Request 'Sessions/Playing/Stopped' $subjects.a.Headers Post @{ItemId=$publicItem.Id;MediaSourceId=$publicItem.Id;PlaySessionId=$publicPlay;PositionTicks=0}
        Row @{Label='Owner stops public fixture playback';Pass=$r.Status -in @(200,204);Status=$r.Status}
        if($WriterRaces){ReclassifyPreparedPublicSession $publicItem}
        foreach($owner in @('a','b')){
            Call 'Sessions/Capabilities/Full' $subjects[$owner].Headers Post @{Id=$subjects[$owner].SessionId;SupportsMediaControl=$true;PlayableMediaTypes=@('Video');SupportedCommands=@('Play','DisplayContent','Stop')}|Out-Null
            $subjects[$owner].PlaySessionId=[guid]::NewGuid().ToString('N')
            $r=Request 'Sessions/Playing' $subjects[$owner].Headers Post @{ItemId=$published[$owner].VideoId;PlaySessionId=$subjects[$owner].PlaySessionId;MediaSourceId=$published[$owner].VideoId;CanSeek=$true;PositionTicks=0;NowPlayingQueue=@(@{Id=[long]$published[$owner].VideoId;PlaylistItemId='b-session-own'})}
            Row @{Label="$owner reports own private playback";Pass=$r.Status -in @(200,204);Status=$r.Status}
        }
        foreach($owner in @('a','b')){
            $other=if($owner -eq 'a'){'b'}else{'a'}
            $actors=@($owner,$other,'serverkey');if($wsSubjects.ContainsKey('admin')){$actors+=@('admin')}
            foreach($actor in $actors){
                $headers=ActorHeaders $actor
                $r=Request "Sessions?Id=$($subjects[$owner].SessionId)&IncludeAllSessionsIfAdmin=true" $headers
                $list=if($r.Status -eq 200){$r.Text|ConvertFrom-Json}else{$null}
                $entry=@($list|Where-Object{$_.Id -eq $subjects[$owner].SessionId})
                $visible=$entry.Count -eq 1
                $ownItem=$visible -and [string]$entry[0].NowPlayingItem.Id -eq $published[$owner].VideoId
                Row @{Label="$actor HTTP session snapshot for $owner";Pass=$r.Status -eq 200 -and $(if($actor -eq $owner){$visible -and $ownItem}else{-not $visible});Status=$r.Status;PrivateSessionVisible=$visible;OwnItemVisible=$ownItem}
                $r=Request "Sessions/PlayQueue?Id=$($subjects[$owner].SessionId)" $headers
                $queue=if($r.Status -eq 200){$r.Text|ConvertFrom-Json}else{$null}
                $visible=$queue -and @($queue.Items|Where-Object{[string]$_.Id -eq $published[$owner].VideoId}).Count -eq 1
                Row @{Label="$actor HTTP private queue for $owner";Pass=$(if($actor -eq $owner){$r.Status -eq 200 -and $visible -and $queue.TotalRecordCount -eq 1}else{$r.Status -in @(401,403,404) -and -not $visible});Status=$r.Status}
                if($Formats){
                    foreach($family in @('session','queue')){
                        $route=if($family -eq 'session'){"Sessions?Id=$($subjects[$owner].SessionId)&IncludeAllSessionsIfAdmin=true&format=xml"}else{"Sessions/PlayQueue?Id=$($subjects[$owner].SessionId)&format=xml"}
                        $xml=Request $route $headers;$document=$null;try{$document=[xml]::new();$stream=[IO.MemoryStream]::new([byte[]]$xml.Bytes);try{$document.Load($stream)}finally{$stream.Dispose()}}catch{$document=$null}
                        $hits=@(if($document){$document.SelectNodes("//*[local-name()='Id' and text()='$($published[$owner].VideoId)']")})
                        $pass=if($actor -eq $owner){$xml.Status -eq 200 -and $document -and $hits.Count -gt 0 -and $xml.CacheControl -match 'no-store'}elseif($family -eq 'session'){$xml.Status -eq 200 -and $document -and $hits.Count -eq 0}else{$xml.Status -in @(401,403,404) -and $hits.Count -eq 0}
                        Row @{Label="$actor native XML $family respects the actual $owner source authority";Pass=[bool]$pass;Status=$xml.Status;XmlParsed=[bool]$document;IdMatches=$hits.Count;NoStore=[bool]($xml.CacheControl -match 'no-store')}
                    }
                }
            }
            $r=Request 'Sessions/Playing' $subjects[$other].Headers Post @{ItemId=$published[$owner].VideoId;PlaySessionId=[guid]::NewGuid().ToString('N');MediaSourceId=$published[$owner].VideoId}
            Row @{Label="$other cannot report private playback of $owner";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
            $r=Request 'Sessions/Playing/Progress' $subjects[$owner].Headers Post @{ItemId=$published[$owner].VideoId;SessionId=$subjects[$other].SessionId;PlaySessionId=$subjects[$owner].PlaySessionId;PositionTicks=50000000}
            Row @{Label="$owner cannot forge report SessionId of $other";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
            $r=Request 'Sessions/Playing/Progress' $subjects[$owner].Headers Post @{ItemId=$published[$owner].VideoId;MediaSourceId=$published[$other].VideoId;PlaySessionId=$subjects[$owner].PlaySessionId}
            Row @{Label="$owner cannot use foreign MediaSourceId in a report";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
            $r=Request 'Sessions/Playing/Progress' $subjects[$owner].Headers Post @{ItemId=$published[$owner].VideoId;PlaySessionId=$subjects[$owner].PlaySessionId;NowPlayingQueue=@(@{Id=[long]$published[$owner].VideoId},@{Id=[long]$published[$other].VideoId})}
            Row @{Label="$owner cannot submit a mixed-owner queue";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
            $before=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$owner").Messages).Count
            $r=Request "Sessions/$($subjects[$owner].SessionId)/Playing?ItemIds=$($published[$owner].VideoId)&PlayCommand=PlayNow" $subjects[$owner].Headers Post
            $messages=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$owner").Messages|Select-Object -Skip $before)
            $play=@($messages|Where-Object{$_.StartsWith("Play`n") -and $_.Contains([string]$published[$owner].VideoId)}).Count -gt 0
            Row @{Label="$owner remote Play own content to own session";Pass=$r.Status -in @(200,204) -and $play;Status=$r.Status;MessageDelivered=$play}
            $controllers=@($other,'serverkey');if($wsSubjects.ContainsKey('admin')){$controllers+=@('admin')}
            foreach($actor in $controllers){
                $headers=ActorHeaders $actor
                $r=Request "Sessions/$($subjects[$owner].SessionId)/Playing/Stop" $headers Post
                Row @{Label="$actor cannot control private playing session of $owner without an item ID";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
            }
            $r=Request "Sessions/$($subjects[$other].SessionId)/Playing?ItemIds=$($published[$owner].VideoId)&PlayCommand=PlayNow" $subjects[$owner].Headers Post
            Row @{Label="$owner cannot send private source to $other session";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
            $r=Request "Sessions/$($subjects[$owner].SessionId)/Playing?ItemIds=$($published[$owner].VideoId)&PlayCommand=PlayNow&ControllingUserId=$($subjects[$other].UserId)" $subjects[$owner].Headers Post
            Row @{Label="$owner cannot forge controlling user";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
            $r=Request "Sessions/$($subjects[$owner].SessionId)/Command" $subjects[$owner].Headers Post @{Name='DisplayContent';Arguments=@{ItemId=$published[$other].VideoId}}
            Row @{Label="$owner cannot hide a foreign source in GeneralCommand arguments";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
            $r=Request "Sessions/$($subjects[$owner].SessionId)/Users/$($subjects[$other].UserId)" $subjects[$owner].Headers Post
            Row @{Label="$owner cannot add another user to a private playing session";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
        }
        if($Revoke){
            $r=Request 'Sessions/Playing' $subjects.a.Headers Post @{ItemId=$published.a.VideoId;PlaySessionId=$subjects.a.PlaySessionId;MediaSourceId=$published.a.VideoId;CanSeek=$true;NowPlayingQueue=@(@{Id=[long]$published.a.VideoId})}
            Row @{Label='A private playback is active before profile revocation';Pass=$r.Status -in @(200,204);Status=$r.Status}
            if($WriterRaces){RevokeSessionWriterCredential}
            $profile=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers
            if($WriterRaces){$pendingSessionWriters=PauseSessionWriters $subjects.a.Headers}
            Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$profile.Revision}|Out-Null
            Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects.a.UserId}|Out-Null
            if($WriterRaces){FinishSessionWriters $pendingSessionWriters 'Actual profile/source retirement';$pendingSessionWriters=$null}
            $r=Request "Sessions/PlayQueue?Id=$($subjects.a.SessionId)" $subjects.a.Headers
            Row @{Label='Retained own private queue is denied after profile deletion';Pass=$r.Status -in @(401,403,404);Status=$r.Status}
            $r=Request "Sessions/$($subjects.a.SessionId)/Playing?ItemIds=$($published.a.VideoId)&PlayCommand=PlayNow" $subjects.a.Headers Post
            Row @{Label='Retired source cannot be replayed through a retained session';Pass=$r.Status -in @(401,403,404);Status=$r.Status}
            $before=@((Call 'FollowUpB/Recorder?DeviceId=followup-b-a').Messages).Count
            $r=Request "Sessions/$($subjects.a.SessionId)/Playing/Stop" $subjects.a.Headers Post
            $messages=@((Call 'FollowUpB/Recorder?DeviceId=followup-b-a').Messages|Select-Object -Skip $before)
            Row @{Label='Owner can send cleanup Stop after source retirement';Pass=$r.Status -in @(200,204) -and @($messages|Where-Object{$_.StartsWith("Playstate`n")}).Count -eq 1;Status=$r.Status}
            $r=Request 'Sessions/Playing/Stopped' $subjects.a.Headers Post @{ItemId=$published.a.VideoId;MediaSourceId=$published.a.VideoId;PlaySessionId=$subjects.a.PlaySessionId;PositionTicks=0}
            Row @{Label='Owner can report stopped after source retirement';Pass=$r.Status -in @(200,204);Status=$r.Status}
            $stoppedGate=Call 'FollowUpB/Sessions'
            Row @{Label='Retired stop skips exactly one deleted-item userdata write';Pass=$stoppedGate.RetiredStopWritesSkipped -eq 1}
        }
        foreach($owner in @('a','b')){
            if($Revoke -and $owner -eq 'a'){continue}
            $r=Request 'Sessions/Playing/Stopped' $subjects[$owner].Headers Post @{ItemId=$published[$owner].VideoId;MediaSourceId=$published[$owner].VideoId;PlaySessionId=$subjects[$owner].PlaySessionId;PositionTicks=0}
            Row @{Label="$owner stops own private playback";Pass=$r.Status -in @(200,204);Status=$r.Status}
        }
    }
    if($Jobs){
        $syncState=Call 'FollowUpB/Gate' $admin
        Row @{Label='Sync guard remains installed with registered outbound adapters';Pass=[bool]$syncState.Installed;Gate=$syncState}
        $jobIds=@{}
        foreach($owner in @('a','b')){
            Call 'Sessions/Capabilities/Full' $subjects[$owner].Headers Post @{Id=$subjects[$owner].SessionId;SupportsSync=$true;PlayableMediaTypes=@('Video')}|Out-Null
            $created=Call 'Sync/Jobs' $subjects[$owner].Headers Post @{TargetId="followup-b-$owner";ItemIds=@($published[$owner].VideoId);UserId=$subjects[$owner].UserId;Quality='Original'}
            $job=if($created.Job){$created.Job}else{$created}
            $jobIds[$owner]=[string]$job.Id
            Row @{Label="$owner creates actual private Sync for native notifications";Pass=[bool]$job.Id}
        }
        $task=@((Call 'ScheduledTasks')|Where-Object Key -eq 'SyncPrepare')[0]
        Call "ScheduledTasks/Running/$($task.Id)" $admin Post|Out-Null
        $deadline=[DateTime]::UtcNow.AddSeconds(90)
        do{
            $native=Call 'FollowUpB/SyncJobs'
            $pending=@($native|Where-Object{[string]$_.Id -in @($jobIds.Values) -and (@($_.Items).Count -ne 1 -or @($_.Items|Where-Object Status -ne 'ReadyToTransfer').Count)})
            if(-not $pending.Count -and @($native|Where-Object{[string]$_.Id -in @($jobIds.Values)}).Count -eq 2){break}
            Start-Sleep -Milliseconds 100
        }while([DateTime]::UtcNow -lt $deadline)
        if($Ready){Invoke-BReadyNotifications}
        foreach($owner in @('a','b')){
            $other=if($owner -eq 'a'){'b'}else{'a'}
            $job=@($native|Where-Object{[string]$_.Id -eq $jobIds[$owner]})[0]
            Row @{Label="$owner actual Sync reaches native Ready";Pass=@($job.Items).Count -eq 1 -and $job.Items[0].Status -eq 'ReadyToTransfer'}
            $r=Request "Sync/JobItems/$($job.Items[0].Id)/File" $subjects[$owner].Headers
            $sha=[Security.Cryptography.SHA256]::Create()
            try{$bytesHash=[BitConverter]::ToString($sha.ComputeHash([byte[]]$r.Bytes)).Replace('-','')}finally{$sha.Dispose()}
            $sourcePath=$published[$owner].VideoPath
            if($LinuxContainer){
                if(-not $sourcePath.StartsWith('/config/')){throw 'Owned Linux source path required'}
                $sourcePath=[IO.Path]::GetFullPath((Join-Path $root $sourcePath.Substring(8)))
                if(-not $sourcePath.StartsWith([IO.Path]::GetFullPath($root)+[IO.Path]::DirectorySeparatorChar)){throw 'Linux source escaped fixture'}
            }
            Row @{Label="$owner original download still works with event hooks";Pass=$r.Status -eq 200 -and $bytesHash -eq (Get-FileHash $sourcePath).Hash}
            $events=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$owner").Messages|Where-Object{$_.StartsWith('SyncJob')})
            $ownCreated=$false;$ownReady=$false;$foreign=$false
            foreach($event in $events){
                $name=$event.Substring(0,$event.IndexOf("`n"));$payload=$event.Substring($event.IndexOf("`n")+1)|ConvertFrom-Json
                $id=if($payload.Job){[string]$payload.Job.Id}elseif($payload.JobId){[string]$payload.JobId}else{[string]$payload.Id}
                if($id -eq $jobIds[$owner] -and $name -eq 'SyncJobCreated'){$ownCreated=$true}
                if($id -eq $jobIds[$owner] -and $name -eq 'SyncJobItemReady'){$ownReady=$true}
                if($id -eq $jobIds[$other]){$foreign=$true}
            }
            Row @{Label="$owner natural job events preserve owner and exclude foreign jobs";Pass=$ownCreated -and $ownReady -and -not $foreign;OwnCreated=$ownCreated;OwnReady=$ownReady;ForeignDelivered=$foreign}
        }
        foreach($actor in @('a','b')){
            $stamp=[guid]::NewGuid().ToString()
            $before=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$actor").Messages).Count
            $sent=Call 'FollowUpB/EmitJob' $admin Post @{JobId=[long]$jobIds.a;DeviceId="followup-b-$actor";Stamp=$stamp}
            $messages=@((Call "FollowUpB/Recorder?DeviceId=followup-b-$actor").Messages|Select-Object -Skip $before)
            $delivered=@($messages|Where-Object{$_.Contains('BEvent_'+$stamp)}).Count -gt 0
            Row @{Label="A job metadata to $actor device without direct source IDs";Pass=$sent.DirectSourceIdsOmitted -and $delivered -eq ($actor -eq 'a');Delivered=$delivered}
        }
        if($WebSocket){
            $publicStamp=[guid]::NewGuid().ToString();$script:adminJobLeak=$false
            Call 'FollowUpB/AdminControl' $admin Post @{Stamp=$publicStamp}|Out-Null
            $public=WaitSocket $sockets.admin {param($m)
                if($m.MessageType.StartsWith('SyncJob')){$script:adminJobLeak=$true}
                $m.MessageType -eq 'BPublicControl' -and $m.Data.Stamp -eq $publicStamp
            }
            Row @{Label='Admin receives public control without private natural or replayed job events';Pass=$public -and -not $script:adminJobLeak;PrivateJobDelivered=$script:adminJobLeak}
        }
    }
    if($Credentials){
        $u=@($fixture.Users|Where-Object Owner -eq 'a')[0]
        $alternate=Call 'Users/AuthenticateByName' @{Authorization='MediaBrowser Client="B credential alternative",Device="Isolated",DeviceId="followup-b-alternative-a",Version="1"'} Post @{Username=$u.Name;Pw=''}
        $alternateHeaders=@{'X-Emby-Token'=$alternate.AccessToken}
        Call 'FollowUpB/Recorder' $admin Post @{DeviceId='followup-b-alternative-a'}|Out-Null
        Row @{Label='Second native credential binds its own receiver';Pass=[bool](Call 'FollowUpB/BindRecorder' $alternateHeaders Post @{DeviceId='followup-b-alternative-a'}).Bound}
        $forged=Call 'FollowUpB/BindRecorder' $alternateHeaders Post @{DeviceId='followup-b-a'}
        Row @{Label='Another token of the same account cannot rebind the old receiver';Pass=-not $forged.Bound}
        $revoked=Call 'FollowUpB/RevokeReceiverCredential' $subjects.a.Headers Post @{}
        Row @{Label='Native repository revokes only the old receiver token and retains session/account';Pass=$revoked.Inactive -and $revoked.SessionRetained -and $revoked.AccountRetained}
        if($WebSocket){
            $revokedSocket=Call 'FollowUpB/RevokeReceiverCredential' @{'X-Emby-Token'=$wsSubjects.a.Token} Post @{}
            Row @{Label='Native WebSocket credential is revoked while its session remains';Pass=$revokedSocket.Inactive -and $revokedSocket.SessionRetained -and $revokedSocket.AccountRetained}
        }
        Row @{Label='The other credential of the same account remains active';Pass=(Request 'YouTubePlugin/MyProfile' $alternateHeaders).Status -eq 200}
        $oldStart=@((Call 'FollowUpB/Recorder?DeviceId=followup-b-a').Messages).Count
        $newStart=@((Call 'FollowUpB/Recorder?DeviceId=followup-b-alternative-a').Messages).Count
        $privateStamp=[guid]::NewGuid().ToString();$publicStamp=[guid]::NewGuid().ToString()
        Call 'FollowUpB/Emit' $admin Post @{UserIds=@($subjects.a.UserId);ItemIds=@([long]$published.a.VideoId);Stamp=$privateStamp}|Out-Null
        Call 'FollowUpB/Emit' $admin Post @{UserIds=@($subjects.a.UserId);ItemIds=@();Stamp=$publicStamp;Public=$true}|Out-Null
        $oldMessages=@((Call 'FollowUpB/Recorder?DeviceId=followup-b-a').Messages|Select-Object -Skip $oldStart)
        $newMessages=@((Call 'FollowUpB/Recorder?DeviceId=followup-b-alternative-a').Messages|Select-Object -Skip $newStart)
        Row @{Label='Revoked receiver has no private or empty activity despite another valid account token';Pass=@($oldMessages|Where-Object{$_.Contains($privateStamp)}).Count -eq 0 -and @($oldMessages|Where-Object{$_.Contains($publicStamp)}).Count -eq 1}
        Row @{Label='The newly authenticated receiver retains exact private delivery';Pass=@($newMessages|Where-Object{$_.Contains($privateStamp)}).Count -eq 1 -and @($newMessages|Where-Object{$_.Contains($publicStamp)}).Count -eq 1}
        if($WebSocket){
            $script:revokedSocketLeak=$false
            $marker=WaitSocket $sockets.a {param($m) if($m.Data.FixtureControlStamp -eq $privateStamp){$script:revokedSocketLeak=$true};$m.MessageType -eq 'BPublicControl' -and $m.Data.Stamp -eq $publicStamp}
            Row @{Label='Revoked native WebSocket gets a public marker without private activity';Pass=$marker -and -not $script:revokedSocketLeak}
        }
        $subjects.a.Headers=$alternateHeaders
        Call 'FollowUpB/Recorder?DeviceId=followup-b-alternative-a' $admin Delete|Out-Null
    }
    if($Ready){Invoke-BReadyRetirement}
    $gate=Call 'FollowUpB/Events' $admin
    Row @{Label='Actual native controller callbacks filter both shapes';Pass=$gate.Checked -ge 4 -and $gate.Filtered -ge 4;Gate=$gate}
    $completed=$true
}catch{$failure=$_.Exception.GetType().Name;throw}
finally{
    try{
        if($WriterRaces){try{Call 'PersonalChannelsFixture/NativeListWriteGate' $admin Post @{Release=$true}|Out-Null}catch{}}
        try{$gate=Call 'FollowUpB/Events' $admin}catch{}
        $finalSessionGate=$null;if($Sessions){try{$finalSessionGate=Call 'FollowUpB/Sessions' $admin}catch{}}
        foreach($socket in $sockets.Values){try{$socket.Abort();$socket.Dispose()}catch{}}
        foreach($owner in @('a','b')){
            if($subjects.ContainsKey($owner)){
                try{
                    Call "FollowUpB/Recorder?DeviceId=followup-b-$owner" $admin Delete|Out-Null
                    if($WebSocket){Call "FollowUpB/Recorder?DeviceId=followup-b-ws-$owner" $admin Delete|Out-Null}
                    $p=Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers
                    if($p.State -ne 'Deleted'){Call 'YouTubePlugin/MyProfile/Delete' $subjects[$owner].Headers Post @{ExpectedRevision=$p.Revision}|Out-Null}
                    Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects[$owner].UserId}|Out-Null
                }catch{}
            }
        }
        if($adminTestUser){
            try{Call "Users/$($adminTestUser.Id)" $admin Delete|Out-Null;$adminUserGone=(Request "Users/$($adminTestUser.Id)" $admin).Status -eq 404}catch{$adminUserGone=$false}
        }
        if($LinuxContainer){Stop-BLinuxClients|Out-Null}else{& (Join-Path $scripts 'Start-NativeClientFixture.ps1') -Stop|Out-Null}
        $cleanupPath=if($LinuxContainer){Join-Path $root 'client-cleanup.json'}else{Join-Path $scripts 'bin/native-client-cleanup.json'}
        $cleanup=Get-Content $cleanupPath -Raw|ConvertFrom-Json
        $cleanup|Add-Member -NotePropertyName AdminUserGone -NotePropertyValue $adminUserGone
    }finally{
        $client.Dispose()
        @{Completed=$completed;ErrorType=$failure;Observations=$rows.ToArray();FinalGate=$gate;FinalSessionGate=$finalSessionGate;Cleanup=$cleanup;WebSocket=[bool]$WebSocket;Jobs=[bool]$Jobs;Sessions=[bool]$Sessions;Revoke=[bool]$Revoke;Forwarders=[bool]$Forwarders;Credentials=[bool]$Credentials;Ready=[bool]$Ready;Formats=[bool]$Formats;WriterRaces=[bool]$WriterRaces;
          ArtifactMatched=(Get-FileHash $installedPlugin).Hash -eq $hash -and (Get-FileHash $plugin).Hash -eq $hash;
          Scope='Experimental event hook only; controlled native payloads through non-WebSocket recorder; optional WebSocket and natural native library events; B8 remains open'}|ConvertTo-Json -Depth 12|Set-Content -LiteralPath $Output -Encoding UTF8
    }
}
Write-Output ('Event core controls='+$rows.Count+'; completed='+$completed)
