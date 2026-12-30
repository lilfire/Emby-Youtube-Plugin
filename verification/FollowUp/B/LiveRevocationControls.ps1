function OpenRaceLive($owner) {
    $offer=Discover $owner
    $r=Request 'LiveStreams/Open' $subjects[$owner].Headers Post (OpenBody $owner $offer)
    $opened=$null;try{$opened=$r.Text|ConvertFrom-Json}catch{}
    Row @{Label="$owner opens a concrete native provider before an active byte race";Status=$r.Status;Pass=$r.Status -eq 200 -and $opened.MediaSource.LiveStreamId -like 'pyt-live-v1-*'}
    $entry=@{Source=$opened.MediaSource;Consumer=$offer.Consumer;Offer=$offer}
    $positive=Request (LiveRoute $owner $entry) $subjects[$owner].Headers
    Row @{Label="$owner has full exact live bytes before revocation";Status=$positive.Status;Pass=$positive.Status -eq 200 -and $positive.Bytes.Length -gt 131072 -and (Hash $positive.Bytes) -eq $privateHashes[$owner]}
    return $entry
}
function PauseLiveBytes($owner,$entry) {
    Call 'FollowUpB/LivePause' $admin Post @{Action='Arm';OwnerUserId=$subjects[$owner].UserId}|Out-Null
    $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get,"$base/$(LiveRoute $owner $entry)")
    foreach($key in $subjects[$owner].Headers.Keys){$message.Headers.TryAddWithoutValidation($key,[string]$subjects[$owner].Headers[$key])|Out-Null}
    $pending=$client.SendAsync($message,[Net.Http.HttpCompletionOption]::ResponseHeadersRead)
    try {
        $deadline=[DateTime]::UtcNow.AddSeconds(8)
        do{$state=Call 'FollowUpB/LivePause' $admin Post @{Action='State'};if($state.Paused){break};Start-Sleep -Milliseconds 50}while([DateTime]::UtcNow -lt $deadline)
        Row @{Label="$owner actual HTTP reader pauses after one bounded private byte slice";Pass=$state.Installed -and $state.Paused -and -not $state.TimedOut -and $state.Position -eq 65536}
        $response=$pending.GetAwaiter().GetResult()
        Row @{Label="$owner active HTTP transport has already started before revocation";Status=[int]$response.StatusCode;Pass=[int]$response.StatusCode -eq 200}
        return @{Message=$message;Response=$response}
    }catch{Call 'FollowUpB/LivePause' $admin Post @{Action='Release'}|Out-Null;$message.Dispose();throw}
}
function FinishLiveBytes($owner,$entry,$pending,$reason) {
    $received=[IO.MemoryStream]::new();$aborted=$false
    try {
        Call 'FollowUpB/LivePause' $admin Post @{Action='Release'}|Out-Null
        try{$pending.Response.Content.CopyToAsync($received).GetAwaiter().GetResult()}catch{$aborted=$true}
        Row @{Label="$reason prevents the active native HTTP writer from returning the remaining bytes";Pass=$aborted -and $received.Length -gt 0 -and $received.Length -le 65536 -and (Hash $received.ToArray()) -ne $privateHashes[$owner];ReturnedBytes=$received.Length;TransportAborted=$aborted}
    }finally{$received.Dispose();$pending.Response.Dispose();$pending.Message.Dispose();Call 'FollowUpB/LivePause' $admin Post @{Action='Release'}|Out-Null}
    $state=Call 'FollowUpB/LivePause' $admin Post @{Action='State'}
    Row @{Label="$reason reader probe releases without timeout";Pass=$state.Released -and -not $state.Paused -and -not $state.TimedOut}
    $r=Request (LiveRoute $owner $entry) $subjects[$owner].Headers
    Row @{Label="$reason also denies a new native live HTTP request";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
    $r=Request "LiveStreams/MediaInfo?PlaySessionId=$($entry.Consumer)" $subjects[$owner].Headers Post @{LiveStreamId=$entry.Source.LiveStreamId}
    Row @{Label="$reason denies retained native live metadata before restart";Status=$r.Status;Pass=$r.Status -in @(401,403,404) -and -not $r.Text.Contains('pyt-live-v1-')}
    $r=Request 'LiveStreams/Close' $subjects[$owner].Headers Post @{LiveStreamId=$entry.Source.LiveStreamId;PlaySessionId=$entry.Consumer}
    Row @{Label="$reason denies a retained native close reference before restart";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
    $r=Request 'LiveStreams/Open' $subjects[$owner].Headers Post (OpenBody $owner $entry.Offer)
    Row @{Label="$reason denies the retained native offer before restart";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
}
function RunLiveEncodingRevocation {
    $primary=$subjects.a
    $user=@($fixture.Users|Where-Object Owner -eq 'a')[0]
    $login=Call 'Users/AuthenticateByName' @{Authorization='MediaBrowser Client="B live encoder race",Device="Isolated",DeviceId="followup-b-live-encoder-a",Version="1"'} Post @{Username=$user.Name;Pw=''}
    $subjects.a=@{UserId=$primary.UserId;Headers=@{'X-Emby-Token'=$login.AccessToken};SessionId=$login.SessionInfo.Id}
    $message=$null;$response=$null
    try{
        $entry=OpenRaceLive 'a'
        $timing=Call 'FollowUpB/LiveFixture' $admin Post @{Action='RealtimeEncoding';ItemId=[long]$published.a.VideoId}
        Row @{Label='Synthetic finite live input uses native real-time encoding for the interruption window';Pass=$timing.RealtimeInputConfigured -and $timing.ActualNativeEncoder}
        $path=(LiveRoute 'a' $entry).Replace('Static=true','Static=false')+'&VideoCodec=mpeg4&AudioCodec=aac&VideoBitrate=2000000&AudioBitrate=128000&MaxWidth=320&MaxHeight=180&AllowVideoStreamCopy=false&AllowAudioStreamCopy=false'
        $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get,"$base/$path")
        $message.Headers.TryAddWithoutValidation('X-Emby-Token',[string]$subjects.a.Headers['X-Emby-Token'])|Out-Null
        $pending=$client.SendAsync($message,[Net.Http.HttpCompletionOption]::ResponseHeadersRead)
        $deadline=[DateTime]::UtcNow.AddSeconds(12)
        do{
            $state=Call "FollowUpB/LiveFixture?Action=EncodingState&ItemId=$($published.a.VideoId)"
            if($state.ActiveNativeEncoders -gt 0){break};Start-Sleep -Milliseconds 100
        }while([DateTime]::UtcNow -lt $deadline)
        Row @{Label='A real native live encoder is active on a frozen input and owned output before credential revocation';Pass=$state.ActiveNativeEncoders -eq 1 -and $state.FrozenInputsAndOwnedOutputs -and -not $pending.IsCompleted}
        $runningLedger=Get-Content (Join-Path $root 'data/data/youtube-personal/live-provenance/sync-provenance.json') -Raw|ConvertFrom-Json
        $preparing=@($runningLedger.Entries|Where-Object{$_.State -eq 'Preparing' -and $_.Identity.Profile -like 'NativeLiveProgressive|*'})
        $ownedEncoders=@(Get-CimInstance Win32_Process -Filter "Name='ffmpeg.exe'"|Where-Object{
            $_.ExecutablePath -eq (Join-Path $root 'server/system/ffmpeg.exe') -and $_.CommandLine -and
                $_.CommandLine.IndexOf((Join-Path $preparing[0].Directory 'output.mp4'),[StringComparison]::OrdinalIgnoreCase) -ge 0 -and
                $_.CommandLine.Contains('.private-inputs')
        })
        Row @{Label='Independent OS process inspection identifies exactly one actual frozen-input live encoder';Pass=$preparing.Count -eq 1 -and $ownedEncoders.Count -eq 1}
        $nativeEncoderId=[int]$ownedEncoders[0].ProcessId
        $revoked=Call 'FollowUpB/RevokeReceiverCredential' $subjects.a.Headers Post @{}
        Row @{Label='Exact live encoder credential is revoked while its account and native session remain';Pass=$revoked.Inactive -and $revoked.AccountRetained -and $revoked.SessionRetained}
        $response=$pending.GetAwaiter().GetResult()
        $bytes=$response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        Row @{Label='Revoked in-flight native live conversion returns no private media bytes';Status=[int]$response.StatusCode;Pass=[int]$response.StatusCode -in @(401,403,404) -and (Hash $bytes) -ne $privateHashes.a -and -not ($bytes.Length -ge 8 -and [Text.Encoding]::ASCII.GetString($bytes,4,4) -eq 'ftyp')}
        $deadline=[DateTime]::UtcNow.AddSeconds(12)
        do{
            $gate=Call 'FollowUpB/LiveGate'
            $ledger=Get-Content (Join-Path $root 'data/data/youtube-personal/live-provenance/sync-provenance.json') -Raw|ConvertFrom-Json
            if($gate.ActiveConsumers -eq 0 -and @($ledger.Entries|Where-Object State -ne 'Purged').Count -eq 0){break};Start-Sleep -Milliseconds 100
        }while([DateTime]::UtcNow -lt $deadline)
        $state=Call "FollowUpB/LiveFixture?Action=EncodingState&ItemId=$($published.a.VideoId)"
        Row @{Label='Revoked actual native live encoder exits and its preparing input/output provenance is purged';Pass=$state.ActiveNativeEncoders -eq 0 -and $gate.ActiveConsumers -eq 0 -and $ledger.Entries.Count -eq 4 -and @($ledger.Entries|Where-Object State -ne 'Purged').Count -eq 0 -and @($ledger.Entries|Where-Object{Test-Path -LiteralPath $_.Directory}).Count -eq 0;Gate=$gate}
        Row @{Label='The independently identified native live FFmpeg process has actually exited';Pass=@(Get-Process -Id $nativeEncoderId -ErrorAction SilentlyContinue).Count -eq 0}
        Row @{Label='Native encoder cancellation preserves the original publication';Pass=(Get-FileHash -LiteralPath $published.a.VideoPath).Hash -eq $privateHashes.a}
    }finally{
        if($response){$response.Dispose()};if($message){$message.Dispose()};$subjects.a=$primary
    }
    $entry=OpenRaceLive 'a'
    $r=Request 'LiveStreams/Close' $subjects.a.Headers Post @{LiveStreamId=$entry.Source.LiveStreamId;PlaySessionId=$entry.Consumer}
    Row @{Label='Independent active A credential still opens, reads and closes after native encoder-token revocation';Status=$r.Status;Pass=$r.Status -in @(200,204)}
}
function RunLiveRevocation {
    $primary=$subjects.a
    $user=@($fixture.Users|Where-Object Owner -eq 'a')[0]
    $login=Call 'Users/AuthenticateByName' @{Authorization='MediaBrowser Client="B live race",Device="Isolated",DeviceId="followup-b-live-race-a",Version="1"'} Post @{Username=$user.Name;Pw=''}
    $subjects.a=@{UserId=$primary.UserId;Headers=@{'X-Emby-Token'=$login.AccessToken};SessionId=$login.SessionInfo.Id}
    try {
        $entry=OpenRaceLive 'a';$pending=PauseLiveBytes 'a' $entry
        try{
            $revoked=Call 'FollowUpB/RevokeReceiverCredential' $subjects.a.Headers Post @{}
            Row @{Label='Exact active live credential is revoked while account and native session remain';Pass=$revoked.Inactive -and $revoked.AccountRetained -and $revoked.SessionRetained}
            FinishLiveBytes 'a' $entry $pending 'Exact credential revocation'
        }finally{Call 'FollowUpB/LivePause' $admin Post @{Action='Release'}|Out-Null}
    }finally{$subjects.a=$primary}
    $entry=OpenRaceLive 'a';$pending=PauseLiveBytes 'a' $entry
    try {
        $profile=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers
        Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$profile.Revision}|Out-Null
        Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects.a.UserId}|Out-Null
        Row @{Label='Actual A profile and private native source retire while its HTTP reader waits';Pass=(Call 'YouTubePlugin/MyProfile' $subjects.a.Headers).State -eq 'Deleted'}
        FinishLiveBytes 'a' $entry $pending 'Actual profile and source retirement'
    }finally{Call 'FollowUpB/LivePause' $admin Post @{Action='Release'}|Out-Null}
    $entry=OpenRaceLive 'b';$pending=PauseLiveBytes 'b' $entry
    try {
        Call "Users/$($subjects.b.UserId)" $admin Delete|Out-Null
        Row @{Label='Actual B account is deleted while its private native HTTP reader waits';Pass=@((Call 'Users')|Where-Object Id -eq $subjects.b.UserId).Count -eq 0}
        FinishLiveBytes 'b' $entry $pending 'Actual native account deletion'
    }finally{Call 'FollowUpB/LivePause' $admin Post @{Action='Release'}|Out-Null}
    $deadline=[DateTime]::UtcNow.AddSeconds(12)
    do{$gate=Call 'FollowUpB/LiveGate';if($gate.ActiveConsumers -eq 0){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
    Row @{Label='Revoked active private native consumers are all closed';Pass=$gate.ActiveConsumers -eq 0;Gate=$gate}
    $consumer=[guid]::NewGuid().ToString('N')
    $r=Request 'LiveStreams/Open' $subjects.a.Headers Post @{ItemId=[long]$publicItem.VideoId;UserId=$subjects.a.UserId;OpenToken=$publicSource.OpenToken;PlaySessionId=$consumer;DeviceProfile=$deviceProfile;EnableDirectPlay=$true;EnableDirectStream=$true;EnableTranscoding=$true}
    $opened=$null;try{$opened=$r.Text|ConvertFrom-Json}catch{}
    Row @{Label='Public native provider still opens after private owner retirement';Status=$r.Status;Pass=$r.Status -eq 200 -and $opened.MediaSource.LiveStreamId}
    $route="Videos/$($publicItem.VideoId)/stream.mp4?Static=true&MediaSourceId=$([uri]::EscapeDataString($opened.MediaSource.Id))&LiveStreamId=$([uri]::EscapeDataString($opened.MediaSource.LiveStreamId))&PlaySessionId=$consumer"
    $r=Request $route $subjects.a.Headers
    Row @{Label='Public native live transport remains available after private owner retirement';Status=$r.Status;Pass=$r.Status -eq 200 -and (Hash $r.Bytes) -eq $publicHash}
    $r=Request 'LiveStreams/Close' $subjects.a.Headers Post @{LiveStreamId=$opened.MediaSource.LiveStreamId;PlaySessionId=$consumer}
    Row @{Label='Public replacement native consumer closes normally';Status=$r.Status;Pass=$r.Status -in @(200,204)}
}
