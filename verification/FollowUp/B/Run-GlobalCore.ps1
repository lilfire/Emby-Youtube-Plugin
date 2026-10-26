param([Parameter(Mandatory=$true)][string]$Output,[switch]$KeepOnFailure)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$scripts=Join-Path $repo 'verification/PersonalChannels'
. (Join-Path $scripts 'NativeReadyHelpers.ps1')
$serverControl=$control
if(-not $env:PERSONAL_YOUTUBE_TEST_ROOT -or (Test-Path (Join-Path $root 'data/data/youtube-personal')) -or (Test-Path $Output)){throw 'Fresh owned fixture and unused output required'}
$plugin=Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll';$hash=(Get-FileHash $plugin).Hash
Copy-Item (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') (Join-Path $root 'data/plugins/FollowUpBFixture.dll')
$published=@{};$privateHashes=@{};$dlnaConfig=$null;$gate=$null;$failure=$null;$cleanup=$null;$notificationAttached=$false;$queueStamp=$null
function Row($entry){$rows.Add($entry)|Out-Null;if(-not $entry.Pass){throw ('Global control failed: '+$entry.Label)}}
function Hash($bytes){$sha=[Security.Cryptography.SHA256]::Create();try{[BitConverter]::ToString($sha.ComputeHash([byte[]]$bytes)).Replace('-','')}finally{$sha.Dispose()}}
function StableActivity($path){
    $deadline=[DateTime]::UtcNow.AddSeconds(10)
    do{
        $response=Request $path $admin
        if($response.Status -eq 200){return $response.Text|ConvertFrom-Json}
        if($response.Status -ne 404){throw ('Unexpected activity status '+$response.Status)}
        Start-Sleep -Milliseconds 150
    }while([DateTime]::UtcNow -lt $deadline)
    throw 'No coherent native activity snapshot became available'
}
function PauseActivity($headers){
    $stamp=[guid]::NewGuid().ToString()
    Call 'FollowUpB/ActivityPause' $admin Post @{Action='Arm';Stamp=$stamp}|Out-Null
    $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get,"$base/System/ActivityLog/Entries?Limit=10000&EnableTotalRecordCount=true")
    foreach($key in $headers.Keys){$message.Headers.TryAddWithoutValidation($key,[string]$headers[$key])|Out-Null}
    $message.Headers.TryAddWithoutValidation('X-B-Activity-Pause',$stamp)|Out-Null
    $task=$client.SendAsync($message)
    $deadline=[DateTime]::UtcNow.AddSeconds(8)
    do{$state=Call 'FollowUpB/ActivityPause' $admin Post @{Action='State';Stamp=$stamp};if($state.Paused){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
    Row @{Label='Actual native activity response is paused after its protected snapshot';Pass=$state.Paused -and $state.ProtectedWriter}
    return @{Stamp=$stamp;Task=$task;Message=$message}
}
function FinishActivity($pending,$label){
    Call 'FollowUpB/ActivityPause' $admin Post @{Action='Release';Stamp=$pending.Stamp}|Out-Null
    $response=$null
    try{
        $response=$pending.Task.GetAwaiter().GetResult();$text=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        Row @{Label=$label;Status=[int]$response.StatusCode;Pass=[int]$response.StatusCode -in @(401,403,404) -and -not $text.Contains('B_Global_') -and -not $text.Contains('TotalRecordCount')}
    }finally{if($response){$response.Dispose()};$pending.Message.Dispose()}
}
function Soap($control,$action,$body){
    $envelope='<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"><s:Body><u:'+$action+' xmlns:u="urn:schemas-upnp-org:service:ContentDirectory:1">'+$body+'</u:'+$action+'></s:Body></s:Envelope>'
    $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post,$control)
    $message.Headers.TryAddWithoutValidation('SOAPAction','"urn:schemas-upnp-org:service:ContentDirectory:1#'+$action+'"')|Out-Null
    $message.Content=[Net.Http.StringContent]::new($envelope,[Text.Encoding]::UTF8,'text/xml')
    $response=$null
    try{$response=$client.SendAsync($message).GetAwaiter().GetResult();@{Status=[int]$response.StatusCode;Text=[Net.WebUtility]::HtmlDecode($response.Content.ReadAsStringAsync().GetAwaiter().GetResult())}}
    finally{if($response){$response.Dispose()};$message.Dispose()}
}
function Discover {
    # This isolated server advertises only loopback. Sending on Windows'
    # default LAN interface misses its loopback SSDP publisher after reboot.
    $udp=[Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
    try{
        $udp.Client.SetSocketOption([Net.Sockets.SocketOptionLevel]::IP,[Net.Sockets.SocketOptionName]::MulticastInterface,[Net.IPAddress]::Loopback.GetAddressBytes())
        $udp.Client.ReceiveTimeout=1200
        $packet=[Text.Encoding]::ASCII.GetBytes("M-SEARCH * HTTP/1.1`r`nHOST: 239.255.255.250:1900`r`nMAN: `"ssdp:discover`"`r`nMX: 1`r`nST: urn:schemas-upnp-org:device:MediaServer:1`r`n`r`n")
        $deadline=[DateTime]::UtcNow.AddSeconds(20)
        while([DateTime]::UtcNow -lt $deadline){
            $udp.Send($packet,$packet.Length,[Net.IPEndPoint]::new([Net.IPAddress]::Parse('239.255.255.250'),1900))|Out-Null
            $until=[DateTime]::UtcNow.AddSeconds(2)
            while([DateTime]::UtcNow -lt $until){
                try{
                    $from=[Net.IPEndPoint]::new([Net.IPAddress]::Any,0);$text=[Text.Encoding]::ASCII.GetString($udp.Receive([ref]$from))
                    $match=[regex]::Match($text,'(?im)^LOCATION:\s*(\S+)')
                    if($match.Success -and ([uri]$match.Groups[1].Value).Port -eq $IsolatedTestPort){return $match.Groups[1].Value}
                }catch [Net.Sockets.SocketException]{}
            }
        }
        return $null
    }finally{$udp.Dispose()}
}
try{
    & (Join-Path $scripts 'Start-NativeClientFixture.ps1')|Out-Null
    $fixture=Get-Content (Join-Path $scripts 'bin/native-client-state.json') -Raw|ConvertFrom-Json
    Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
    $productionStartup=(Call 'PersonalChannelsFixture/ProductionServiceGate').Installed
    Row @{Label='Production boundaries are ready after removing competing legacy fixture hooks';Pass=[bool]$productionStartup}
    $preparation=Get-Content (Join-Path $root 'preparation.json') -Raw|ConvertFrom-Json
    if($preparation.HardwareDetectionStartupDisabled){
        $hardware=Call 'FollowUpB/SoftwareFixture'
        Row @{Label='Owned software fixture reads back its exact native GPU-probe suppression';Pass=$hardware.Configured -and $hardware.Installed;Fixture=$hardware}
    }
    foreach($owner in @('a','b')){
        $u=@($fixture.Users|Where-Object Owner -eq $owner)[0]
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B global closure`",Device=`"Isolated`",DeviceId=`"followup-b-global-$owner`",Version=`"1`""} Post @{Username=$u.Name;Pw=''}
        $subjects[$owner]=@{UserId=$u.UserId;Headers=@{'X-Emby-Token'=$login.AccessToken}}
        $policy=(Call "Users/$($u.UserId)").Policy;$policy.EnableAllFolders=$true
        Call "Users/$($u.UserId)/Policy" $admin Post $policy|Out-Null
        Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers Post @{ExpectedRevision=0;Channels=@('UC'+('a'*22))}|Out-Null
        $source=Join-Path (@($fixture.Libraries|Where-Object Owner -eq $owner)[0].Folder) "PrivateNativeVideo_${owner}_client.mp4"
        $published[$owner]=Call 'FollowUpB/Publish' $admin Post @{OwnerUserId=$u.UserId;Source=$source;VideoId=$(if($owner -eq 'a'){'GlobalItemA'}else{'GlobalItemB'})}
        Row @{Label="$owner source attestation";Pass=[bool]$published[$owner].ContentProofRecorded}
        $privateHashes[$owner]=(Get-FileHash $published[$owner].VideoPath).Hash
    }
    $historicalNames=@();$historicalIds=@()
    foreach($owner in @('a','b')){foreach($generationOnly in @($false,$true)){
        $seed=Call 'FollowUpB/GlobalControl' $admin Post @{Stamp=[guid]::NewGuid().ToString();ItemId=[long]$published[$owner].VideoId;ActivityOnly=$true;GenerationOnly=$generationOnly;Historical=$true}
        $historicalNames+=@($seed.ActivityName)
        if(-not $seed.HistoricalStored){throw 'Native repository historical seed was not read back'}
        $historicalIds+=@($seed.HistoricalId)
    }}
    $beforeActivity=Call 'System/ActivityLog/Entries?Limit=10000&EnableTotalRecordCount=true' $admin
    $preGateActivityIds=@($beforeActivity.Items|ForEach-Object Id)+$historicalIds
    Row @{Label='Four native repository historical rows are already filtered by the production global gate';Pass=$historicalIds.Count -eq 4 -and @($beforeActivity.Items|Where-Object Name -in $historicalNames).Count -eq 0}
    $gate=Call 'FollowUpB/Global' $admin Post @{}
    Row @{Label='Global sinks and concrete native DLNA contracts installed';Pass=[bool]$gate.Installed -and [bool]$gate.DlnaInstalled;Gate=$gate}
    $filteredActivity=StableActivity 'System/ActivityLog/Entries?Limit=10000&EnableTotalRecordCount=true'
    Row @{Label='Historical private IDs and generation-only activity are filtered';Pass=@($filteredActivity.Items|Where-Object Name -in $historicalNames).Count -eq 0}
    $page=Call 'System/ActivityLog/Entries?StartIndex=1&Limit=2&EnableTotalRecordCount=true' $admin
    $expected=@($filteredActivity.Items|Select-Object -Skip 1 -First 2|ForEach-Object Id)
    $actual=@($page.Items|ForEach-Object Id)
    Row @{Label='Activity paging and total count follow the filtered history';Pass=($expected -join ',') -eq ($actual -join ',') -and $page.TotalRecordCount -eq $filteredActivity.TotalRecordCount -and $filteredActivity.TotalRecordCount -eq @($filteredActivity.Items).Count}
    $formatted=Request 'System/ActivityLog/Entries?Limit=10000&format=xml' $admin
    Row @{Label='Native XML activity serialization preserves public history without private rows';Status=$formatted.Status;Pass=$formatted.Status -eq 200 -and $formatted.Text -match '<' -and @($historicalNames|Where-Object{$formatted.Text.Contains($_)}).Count -eq 0 -and $formatted.CacheControl -match 'no-store'}
    $aPolicy=(Call "Users/$($subjects.a.UserId)").Policy;$aPolicy.IsAdministrator=$true
    Call "Users/$($subjects.a.UserId)/Policy" $admin Post $aPolicy|Out-Null
    try{
        $aName=@($fixture.Users|Where-Object Owner -eq 'a')[0].Name
        $writerLogin=Call 'Users/AuthenticateByName' @{Authorization='MediaBrowser Client="B activity writer",Device="Isolated",DeviceId="followup-b-activity",Version="1"'} Post @{Username=$aName;Pw=''}
        $writerHeaders=@{'X-Emby-Token'=$writerLogin.AccessToken}
        $positive=Request 'System/ActivityLog/Entries?Limit=10000' $writerHeaders
        Row @{Label='The exact activity credential works before native revocation';Pass=$positive.Status -eq 200}
        $pending=PauseActivity $writerHeaders
        $revoked=Call 'FollowUpB/RevokeReceiverCredential' $writerHeaders Post @{}
        Row @{Label='Activity writer credential is actually revoked with account and native session retained';Pass=$revoked.Inactive -and $revoked.AccountRetained -and $revoked.SessionRetained}
        FinishActivity $pending 'Revoked activity credential cannot write an already prepared response'
    }finally{
        if($pending){try{Call 'FollowUpB/ActivityPause' $admin Post @{Action='Release';Stamp=$pending.Stamp}|Out-Null}catch{}}
        $aPolicy.IsAdministrator=$false;Call "Users/$($subjects.a.UserId)/Policy" $admin Post $aPolicy|Out-Null
    }
    $publicLibrary=@($fixture.Libraries|Where-Object Owner -eq 'a')[0]
    $publicItem=@((Call "Items?ParentId=$($publicLibrary.LibraryId)&Recursive=true&IncludeItemTypes=Video&Limit=1").Items)[0]
    $source=Join-Path $publicLibrary.Folder 'PrivateNativeVideo_a_client.mp4';$publicHash=(Get-FileHash $source).Hash
    foreach($actor in @('public','a','b')){
        $stamp=[guid]::NewGuid().ToString();$id=if($actor -eq 'public'){$publicItem.Id}else{$published[$actor].VideoId}
        $result=Call 'FollowUpB/GlobalControl' $admin Post @{Stamp=$stamp;ItemId=[long]$id}
        Row @{Label="$actor native notifier delivery";Pass=$result.NotificationDeliveries -eq [int]($actor -eq 'public');Deliveries=$result.NotificationDeliveries}
        $log=Call 'System/ActivityLog/Entries?Limit=1000' $admin
        $hits=@($log.Items|Where-Object Name -eq ('B_Global_'+$stamp)).Count
        Row @{Label="$actor native activity persistence";Pass=$hits -eq [int]($actor -eq 'public');Entries=$hits}
    }
    foreach($owner in @('a','b')){
        $stamp=[guid]::NewGuid().ToString()
        $result=Call 'FollowUpB/GlobalControl' $admin Post @{Stamp=$stamp;ItemId=[long]$published[$owner].VideoId;GenerationOnly=$true}
        Row @{Label="$owner generation-only notification has no global delivery";Pass=$result.NotificationDeliveries -eq 0}
        $log=Call 'System/ActivityLog/Entries?Limit=1000' $admin
        Row @{Label="$owner generation-only activity is not persisted";Pass=@($log.Items|Where-Object{$_.Name -like ('B_Global_'+$stamp+'*')}).Count -eq 0}
    }
    $beforeNatural=Call 'FollowUpB/Global'
    $subscription=Call 'FollowUpB/NotificationRecorder' $admin Post @{}
    $notificationAttached=$true
    Row @{Label='Actual native notifier subscribes to library events';Pass=[bool]$subscription.Attached -and $subscription.Events -eq 3}
    Call 'FollowUpB/TouchItems' $admin Post @{ItemIds=@([long]$publicItem.Id,[long]$published.a.VideoId,[long]$published.b.VideoId)}|Out-Null
    $deadline=[DateTime]::UtcNow.AddSeconds(50)
    do{
        $natural=Call 'FollowUpB/NotificationRecorder'
        $now=Call 'FollowUpB/Global'
        if(@($natural.Items) -contains [string]$publicItem.Id -and $now.NotificationsDropped -ge ($beforeNatural.NotificationsDropped+2)){break}
        Start-Sleep -Milliseconds 200
    }while([DateTime]::UtcNow -lt $deadline)
    Row @{Label='Natural public library event reaches actual queued notifier callback';Pass=@($natural.Items) -contains [string]$publicItem.Id -and $now.QueueChecks -gt $beforeNatural.QueueChecks}
    Row @{Label='Natural private library events are blocked before global delivery';Pass=$now.NotificationsDropped -ge ($beforeNatural.NotificationsDropped+2) -and @($natural.Items|Where-Object{$_ -in @([string]$published.a.VideoId,[string]$published.b.VideoId)}).Count -eq 0}
    Call 'FollowUpB/NotificationRecorder' $admin Delete|Out-Null;$notificationAttached=$false
    $bLibrary=@($fixture.Libraries|Where-Object Owner -eq 'b')[0]
    $queueItem=@((Call "Items?ParentId=$($bLibrary.LibraryId)&Recursive=true&IncludeItemTypes=Video&Limit=1").Items)[0]
    $queueOriginal=Join-Path $bLibrary.Folder 'PrivateNativeVideo_b_client.mp4';$queueOriginalHash=(Get-FileHash $queueOriginal).Hash
    $publicQueue=Call 'FollowUpB/GlobalControl' $admin Post @{Stamp=[guid]::NewGuid().ToString();ItemId=[long]$queueItem.Id}
    Row @{Label='The exact queued source has a working native public notifier before reclassification';Pass=$publicQueue.NotificationDeliveries -eq 1}
    $queueStamp=[guid]::NewGuid().ToString();$queueBefore=Call 'FollowUpB/Global'
    Call 'FollowUpB/LateQueue' $admin Post @{Action='Arm';Stamp=$queueStamp;ItemId=[long]$queueItem.Id;PrivateId=[long]$published.a.VideoId}|Out-Null
    Call 'FollowUpB/LateQueue' $admin Post @{Action='Enqueue';Stamp=$queueStamp}|Out-Null
    $deadline=[DateTime]::UtcNow.AddSeconds(8)
    do{$queued=Call 'FollowUpB/LateQueue' $admin Post @{Action='State';Stamp=$queueStamp};if($queued.Paused){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
    Row @{Label='Actual native notification queue pauses immediately before the protected concrete delivery';Pass=$queued.Paused -and -not $queued.SubmissionFailed -and $queued.Deliveries -eq 0}
    $repointed=Call 'FollowUpB/LateQueue' $admin Post @{Action='Repoint';Stamp=$queueStamp}
    Row @{Label='The real queued native item is repointed to an attested private source before callback';Pass=$repointed.SourceRepointed}
    Call 'FollowUpB/LateQueue' $admin Post @{Action='Release';Stamp=$queueStamp}|Out-Null
    $deadline=[DateTime]::UtcNow.AddSeconds(10)
    do{
        $queued=Call 'FollowUpB/LateQueue' $admin Post @{Action='State';Stamp=$queueStamp};$afterQueue=Call 'FollowUpB/Global'
        if(-not $queued.Paused -and $afterQueue.QueueDrops -gt $queueBefore.QueueDrops){break};Start-Sleep -Milliseconds 100
    }while([DateTime]::UtcNow -lt $deadline)
    Row @{Label='A queued formerly public payload is denied by the production final notifier callback';Pass=-not $queued.Paused -and -not $queued.SubmissionFailed -and $queued.Deliveries -eq 0 -and $afterQueue.QueueChecks -gt $queueBefore.QueueChecks -and $afterQueue.QueueDrops -gt $queueBefore.QueueDrops;Gate=$afterQueue}
    Row @{Label='Late source reclassification preserves the original public file bytes';Pass=(Get-FileHash $queueOriginal).Hash -eq $queueOriginalHash}
    $dlnaConfig=Call 'System/Configuration/dlna'
    $config=Call 'System/Configuration/dlna'
    foreach($pair in @(@('EnableServer',$true),@('EnablePlayTo',$false),@('DefaultUserId',$subjects.a.UserId))){$config|Add-Member NoteProperty $pair[0] $pair[1] -Force}
    Call 'System/Configuration/dlna' $admin Post $config|Out-Null
    $location=Discover
    Row @{Label='Actual SSDP M-SEARCH discovers the owned native server';Pass=[bool]$location}
    $descriptionUri=[uri]$location
    $localDescription=[uri]::new("http://127.0.0.1:$IsolatedTestPort"+$descriptionUri.PathAndQuery)
    $description=$client.GetStringAsync($localDescription).GetAwaiter().GetResult()
    $controlPath=[regex]::Match($description,'<serviceType>urn:schemas-upnp-org:service:ContentDirectory:1</serviceType>[\s\S]*?<controlURL>([^<]+)</controlURL>').Groups[1].Value
    Row @{Label='Discovered description exposes ContentDirectory';Pass=[bool]$controlPath}
    $control=if($controlPath -match '^https?://'){[uri]::new([uri]$controlPath).PathAndQuery}else{$controlPath}
    $control="http://127.0.0.1:$IsolatedTestPort/"+$control.TrimStart('/')
    $browse=Soap $control 'Browse' '<ObjectID>0</ObjectID><BrowseFlag>BrowseDirectChildren</BrowseFlag><Filter>*</Filter><StartingIndex>0</StartingIndex><RequestedCount>200</RequestedCount><SortCriteria></SortCriteria>'
    Row @{Label='Public DLNA root browse works';Pass=$browse.Status -eq 200 -and $browse.Text.Contains('BrowseResponse');Status=$browse.Status}
    $search=Soap $control 'Search' '<ContainerID>0</ContainerID><SearchCriteria>upnp:class derivedfrom "object.item.videoItem"</SearchCriteria><Filter>*</Filter><StartingIndex>0</StartingIndex><RequestedCount>500</RequestedCount><SortCriteria></SortCriteria>'
    Row @{Label='Actual DLNA search keeps public media and excludes both private owners';Pass=$search.Status -eq 200 -and $search.Text.Contains('SearchResponse') -and $search.Text.Contains($publicItem.Name) -and -not $search.Text.Contains($published.a.Name) -and -not $search.Text.Contains($published.b.Name);Status=$search.Status}
    foreach($owner in @('a','b')){
        foreach($id in @($published[$owner].VideoId,$published[$owner].VideoGuid)){
            $meta=Soap $control 'Browse' ('<ObjectID>'+$id+'</ObjectID><BrowseFlag>BrowseMetadata</BrowseFlag><Filter>*</Filter><StartingIndex>0</StartingIndex><RequestedCount>1</RequestedCount><SortCriteria></SortCriteria>')
            Row @{Label="$owner private DLNA reference is unavailable (Guid=$(([string]$id).Length -gt 20))";Pass=-not $meta.Text.Contains($published[$owner].Name) -and -not $meta.Text.Contains('<res ');Status=$meta.Status}
        }
    }
    $meta=Soap $control 'Browse' ('<ObjectID>'+$publicItem.Id+'</ObjectID><BrowseFlag>BrowseMetadata</BrowseFlag><Filter>*</Filter><StartingIndex>0</StartingIndex><RequestedCount>1</RequestedCount><SortCriteria></SortCriteria>')
    # SOAP Result contains escaped DIDL XML; res is XML text inside that DIDL.
    $resource=[Net.WebUtility]::HtmlDecode([regex]::Match($meta.Text,'<res[^>]*>([^<]+)</res>').Groups[1].Value)
    Row @{Label='Public DLNA item has actual resource URL';Pass=$meta.Status -eq 200 -and [bool]$resource -and $meta.Text.Contains($publicItem.Name);Status=$meta.Status}
    $resourceUri=[uri]$resource
    $relative=$resourceUri.PathAndQuery -replace '^/emby/',''
    $bytes=Request $relative @{}
    Row @{Label='Public DLNA resource returns exact native media bytes';Pass=$bytes.Status -eq 200 -and (Hash $bytes.Bytes) -eq $publicHash;Status=$bytes.Status}
    # Native may issue an anonymous resource URL. Reuse the actual resource
    # context for negatives instead of inventing a token the server did not send.
    $queryNames=@($resourceUri.Query.TrimStart('?').Split('&')|Where-Object{$_}|ForEach-Object{($_ -split '=',2)[0]})
    Row @{Label='Actual DLNA resource context retained for private controls';Pass=[bool]$relative;QueryNames=$queryNames}
    foreach($owner in @('a','b')){
        $privateResource=$relative.Replace([string]$publicItem.Id,[string]$published[$owner].VideoId)
        $r=Request $privateResource @{}
        Row @{Label="Actual DLNA resource context cannot retrieve $owner private bytes";Pass=$r.Status -in @(401,403,404) -and (Hash $r.Bytes) -ne $privateHashes[$owner];Status=$r.Status}
    }
    $pending=PauseActivity $admin
    $p=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers
    Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$p.Revision}|Out-Null
    Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects.a.UserId}|Out-Null
    FinishActivity $pending 'Changed source authority prevents an already prepared activity page and count from being written'
    foreach($phase in @('Retired','Restarted')){
        if($phase -eq 'Restarted'){
            $beforePid=[int](Get-Content (Join-Path $root 'server.pid'))
            & $serverControl -Stop|Out-Null;& $serverControl|Out-Null
            $deadline=[DateTime]::UtcNow.AddSeconds(60)
            do{try{$guard=Call 'PersonalChannelsFixture/Guard';if($guard.Ready){break}}catch{};Start-Sleep -Milliseconds 200}while([DateTime]::UtcNow -lt $deadline)
            Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
            $reinstalled=Call 'FollowUpB/Global' $admin Post @{}
            Row @{Label='Actual restart restores concrete global/DLNA hooks';Pass=[bool]$reinstalled.DlnaInstalled -and [int](Get-Content (Join-Path $root 'server.pid')) -ne $beforePid}
            Row @{Label='Native SSDP discovery works after actual restart';Pass=[bool](Discover)}
        }
        $publicReplay=Request $relative @{}
        $activityReplay=Call 'System/ActivityLog/Entries?Limit=10000&EnableTotalRecordCount=true' $admin
        Row @{Label="$phase historical private activity remains filtered";Pass=@($activityReplay.Items|Where-Object Name -in $historicalNames).Count -eq 0}
        Row @{Label="$phase public DLNA retained resource still returns exact bytes";Pass=$publicReplay.Status -eq 200 -and (Hash $publicReplay.Bytes) -eq $publicHash;Status=$publicReplay.Status}
        foreach($owner in @('a','b')){
            $meta=Soap $control 'Browse' ('<ObjectID>'+$published[$owner].VideoId+'</ObjectID><BrowseFlag>BrowseMetadata</BrowseFlag><Filter>*</Filter><StartingIndex>0</StartingIndex><RequestedCount>1</RequestedCount><SortCriteria></SortCriteria>')
            Row @{Label="$phase $owner private DLNA metadata stays unavailable";Pass=-not $meta.Text.Contains($published[$owner].Name) -and -not $meta.Text.Contains('<res ');Status=$meta.Status}
            $r=Request ($relative.Replace([string]$publicItem.Id,[string]$published[$owner].VideoId)) @{}
            Row @{Label="$phase $owner retained DLNA byte context is denied";Pass=$r.Status -in @(401,403,404) -and (Hash $r.Bytes) -ne $privateHashes[$owner];Status=$r.Status}
        }
    }
    $gate=Call 'FollowUpB/Global'
    Row @{Label='Real sink denials, queued delivery and DLNA scoped queries were observed';Pass=$beforeNatural.NotificationsDropped -ge 2 -and $beforeNatural.ActivitiesDropped -ge 2 -and $now.QueueChecks -ge 2 -and $gate.DlnaRequests -ge 2;Gate=$gate}
    $completed=$true
}catch{$failure=$_.Exception.GetType().Name;throw}
finally{
    try{
        if($queueStamp){try{Call 'FollowUpB/LateQueue' $admin Post @{Action='Release';Stamp=$queueStamp}|Out-Null}catch{}}
        if($failure -and $KeepOnFailure){
            try{$gate=Call 'FollowUpB/Global'}catch{}
            $cleanup=@{RetainedForDiagnosis=$true;ServerStopped=$false}
        }else{
        if($notificationAttached){try{Call 'FollowUpB/NotificationRecorder' $admin Delete|Out-Null}catch{}}
        if($dlnaConfig){try{Call 'System/Configuration/dlna' $admin Post $dlnaConfig|Out-Null}catch{}}
        foreach($owner in @('a','b')){if($subjects.ContainsKey($owner)){try{
            $p=Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers
            if($p.State -ne 'Deleted'){Call 'YouTubePlugin/MyProfile/Delete' $subjects[$owner].Headers Post @{ExpectedRevision=$p.Revision}|Out-Null}
            Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects[$owner].UserId}|Out-Null
        }catch{}}}
        try{$gate=Call 'FollowUpB/Global'}catch{}
        & (Join-Path $scripts 'Start-NativeClientFixture.ps1') -Stop|Out-Null
        $cleanup=Get-Content (Join-Path $scripts 'bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
        }
    }finally{
        $client.Dispose()
        @{Completed=$completed;ErrorType=$failure;Observations=$rows.ToArray();Gate=$gate;ObservedGlobalSinks=$now;Cleanup=$cleanup;HistoricalActivityNames=$historicalNames;PreGateActivityIds=$preGateActivityIds;
          FixtureHeapLimit=$env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT;HardwareDetectionStartupDisabled=[bool]$preparation.HardwareDetectionStartupDisabled;
          ArtifactMatched=(Get-FileHash $plugin).Hash -eq $hash -and (Get-FileHash (Join-Path $root 'data/plugins/Emby.YouTubePlugin.dll')).Hash -eq $hash;
          Scope='Native notification queue/recorder, activity repository and actual DLNA SSDP/SOAP/resource controls'}|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $Output -Encoding UTF8
    }
}
Write-Output ('Global controls='+$rows.Count+'; completed='+$completed)
