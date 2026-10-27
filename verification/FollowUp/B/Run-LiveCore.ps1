param([Parameter(Mandatory=$true)][string]$Output,[switch]$Restart,[switch]$Revocation,[switch]$Transcoding,[switch]$ContractLoss,[switch]$EncodingRevoke,[switch]$EncodingStop)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$scripts=Join-Path $repo 'verification/PersonalChannels'
. (Join-Path $scripts 'NativeReadyHelpers.ps1')
. (Join-Path $PSScriptRoot 'LiveRevocationControls.ps1')
. (Join-Path $repo 'verification/FollowUp/D/Closure/EncodingStopControls.ps1')
if($Restart -and $Revocation){throw 'Restart and revocation use independent fresh fixtures'}
if($Transcoding -and ($Restart -or $Revocation)){throw 'Transcoding uses its own fresh fixture'}
if($ContractLoss -and ($Transcoding -or $Restart -or $Revocation)){throw 'Contract loss uses its own fresh fixture'}
if($EncodingRevoke -and ($ContractLoss -or $Transcoding -or $Restart -or $Revocation)){throw 'Active native encoding uses its own fresh fixture'}
if($EncodingStop -and ($EncodingRevoke -or $ContractLoss -or $Transcoding -or $Restart -or $Revocation)){throw 'Encoding-stop authority uses its own fresh fixture'}
if(-not $env:PERSONAL_YOUTUBE_TEST_ROOT -or (Test-Path (Join-Path $root 'data/data/youtube-personal')) -or (Test-Path $Output)){throw 'Fresh owned fixture and unused evidence path required'}
$plugin=Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll';$hash=(Get-FileHash $plugin).Hash
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') -Destination (Join-Path $root 'data/plugins/FollowUpBFixture.dll')
$published=@{};$live=@{};$privateHashes=@{};$failure=$null;$cleanup=$null;$finalGate=$null;$providerAttached=$false
function Row($entry){$rows.Add($entry)|Out-Null;if(-not $entry.Pass){throw ('Native live control failed: '+$entry.Label)}}
function Hash($bytes){$sha=[Security.Cryptography.SHA256]::Create();try{[BitConverter]::ToString($sha.ComputeHash([byte[]]$bytes)).Replace('-','')}finally{$sha.Dispose()}}
$deviceProfile=@{Name='B native file live';DirectPlayProfiles=@(@{Container='mp4';Type='Video';VideoCodec='h264';AudioCodec='aac'});TranscodingProfiles=@(@{Container='mp4';Type='Video';VideoCodec='mpeg4';AudioCodec='aac';Context='Streaming';Protocol='http'})}
function Discover($owner){
    $r=Request "Items/$($published[$owner].VideoId)/PlaybackInfo" $subjects[$owner].Headers Post @{UserId=$subjects[$owner].UserId;DeviceProfile=$deviceProfile;AutoOpenLiveStream=$false;EnableDirectPlay=$true;EnableDirectStream=$true;EnableTranscoding=$true}
    $info=$null;try{$info=$r.Text|ConvertFrom-Json}catch{}
    $sources=@($info.MediaSources|Where-Object{$_.RequiresOpening -and $_.OpenToken -like 'pyt-open-v1-*'})
    $consumer=[guid]::Empty;$valid=[guid]::TryParse([string]$info.PlaySessionId,[ref]$consumer)
    Row @{Label="$owner native playback discovery exposes one owned opaque provider offer";Status=$r.Status;Pass=$r.Status -eq 200 -and $sources.Count -eq 1 -and $valid -and $consumer -ne [guid]::Empty;Gate=(Call 'FollowUpB/LiveGate')}
    return @{Source=$sources[0];Consumer=$consumer.ToString('N')}
}
function OpenBody($owner,$offer){return @{ItemId=[long]$published[$owner].VideoId;UserId=$subjects[$owner].UserId;OpenToken=$offer.Source.OpenToken;PlaySessionId=$offer.Consumer;DeviceProfile=$deviceProfile;EnableDirectPlay=$true;EnableDirectStream=$true;EnableTranscoding=$true;AllowVideoStreamCopy=$true;AllowAudioStreamCopy=$true}}
function LiveRoute($owner,$entry){return "Videos/$($published[$owner].VideoId)/stream.mp4?Static=true&MediaSourceId=$([uri]::EscapeDataString($entry.Source.Id))&LiveStreamId=$([uri]::EscapeDataString($entry.Source.LiveStreamId))&PlaySessionId=$($entry.Consumer)"}
try{
    & (Join-Path $scripts 'Start-NativeClientFixture.ps1')|Out-Null
    $fixture=Get-Content (Join-Path $scripts 'bin/native-client-state.json') -Raw|ConvertFrom-Json
    $startup=@{Events=(Call 'FollowUpB/Events');Sessions=(Call 'FollowUpB/Sessions');Global=(Call 'FollowUpB/Global');Live=(Call 'FollowUpB/LiveGate')}
    Row @{Label='Plugin startup installs all outbound boundaries before fixture installation calls';Pass=$startup.Events.Installed -and $startup.Sessions.Installed -and $startup.Global.Installed -and $startup.Global.DlnaInstalled -and $startup.Live.Installed;Startup=$startup}
    Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
    $software=Call 'FollowUpB/SoftwareFixture' $admin Post @{}
    Row @{Label='Native software capabilities and codecs are initialized in the marked fixture';Pass=$software.Installed -and $software.NativeSoftwareCapabilitiesReady -and $software.NativeSoftwareCodecsReady}
    $encodingOptions=Call 'System/Configuration/encoding'
    $encodingOptions|Add-Member -NotePropertyName EncodingThreadCount -NotePropertyValue 2 -Force
    Call 'System/Configuration/encoding' $admin Post $encodingOptions|Out-Null
    Row @{Label='Owned fixture bounds native encoding threads through its actual configuration';Pass=(Call 'System/Configuration/encoding').EncodingThreadCount -eq 2}
    foreach($owner in @('a','b')){
        $u=@($fixture.Users|Where-Object Owner -eq $owner)[0]
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B native live`",Device=`"Isolated`",DeviceId=`"followup-b-live-$owner`",Version=`"1`""} Post @{Username=$u.Name;Pw=''}
        $subjects[$owner]=@{UserId=$u.UserId;Headers=@{'X-Emby-Token'=$login.AccessToken};SessionId=$login.SessionInfo.Id}
        $policy=(Call "Users/$($u.UserId)").Policy;$policy.EnableAllFolders=$true
        Call "Users/$($u.UserId)/Policy" $admin Post $policy|Out-Null
        Call 'Sessions/Capabilities/Full' $subjects[$owner].Headers Post @{Id=$login.SessionInfo.Id;PlayableMediaTypes=@('Video');DeviceProfile=$deviceProfile}|Out-Null
        Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers Post @{ExpectedRevision=0;Channels=@('UC'+('a'*22))}|Out-Null
        $source=Join-Path (@($fixture.Libraries|Where-Object Owner -eq $owner)[0].Folder) "PrivateNativeVideo_${owner}_client.mp4"
        if($Revocation -or (($EncodingRevoke -or $EncodingStop) -and $owner -eq 'a')){
            $seconds=if($EncodingRevoke -or $EncodingStop){60}else{8}
            & (Join-Path $root 'server/system/ffmpeg.exe') -hide_banner -loglevel error -f lavfi -i "testsrc2=s=320x180:r=25:d=$seconds" -f lavfi -i 'anullsrc=r=44100:cl=stereo' -t $seconds -c:v libx264 -threads 2 -preset ultrafast -crf 18 -pix_fmt yuv420p -c:a aac -y $source
            if($LASTEXITCODE -ne 0 -or (Get-Item -LiteralPath $source).Length -le 131072){throw 'Large synthetic live source generation failed'}
        }
        $published[$owner]=Call 'FollowUpB/Publish' $admin Post @{OwnerUserId=$u.UserId;Source=$source;VideoId=$(if($owner -eq 'a'){'LiveVideoA1'}else{'LiveVideoB1'})}
        $privateHashes[$owner]=(Get-FileHash -LiteralPath $published[$owner].VideoPath).Hash
        Row @{Label="$owner actual publication attests the native file source";Pass=[bool]$published[$owner].ContentProofRecorded}
    }
    $attached=Call 'FollowUpB/LiveFixture' $admin Post @{Action='Attach'};$providerAttached=$true
    Row @{Label='A concrete file provider is registered in the actual native provider registry';Pass=$attached.Attached}
    $gate=Call 'FollowUpB/LiveGate' $admin Post @{}
    Row @{Label='Native live source/provider contracts and runtime call bridge are installed';Pass=$gate.Installed;Gate=$gate}
    $publicItem=@($fixture.Libraries|Where-Object Owner -eq 'a')[0]
    $publicSource=Call "FollowUpB/LiveFixture?Action=PublicSource&ItemId=$($publicItem.VideoId)"
    $publicConsumer=[guid]::NewGuid().ToString('N')
    $r=Request 'LiveStreams/Open' $subjects.a.Headers Post @{ItemId=[long]$publicItem.VideoId;UserId=$subjects.a.UserId;OpenToken=$publicSource.OpenToken;PlaySessionId=$publicConsumer;DeviceProfile=$deviceProfile;EnableDirectPlay=$true;EnableDirectStream=$true;EnableTranscoding=$true}
    $publicOpened=$null;try{$publicOpened=$r.Text|ConvertFrom-Json}catch{}
    Row @{Label='Public native provider opens with its native reference';Status=$r.Status;Pass=$r.Status -eq 200 -and $publicOpened.MediaSource.LiveStreamId -and $publicOpened.MediaSource.LiveStreamId -notlike 'pyt-live-v1-*'}
    $publicRoute="Videos/$($publicItem.VideoId)/stream.mp4?Static=true&MediaSourceId=$([uri]::EscapeDataString($publicOpened.MediaSource.Id))&LiveStreamId=$([uri]::EscapeDataString($publicOpened.MediaSource.LiveStreamId))&PlaySessionId=$publicConsumer"
    $publicHash=(Get-FileHash -LiteralPath (Join-Path $publicItem.Folder 'PrivateNativeVideo_a_client.mp4')).Hash
    $r=Request $publicRoute $subjects.a.Headers
    Row @{Label='Public native live push writer still returns the exact public source';Status=$r.Status;Pass=$r.Status -eq 200 -and (Hash $r.Bytes) -eq $publicHash}
    $r=Request 'LiveStreams/Close' $subjects.a.Headers Post @{LiveStreamId=$publicOpened.MediaSource.LiveStreamId;PlaySessionId=$publicConsumer}
    Row @{Label='Public native consumer closes normally';Status=$r.Status;Pass=$r.Status -in @(200,204)}
    foreach($owner in @('a','b')){
        $other=if($owner -eq 'a'){'b'}else{'a'}
        $offer=Discover $owner
        $raw=Call "FollowUpB/LiveFixture?Action=RawReferences&ItemId=$($published[$owner].VideoId)"
        $forged=OpenBody $owner $offer;$forged.ItemId=[long]$publicItem.VideoId;$forged.OpenToken=$raw.NativeOpenToken
        $r=Request 'LiveStreams/Open' $subjects[$owner].Headers Post $forged
        Row @{Label="$owner cannot open a private provider token using a public item ID";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        $r=Request "Items/$($published[$owner].VideoId)/PlaybackInfo" $subjects[$other].Headers Post @{UserId=$subjects[$other].UserId;DeviceProfile=$deviceProfile;AutoOpenLiveStream=$false}
        Row @{Label="$other cannot discover $owner private live offers";Status=$r.Status;Pass=$r.Status -in @(401,403,404) -and -not $r.Text.Contains('pyt-open-v1-')}
        foreach($actor in @($other,'serverkey','anonymous')){
            $headers=if($actor -eq 'serverkey'){$admin}elseif($actor -eq 'anonymous'){@{}}else{$subjects[$actor].Headers}
            $body=OpenBody $owner $offer;$body.UserId=if($actor -eq $other){$subjects[$other].UserId}else{$subjects[$owner].UserId}
            $r=Request 'LiveStreams/Open' $headers Post $body
            Row @{Label="$actor cannot consume the $owner opaque native offer";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        }
        $wrong=OpenBody $owner $offer;$wrong.PlaySessionId=[guid]::NewGuid().ToString('N')
        $r=Request 'LiveStreams/Open' $subjects[$owner].Headers Post $wrong
        Row @{Label="$owner cannot bind an offer to a different consumer";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        foreach($nativeToken in @($raw.NativeOpenToken,$raw.NativeOpenToken.ToUpperInvariant())){
            $body=OpenBody $owner $offer;$body.OpenToken=$nativeToken
            $r=Request 'LiveStreams/Open' $subjects[$owner].Headers Post $body
            Row @{Label="$owner cannot bypass the opaque offer with a raw native token or case variant";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        }
        $r=Request 'LiveStreams/Open' $subjects[$owner].Headers Post (OpenBody $owner $offer)
        $opened=$null;try{$opened=$r.Text|ConvertFrom-Json}catch{}
        Row @{Label="$owner opens the actual native provider after rejected foreign/consumer attempts";Status=$r.Status;
            Pass=$r.Status -eq 200 -and $opened.MediaSource.LiveStreamId -like 'pyt-live-v1-*' -and $opened.MediaSource.Path -eq $published[$owner].VideoPath;Gate=(Call 'FollowUpB/LiveGate')}
        $live[$owner]=@{Source=$opened.MediaSource;Consumer=$offer.Consumer}
        $raw=Call "FollowUpB/LiveFixture?Action=RawReferences&ItemId=$($published[$owner].VideoId)"
        $live[$owner].Raw=$raw
        $r=Request 'LiveStreams/Open' $subjects[$owner].Headers Post (OpenBody $owner $offer)
        Row @{Label="$owner consumed offer cannot be replayed";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        $r=Request "LiveStreams/MediaInfo?PlaySessionId=$($offer.Consumer)" $subjects[$owner].Headers Post @{LiveStreamId=$opened.MediaSource.LiveStreamId}
        $info=$null;try{$info=$r.Text|ConvertFrom-Json}catch{}
        Row @{Label="$owner receives native media info through its owned live reference";Status=$r.Status;Pass=$r.Status -eq 200 -and $info.LiveStreamId -eq $opened.MediaSource.LiveStreamId -and $info.Path -eq $published[$owner].VideoPath}
        $path=LiveRoute $owner $live[$owner]
        $wrongConsumer=[guid]::NewGuid().ToString('N')
        $r=Request ($path.Replace($offer.Consumer,$wrongConsumer)) $subjects[$owner].Headers
        Row @{Label="$owner cannot read live bytes using a different consumer";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        $r=Request "LiveStreams/MediaInfo?PlaySessionId=$wrongConsumer" $subjects[$owner].Headers Post @{LiveStreamId=$opened.MediaSource.LiveStreamId}
        Row @{Label="$owner cannot read live metadata using a different consumer";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        $r=Request 'LiveStreams/Close' $subjects[$owner].Headers Post @{LiveStreamId=$opened.MediaSource.LiveStreamId;PlaySessionId=$wrongConsumer}
        Row @{Label="$owner cannot close a different native consumer";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        $r=Request $path $subjects[$owner].Headers
        Row @{Label="$owner receives exact private bytes through the native live HTTP transport";Status=$r.Status;Pass=$r.Status -eq 200 -and (Hash $r.Bytes) -eq $privateHashes[$owner] -and $r.CacheControl -match 'no-store';Gate=(Call 'FollowUpB/LiveGate')}
        $range=@{'X-Emby-Token'=$subjects[$owner].Headers['X-Emby-Token'];Range='bytes=4-23'}
        $r=Request $path $range
        $expected=[IO.File]::ReadAllBytes($published[$owner].VideoPath)[4..23]
        Row @{Label="$owner live HTTP range returns the exact checked byte slice";Status=$r.Status;Pass=$r.Status -eq 206 -and $r.Bytes.Length -eq 20 -and (Hash $r.Bytes) -eq (Hash $expected)}
        foreach($actor in @($other,'serverkey','anonymous')){
            $headers=if($actor -eq 'serverkey'){$admin}elseif($actor -eq 'anonymous'){@{}}else{$subjects[$actor].Headers}
            $r=Request $path $headers
            Row @{Label="$actor has no $owner private live bytes";Status=$r.Status;Pass=$r.Status -in @(401,403,404) -and (Hash $r.Bytes) -ne $privateHashes[$owner]}
            $r=Request "LiveStreams/MediaInfo?PlaySessionId=$($offer.Consumer)" $headers Post @{LiveStreamId=$opened.MediaSource.LiveStreamId}
            Row @{Label="$actor has no $owner native private live metadata";Status=$r.Status;Pass=$r.Status -in @(401,403,404) -and -not $r.Text.Contains('pyt-live-v1-')}
            $r=Request 'LiveStreams/Close' $headers Post @{LiveStreamId=$opened.MediaSource.LiveStreamId;PlaySessionId=$offer.Consumer}
            Row @{Label="$actor cannot close the $owner native consumer";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        }
        foreach($nativeId in @($raw.NativeLiveId,$raw.NativeLiveId.ToUpperInvariant())){
            $r=Request "LiveStreams/MediaInfo?PlaySessionId=$($offer.Consumer)" $subjects[$owner].Headers Post @{LiveStreamId=$nativeId}
            Row @{Label="$owner cannot read a raw private native live ID or case variant";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
            foreach($route in @("Audio/$($published[$owner].VideoId)/stream.mp3","Videos/$($published[$owner].VideoId)/master.m3u8")){
                $r=Request ($route+"?LiveStreamId=$([uri]::EscapeDataString($nativeId))&PlaySessionId=$($offer.Consumer)&MediaSourceId=$([uri]::EscapeDataString($opened.MediaSource.Id))") $subjects[$owner].Headers
                Row @{Label="$owner raw private live ID cannot bypass ownership through an alternate native audio or HLS route";Status=$r.Status;Pass=$r.Status -in @(401,403,404) -and -not $r.Text.Contains($nativeId) -and (Hash $r.Bytes) -ne $privateHashes[$owner]}
            }
        }
        $r=Request (LiveRoute $owner $live[$owner]) $subjects[$owner].Headers
        Row @{Label="$owner native live bytes survive rejected foreign close attempts";Status=$r.Status;Pass=$r.Status -eq 200 -and (Hash $r.Bytes) -eq $privateHashes[$owner]}
        if($Transcoding){
            $convertedRoute=(LiveRoute $owner $live[$owner]).Replace('Static=true','Static=false')+'&VideoCodec=mpeg4&AudioCodec=aac&VideoBitrate=2000000&AudioBitrate=128000&MaxWidth=128&MaxHeight=72&AllowVideoStreamCopy=false&AllowAudioStreamCopy=false'
            $r=Request $convertedRoute $subjects[$other].Headers
            Row @{Label="$other cannot start or read $owner native live conversion";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
            $r=Request $convertedRoute $subjects[$owner].Headers
            Row @{Label="$owner receives a real native progressive conversion through the guarded HTTP writer";Status=$r.Status;Pass=$r.Status -eq 200 -and $r.Bytes.Length -gt 100 -and (Hash $r.Bytes) -ne $privateHashes[$owner] -and $r.CacheControl -match 'no-store';Gate=(Call 'FollowUpB/LiveGate')}
            $conversion=@((Get-Content (Join-Path $root 'data/data/youtube-personal/live-provenance/sync-provenance.json') -Raw|ConvertFrom-Json).Entries|Where-Object{$_.Identity.SourceId -eq [long]$published[$owner].VideoId -and $_.Identity.Profile -like 'NativeLiveProgressive|*'})
            Row @{Label="$owner delivered native conversion matches its independent durable output attestation";Pass=$conversion.Count -eq 1 -and $conversion[0].State -eq 'Ready' -and $conversion[0].Outputs[0].Sha256 -eq (Hash $r.Bytes)}
            $probeFile=Join-Path $root "live-converted-$owner.mp4"
            try{
                [IO.File]::WriteAllBytes($probeFile,[byte[]]$r.Bytes)
                $shape=& (Join-Path $root 'server/system/ffprobe.exe') -v error -select_streams v:0 -show_entries stream=codec_name,width,height -of json $probeFile|ConvertFrom-Json
                Row @{Label="$owner actual live output contains native MPEG4 conversion at the requested dimensions";Pass=$LASTEXITCODE -eq 0 -and $shape.streams[0].codec_name -eq 'mpeg4' -and $shape.streams[0].width -le 128 -and $shape.streams[0].height -le 72;VideoCodec=$shape.streams[0].codec_name}
            }finally{if(Test-Path -LiteralPath $probeFile){Remove-Item -LiteralPath $probeFile}}
            $r=Request (LiveRoute $owner $live[$owner]) $subjects[$owner].Headers
            Row @{Label="$owner original native live consumer remains usable after conversion";Status=$r.Status;Pass=$r.Status -eq 200 -and (Hash $r.Bytes) -eq $privateHashes[$owner]}
        }
    }
    foreach($owner in @('a','b')){
        $r=Request 'LiveStreams/Close' $subjects[$owner].Headers Post @{LiveStreamId=$live[$owner].Source.LiveStreamId;PlaySessionId=$live[$owner].Consumer}
        Row @{Label="$owner closes its actual native consumer";Status=$r.Status;Pass=$r.Status -in @(200,204)}
        $r=Request (LiveRoute $owner $live[$owner]) $subjects[$owner].Headers
        Row @{Label="$owner closed live reference cannot read more bytes";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        Row @{Label="$owner original source remains after native live cleanup";Pass=(Get-FileHash -LiteralPath $published[$owner].VideoPath).Hash -eq $privateHashes[$owner]}
    }
    $finalGate=Call 'FollowUpB/LiveGate';$provider=Call 'FollowUpB/LiveFixture'
    Row @{Label='All native file consumers are closed and verified HTTP reads occurred';Pass=$finalGate.ActiveConsumers -eq 0 -and $finalGate.Opened -eq 2 -and $finalGate.Closed -eq 2 -and $finalGate.Reads -ge 6;Gate=$finalGate}
    foreach($owner in @('a','b')){
        $id=[string]$published[$owner].VideoId
        Row @{Label="$owner private provider is opened and closed exactly once";Pass=$provider.ProviderOpenCalls.$id -eq 1 -and $provider.ProviderCloseCalls.$id -eq 1}
    }
    if($Restart){
        $oldOffer=Discover 'b'
        $oldRawOffer=Call "FollowUpB/LiveFixture?Action=RawReferences&ItemId=$($published.b.VideoId)"
        $r=Request 'LiveStreams/Open' $subjects.b.Headers Post (OpenBody 'b' $oldOffer)
        $oldOpen=$null;try{$oldOpen=$r.Text|ConvertFrom-Json}catch{}
        Row @{Label='B has a real active native consumer before restart';Status=$r.Status;Pass=$r.Status -eq 200 -and $oldOpen.MediaSource.LiveStreamId -like 'pyt-live-v1-*'}
        $oldLive=@{Source=$oldOpen.MediaSource;Consumer=$oldOffer.Consumer}
        $oldRaw=Call "FollowUpB/LiveFixture?Action=RawReferences&ItemId=$($published.b.VideoId)"
        $unusedOffer=Discover 'b'
        $beforePid=[int](Get-Content (Join-Path $root 'server.pid'))
        $ownedProcess=Get-Process -Id $beforePid
        if($ownedProcess.Path -ne (Join-Path $root 'server/system/EmbyServer.exe')){throw 'Only the owned isolated native process may be interrupted'}
        Stop-Process -Id $beforePid -Force
        $ownedProcess.WaitForExit()
        & $control|Out-Null
        $deadline=[DateTime]::UtcNow.AddSeconds(60)
        do{try{$r=Request 'PersonalChannelsFixture/Guard';if($r.Status -eq 200 -and ($r.Text|ConvertFrom-Json).Ready){break}}catch{};Start-Sleep -Milliseconds 200}while([DateTime]::UtcNow -lt $deadline)
        Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
        Call 'FollowUpB/SoftwareFixture' $admin Post @{}|Out-Null
        Call 'FollowUpB/LiveFixture' $admin Post @{Action='Attach'}|Out-Null
        $gate=Call 'FollowUpB/LiveGate' $admin Post @{}
        Row @{Label='Actual server restart recovers and purges an active native live lease';Pass=[int](Get-Content (Join-Path $root 'server.pid')) -ne $beforePid -and $gate.Installed -and $gate.Recovered -ge 1 -and $gate.ActiveConsumers -eq 0;Gate=$gate}
        foreach($staleOffer in @($oldOffer,$unusedOffer)){
            $r=Request 'LiveStreams/Open' $subjects.b.Headers Post (OpenBody 'b' $staleOffer)
            Row @{Label='Old opaque native offer is denied after restart';Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        }
        foreach($nativeToken in @($oldRawOffer.NativeOpenToken,$oldRawOffer.NativeOpenToken.ToUpperInvariant())){
            $body=OpenBody 'b' $oldOffer;$body.OpenToken=$nativeToken
            $r=Request 'LiveStreams/Open' $subjects.b.Headers Post $body
            Row @{Label='Historical raw native token or case variant is denied after restart';Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        }
        foreach($reference in @($oldLive.Source.LiveStreamId,$oldRaw.NativeLiveId,$oldRaw.NativeLiveId.ToUpperInvariant())){
            $r=Request "LiveStreams/MediaInfo?PlaySessionId=$($oldOffer.Consumer)" $subjects.b.Headers Post @{LiveStreamId=$reference}
            Row @{Label='Historical opaque or raw native metadata reference is denied after restart';Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
            $r=Request 'LiveStreams/Close' $subjects.b.Headers Post @{LiveStreamId=$reference;PlaySessionId=$oldOffer.Consumer}
            Row @{Label='Historical opaque or raw native close reference is denied after restart';Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        }
        $r=Request (LiveRoute 'b' $oldLive) $subjects.b.Headers
        Row @{Label='Old native live HTTP reference cannot return bytes after restart';Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        $freshOffer=Discover 'b'
        $r=Request 'LiveStreams/Open' $subjects.b.Headers Post (OpenBody 'b' $freshOffer)
        $freshOpen=$null;try{$freshOpen=$r.Text|ConvertFrom-Json}catch{}
        Row @{Label='B opens a new actual native provider after restart';Status=$r.Status;Pass=$r.Status -eq 200 -and $freshOpen.MediaSource.LiveStreamId -ne $oldLive.Source.LiveStreamId}
        $r=Request (LiveRoute 'b' @{Source=$freshOpen.MediaSource;Consumer=$freshOffer.Consumer}) $subjects.b.Headers
        Row @{Label='B receives exact native private bytes after restart';Status=$r.Status;Pass=$r.Status -eq 200 -and (Hash $r.Bytes) -eq $privateHashes.b}
        $r=Request 'LiveStreams/Close' $subjects.b.Headers Post @{LiveStreamId=$freshOpen.MediaSource.LiveStreamId;PlaySessionId=$freshOffer.Consumer}
        Row @{Label='B closes the replacement native consumer after restart';Status=$r.Status;Pass=$r.Status -in @(200,204)}
        $finalGate=Call 'FollowUpB/LiveGate'
        Row @{Label='Restart replacement consumer is closed and original bytes remain';Pass=$finalGate.ActiveConsumers -eq 0 -and $finalGate.Opened -eq 1 -and $finalGate.Closed -eq 1 -and (Get-FileHash -LiteralPath $published.b.VideoPath).Hash -eq $privateHashes.b;Gate=$finalGate}
    }
    if($Revocation){RunLiveRevocation}
    if($EncodingRevoke){RunLiveEncodingRevocation}
    if($EncodingStop){RunLiveEncodingStop 'Delete'; RunLiveEncodingStop 'Post'; RunPublicEncodingStop}
    if($ContractLoss){
        $offer=Discover 'a'
        $rawOffer=Call "FollowUpB/LiveFixture?Action=RawReferences&ItemId=$($published.a.VideoId)"
        $r=Request 'LiveStreams/Open' $subjects.a.Headers Post (OpenBody 'a' $offer)
        $opened=$r.Text|ConvertFrom-Json
        Row @{Label='A has a real native consumer before deliberate live contract loss';Status=$r.Status;Pass=$r.Status -eq 200 -and $opened.MediaSource.LiveStreamId -like 'pyt-live-v1-*'}
        $entry=@{Source=$opened.MediaSource;Consumer=$offer.Consumer}
        $gate=Call 'FollowUpB/LiveFixture' $admin Post @{Action='RemoveLookupGuard'}
        try{
            Row @{Label='Removing an actual native lookup prefix makes live and private reference readiness false';Pass=-not $gate.Installed -and -not (Call 'PersonalChannelsFixture/ProductionServiceGate').Installed}
            foreach($actor in @('a','b','serverkey','anonymous')){
                $headers=if($actor -eq 'serverkey'){$admin}elseif($actor -eq 'anonymous'){@{}}else{$subjects[$actor].Headers}
                $forged=OpenBody 'a' $offer;$forged.ItemId=[long]$publicItem.VideoId;$forged.OpenToken=$rawOffer.NativeOpenToken
                $r=Request 'LiveStreams/Open' $headers Post $forged
                Row @{Label="$actor cannot use a public item and private raw token when native live contracts are unavailable";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
                $r=Request (LiveRoute 'a' $entry) $headers
                Row @{Label="$actor has no private live bytes while a native contract is unavailable";Status=$r.Status;Pass=$r.Status -in @(401,403,404) -and (Hash $r.Bytes) -ne $privateHashes.a}
            }
            $r=Request "LiveStreams/MediaInfo?PlaySessionId=$($offer.Consumer)" $subjects.a.Headers Post @{LiveStreamId=$entry.Source.LiveStreamId}
            Row @{Label='Owned metadata is denied while the native live contract is unavailable';Status=$r.Status;Pass=$r.Status -in @(401,403,404) -and -not $r.Text.Contains('pyt-live-v1-')}
        }finally{
            $gate=Call 'FollowUpB/LiveFixture' $admin Post @{Action='RestoreLookupGuard'}
            Row @{Label='Restoring the exact native lookup prefix restores verified live contracts';Pass=$gate.Installed -and (Call 'PersonalChannelsFixture/ProductionServiceGate').Installed}
        }
        $deadline=[DateTime]::UtcNow.AddSeconds(10)
        do{$gate=Call 'FollowUpB/LiveGate';if($gate.ActiveConsumers -eq 0){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
        # An unsupported consumer may already be closed by the normal sweep.
        if($gate.ActiveConsumers -gt 0){Request 'LiveStreams/Close' $subjects.a.Headers Post @{LiveStreamId=$entry.Source.LiveStreamId;PlaySessionId=$offer.Consumer}|Out-Null}
        $offer=Discover 'a'
        $r=Request 'LiveStreams/Open' $subjects.a.Headers Post (OpenBody 'a' $offer)
        $opened=$r.Text|ConvertFrom-Json
        Row @{Label='A opens a fresh actual native consumer after contract restoration';Status=$r.Status;Pass=$r.Status -eq 200 -and $opened.MediaSource.LiveStreamId -ne $entry.Source.LiveStreamId}
        $r=Request (LiveRoute 'a' @{Source=$opened.MediaSource;Consumer=$offer.Consumer}) $subjects.a.Headers
        Row @{Label='Restored native live transport returns exact private owner bytes';Status=$r.Status;Pass=$r.Status -eq 200 -and (Hash $r.Bytes) -eq $privateHashes.a}
        $r=Request 'LiveStreams/Close' $subjects.a.Headers Post @{LiveStreamId=$opened.MediaSource.LiveStreamId;PlaySessionId=$offer.Consumer}
        Row @{Label='Restored private native consumer closes normally';Status=$r.Status;Pass=$r.Status -in @(200,204)}
    }
    $completed=$true
}catch{$failure=$_.Exception.GetType().Name;throw}
finally{
    try{
        try{$finalGate=Call 'FollowUpB/LiveGate'}catch{}
        foreach($owner in @('a','b')){if($subjects.ContainsKey($owner)){
            try{$p=Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers;if($p.State -ne 'Deleted'){Call 'YouTubePlugin/MyProfile/Delete' $subjects[$owner].Headers Post @{ExpectedRevision=$p.Revision}|Out-Null}}catch{}
            try{Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects[$owner].UserId}|Out-Null}catch{}
        }}
        if($providerAttached){try{Call 'FollowUpB/LiveFixture' $admin Delete|Out-Null}catch{}}
        & (Join-Path $scripts 'Start-NativeClientFixture.ps1') -Stop|Out-Null
        $cleanup=Get-Content (Join-Path $scripts 'bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
    }finally{
        $client.Dispose()
        @{Completed=$completed;ErrorType=$failure;Observations=$rows.ToArray();FinalGate=$finalGate;Cleanup=$cleanup;RestartVerified=[bool]$Restart;RevocationVerified=[bool]$Revocation;TranscodingVerified=[bool]$Transcoding;ContractLossVerified=[bool]$ContractLoss;EncodingRevokeVerified=[bool]$EncodingRevoke;EncodingStopVerified=[bool]$EncodingStop;ProductionEnabled=[bool]$startup.Live.Installed;
            ArtifactMatched=(Get-FileHash -LiteralPath $plugin).Hash -eq $hash -and (Get-FileHash -LiteralPath (Join-Path $root 'data/plugins/Emby.YouTubePlugin.dll')).Hash -eq $hash;
            Scope='Isolated actual finite file-backed native live providers and HTTP; optional coverage is stated by verified flags. Infinite providers and private adaptive HLS have no grant.'}|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $Output -Encoding UTF8
    }
}
Write-Output "Native live controls=$($rows.Count); completed=$completed"
