function RunLiveEncodingStop([string]$OwnerVerb='Delete') {
    $entry=OpenRaceLive 'a'
    $timing=Call 'FollowUpB/LiveFixture' $admin Post @{Action='RealtimeEncoding';ItemId=[long]$published.a.VideoId}
    Row @{Label='Stop-authority fixture uses actual native real-time encoding';Pass=$timing.RealtimeInputConfigured -and $timing.ActualNativeEncoder}
    $path=(LiveRoute 'a' $entry).Replace('Static=true','Static=false')+'&VideoCodec=mpeg4&AudioCodec=aac&VideoBitrate=2000000&AudioBitrate=128000&MaxWidth=320&MaxHeight=180&AllowVideoStreamCopy=false&AllowAudioStreamCopy=false'
    $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get,"$base/$path")
    $message.Headers.TryAddWithoutValidation('X-Emby-Token',[string]$subjects.a.Headers['X-Emby-Token'])|Out-Null
    $response=$null
    try {
        $pending=$client.SendAsync($message,[Net.Http.HttpCompletionOption]::ResponseHeadersRead)
        $deadline=[DateTime]::UtcNow.AddSeconds(12)
        do {
            $state=Call "FollowUpB/LiveFixture?Action=EncodingState&ItemId=$($published.a.VideoId)"
            if($state.ActiveNativeEncoders -gt 0){break}; Start-Sleep -Milliseconds 100
        } while([DateTime]::UtcNow -lt $deadline)
        Row @{Label='Actual owner encoder is active on frozen input before foreign stop';Pass=$state.ActiveNativeEncoders -eq 1 -and $state.FrozenInputsAndOwnedOutputs -and -not $pending.IsCompleted}
        $ledger=Get-Content (Join-Path $root 'data/data/youtube-personal/live-provenance/sync-provenance.json') -Raw|ConvertFrom-Json
        $preparing=@($ledger.Entries|Where-Object{$_.State -eq 'Preparing' -and $_.Identity.Profile -like 'NativeLiveProgressive|*'})
        $encoders=@(Get-CimInstance Win32_Process -Filter "Name='ffmpeg.exe'"|Where-Object{
            $_.ExecutablePath -eq (Join-Path $root 'server/system/ffmpeg.exe') -and $_.CommandLine -and
            $preparing.Count -eq 1 -and $_.CommandLine.IndexOf((Join-Path $preparing[0].Directory 'output.mp4'),[StringComparison]::OrdinalIgnoreCase) -ge 0
        })
        Row @{Label='OS identifies exactly one owned private native encoder';Pass=$encoders.Count -eq 1;OwnerStopVerb=$OwnerVerb}
        $encoderId=[int]$encoders[0].ProcessId
        $query='DeviceId=followup-b-live-a&PlaySessionId='+$entry.Consumer
        foreach($selector in @(
            @{Name='missing device';Query='PlaySessionId='+$entry.Consumer},
            @{Name='missing consumer';Query='DeviceId=followup-b-live-a'},
            @{Name='forged device';Query='DeviceId=followup-b-live-b&PlaySessionId='+$entry.Consumer}
        )) {
            foreach($route in @(@{Path='Videos/ActiveEncodings?';Verb='Delete'},@{Path='Videos/ActiveEncodings/Delete?';Verb='Post'})) {
                $result=Request ($route.Path+$selector.Query) $subjects.b.Headers $route.Verb
                $state=Call "FollowUpB/LiveFixture?Action=EncodingState&ItemId=$($published.a.VideoId)"
                Row @{Label="Stop selector $($selector.Name) cannot affect A through $($route.Verb)";Status=$result.Status;
                    Pass=$result.Status -in @(401,403,404) -and $state.ActiveNativeEncoders -eq 1 -and -not $pending.IsCompleted}
            }
        }
        foreach($route in @(@{Path='Videos/ActiveEncodings?';Verb='Delete'},@{Path='Videos/ActiveEncodings/Delete?';Verb='Post'})) {
            foreach($actor in @('b','serverkey','anonymous')) {
                $headers=if($actor -eq 'b'){$subjects.b.Headers}elseif($actor -eq 'serverkey'){$admin}else{@{}}
                $result=Request ($route.Path+$query) $headers $route.Verb
                Start-Sleep -Milliseconds 150
                $state=Call "FollowUpB/LiveFixture?Action=EncodingState&ItemId=$($published.a.VideoId)"
                Row @{Label="$actor cannot stop A actual encoder through $($route.Verb)";Status=$result.Status;
                    ActiveNativeEncoders=$state.ActiveNativeEncoders;PendingCompleted=$pending.IsCompleted;
                    Pass=$result.Status -in @(401,403,404) -and $state.ActiveNativeEncoders -eq 1 -and -not $pending.IsCompleted}
            }
        }
        $ownerPath=if($OwnerVerb -eq 'Post'){'Videos/ActiveEncodings/Delete?'}else{'Videos/ActiveEncodings?'}
        $result=Request ($ownerPath+$query) $subjects.a.Headers $OwnerVerb
        Row @{Label='Actual owner can request native encoder stop';Status=$result.Status;OwnerStopVerb=$OwnerVerb;Pass=$result.Status -in @(200,204)}
        $deadline=[DateTime]::UtcNow.AddSeconds(8)
        do {
            $state=Call "FollowUpB/LiveFixture?Action=EncodingState&ItemId=$($published.a.VideoId)"
            if($state.ActiveNativeEncoders -eq 0){break}; Start-Sleep -Milliseconds 100
        } while([DateTime]::UtcNow -lt $deadline)
        Row @{Label='Owner stop actually terminates its native encoder';Pass=$state.ActiveNativeEncoders -eq 0}
        Row @{Label='Captured private FFmpeg process has actually exited';Pass=@(Get-Process -Id $encoderId -ErrorAction SilentlyContinue).Count -eq 0;OwnerStopVerb=$OwnerVerb}
        $response=$pending.GetAwaiter().GetResult(); $bytes=$response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        Row @{Label='Stopped conversion returns no incomplete private media';Status=[int]$response.StatusCode;
            Pass=[int]$response.StatusCode -in @(401,403,404) -and -not ($bytes.Length -ge 8 -and [Text.Encoding]::ASCII.GetString($bytes,4,4) -eq 'ftyp')}
        $control=Request "Videos/$($published.b.VideoId)/stream.mp4?Static=true" $subjects.b.Headers
        Row @{Label='B retains exact private bytes after A encoder stop';Pass=$control.Status -eq 200 -and (Hash $control.Bytes) -eq $privateHashes.b}
    } finally {
        if($response){$response.Dispose()}; $message.Dispose()
        Request 'LiveStreams/Close' $subjects.a.Headers Post @{LiveStreamId=$entry.Source.LiveStreamId;PlaySessionId=$entry.Consumer}|Out-Null
    }
}

function RunPublicEncodingStop {
    $source=Call "FollowUpB/LiveFixture?Action=PublicSource&ItemId=$($publicItem.VideoId)"
    $timing=Call 'FollowUpB/LiveFixture' $admin Post @{Action='RealtimePublicEncoding';ItemId=[long]$publicItem.VideoId}
    Row @{Label='Public positive control uses actual native real-time encoding';Pass=$timing.RealtimeInputConfigured -and $timing.ActualNativeEncoder}
    $consumer=[guid]::NewGuid().ToString('N')
    $opened=Call 'LiveStreams/Open' $subjects.a.Headers Post @{ItemId=[long]$publicItem.VideoId;UserId=$subjects.a.UserId;OpenToken=$source.OpenToken;PlaySessionId=$consumer;DeviceProfile=$deviceProfile;EnableDirectPlay=$true;EnableDirectStream=$true;EnableTranscoding=$true}
    $path="Videos/$($publicItem.VideoId)/stream.mp4?Static=false&DeviceId=followup-b-live-a&PlaySessionId=$consumer&MediaSourceId=$([uri]::EscapeDataString($opened.MediaSource.Id))&LiveStreamId=$([uri]::EscapeDataString($opened.MediaSource.LiveStreamId))&VideoCodec=mpeg4&AudioCodec=aac&VideoBitrate=2000000&AudioBitrate=128000&AllowVideoStreamCopy=false&AllowAudioStreamCopy=false"
    $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get,"$base/$path")
    $message.Headers.TryAddWithoutValidation('X-Emby-Token',[string]$subjects.a.Headers['X-Emby-Token'])|Out-Null
    $response=$null
    try {
        $pending=$client.SendAsync($message,[Net.Http.HttpCompletionOption]::ResponseHeadersRead)
        $deadline=[DateTime]::UtcNow.AddSeconds(8)
        do {
            $encoders=@(Get-CimInstance Win32_Process -Filter "Name='ffmpeg.exe'"|Where-Object{
                $_.ExecutablePath -eq (Join-Path $root 'server/system/ffmpeg.exe') -and $_.CommandLine -and
                $_.CommandLine.IndexOf((Join-Path $publicItem.Folder 'PrivateNativeVideo_a_client.mp4'),[StringComparison]::OrdinalIgnoreCase) -ge 0
            })
            if($encoders.Count -gt 0){break}; Start-Sleep -Milliseconds 100
        } while([DateTime]::UtcNow -lt $deadline)
        Row @{Label='OS identifies exactly one actual public native encoder before stop';Pass=$encoders.Count -eq 1}
        $encoderId=[int]$encoders[0].ProcessId
        $result=Request ("Videos/ActiveEncodings/Delete?DeviceId=followup-b-live-a&PlaySessionId=$consumer") $subjects.a.Headers Post
        Row @{Label='Public native owner stop remains supported';Status=$result.Status;Pass=$result.Status -in @(200,204)}
        $deadline=[DateTime]::UtcNow.AddSeconds(8)
        while((Get-Process -Id $encoderId -ErrorAction SilentlyContinue) -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 100}
        Row @{Label='Public native stop actually terminates captured FFmpeg process';Pass=@(Get-Process -Id $encoderId -ErrorAction SilentlyContinue).Count -eq 0}
        $response=$pending.GetAwaiter().GetResult()
    } finally {
        if($response){$response.Dispose()}; $message.Dispose()
        Request 'LiveStreams/Close' $subjects.a.Headers Post @{LiveStreamId=$opened.MediaSource.LiveStreamId;PlaySessionId=$consumer}|Out-Null
    }
    $control=Request "Videos/$($publicItem.VideoId)/stream.mp4?Static=true" $subjects.a.Headers
    Row @{Label='Public original retains exact bytes after native encoder stop';Pass=$control.Status -eq 200 -and (Hash $control.Bytes) -eq $publicHash}
}
