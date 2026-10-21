# Pause real registered native writers before the production final guard.
function PauseSessionWriters($headers,[string]$sessionId=$subjects.a.SessionId) {
    Call 'PersonalChannelsFixture/NativeListWriteGate' $admin Post @{OwnerUserId=$subjects.a.UserId;Many=$true}|Out-Null
    $pending=[Collections.Generic.List[object]]::new()
    try {
        foreach($family in @('session','queue')){foreach($format in @('json','xml')){
            $route=if($family -eq 'session'){"Sessions?Id=$sessionId&format=$format"}else{"Sessions/PlayQueue?Id=$sessionId&format=$format"}
            $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get,"$base/$route")
            foreach($key in $headers.Keys){$message.Headers.TryAddWithoutValidation($key,[string]$headers[$key])|Out-Null}
            $pending.Add(@{Family=$family;Format=$format;Message=$message;Task=$client.SendAsync($message)})
        }}
        $deadline=[DateTime]::UtcNow.AddSeconds(8)
        do {
            $state=Call 'PersonalChannelsFixture/NativeListWriteGate'
            if($state.ActiveCount -eq 4){break}
            Start-Sleep -Milliseconds 75
        }while([DateTime]::UtcNow -lt $deadline)
        Row @{Label='Four actual protected session/queue JSON/XML writers wait before the final production guard';Pass=$state.ActiveCount -eq 4 -and $state.ReachedCount -eq 4 -and -not $state.AfterCheck -and -not $state.TimedOut}
        return ,$pending
    }catch {
        Call 'PersonalChannelsFixture/NativeListWriteGate' $admin Post @{Release=$true}|Out-Null
        foreach($entry in $pending){$entry.Message.Dispose()}
        throw
    }
}
function ReclassifyPreparedPublicSession($publicItem) {
    $play=[guid]::NewGuid().ToString('N')
    $r=Request 'Sessions/Playing' $subjects.b.Headers Post @{ItemId=$publicItem.Id;MediaSourceId=$publicItem.Id;PlaySessionId=$play;NowPlayingQueue=@(@{Id=[long]$publicItem.Id})}
    Row @{Label='B has actual public playback before session visibility changes';Pass=$r.Status -in @(200,204)}
    $positive=Request "Sessions?Id=$($subjects.b.SessionId)" $subjects.a.Headers
    Row @{Label='A can read the exact public B session before private playback';Pass=$positive.Status -eq 200 -and $positive.Text.Contains([string]$publicItem.Id) -and $positive.Text.Contains([string]$subjects.b.SessionId)}
    $pending=PauseSessionWriters $subjects.a.Headers $subjects.b.SessionId
    try {
        $r=Request 'Sessions/Playing' $subjects.b.Headers Post @{ItemId=$published.b.VideoId;MediaSourceId=$published.b.VideoId;PlaySessionId=$play;NowPlayingQueue=@(@{Id=[long]$published.b.VideoId})}
        Row @{Label='Native B session changes to owner-private playback while A writers wait';Pass=$r.Status -in @(200,204)}
        FinishSessionWriters $pending 'Public session becoming foreign-private'
    }finally{Call 'PersonalChannelsFixture/NativeListWriteGate' $admin Post @{Release=$true}|Out-Null}
    $r=Request 'Sessions/Playing/Stopped' $subjects.b.Headers Post @{ItemId=$published.b.VideoId;MediaSourceId=$published.b.VideoId;PlaySessionId=$play;PositionTicks=0}
    Row @{Label='B stops its controlled session visibility transition';Pass=$r.Status -in @(200,204)}
}
function FinishSessionWriters($pending,$reason) {
    Call 'PersonalChannelsFixture/NativeListWriteGate' $admin Post @{Release=$true}|Out-Null
    foreach($entry in $pending){
        $response=$null
        try {
            $response=$entry.Task.GetAwaiter().GetResult()
            $text=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            $entity=@($response.Headers)+@($response.Content.Headers)|Where-Object{$_.Key -in @('ETag','Content-Disposition','Content-Range','Last-Modified')}
            Row @{Label="$reason denies the already prepared native $($entry.Family) $($entry.Format) writer";Status=[int]$response.StatusCode;
                Pass=[int]$response.StatusCode -in @(401,403,404) -and -not $text.Contains([string]$published.a.VideoId) -and -not $text.Contains('NowPlayingItem') -and -not $text.Contains('TotalRecordCount') -and @($entity).Count -eq 0}
        }finally{if($response){$response.Dispose()};$entry.Message.Dispose()}
    }
    $state=Call 'PersonalChannelsFixture/NativeListWriteGate'
    Row @{Label="$reason releases every paused native writer without timeout";Pass=$state.ActiveCount -eq 0 -and -not $state.TimedOut}
}
function RevokeSessionWriterCredential {
    $user=@($fixture.Users|Where-Object Owner -eq 'a')[0]
    $login=Call 'Users/AuthenticateByName' @{Authorization='MediaBrowser Client="B session writer",Device="Isolated",DeviceId="followup-b-session-writer",Version="1"'} Post @{Username=$user.Name;Pw=''}
    $headers=@{'X-Emby-Token'=$login.AccessToken}
    foreach($family in @('session','queue')){
        $route=if($family -eq 'session'){"Sessions?Id=$($subjects.a.SessionId)"}else{"Sessions/PlayQueue?Id=$($subjects.a.SessionId)"}
        $positive=Request $route $headers
        Row @{Label="Exact writer credential has working private $family before revocation";Pass=$positive.Status -eq 200 -and $positive.Text.Contains([string]$published.a.VideoId)}
    }
    $pending=PauseSessionWriters $headers
    try {
        $revoked=Call 'FollowUpB/RevokeReceiverCredential' $headers Post @{}
        Row @{Label='Native session-writer credential is revoked with account and native session retained';Pass=$revoked.Inactive -and $revoked.AccountRetained -and $revoked.SessionRetained}
        FinishSessionWriters $pending 'Exact native credential revocation'
    }finally{Call 'PersonalChannelsFixture/NativeListWriteGate' $admin Post @{Release=$true}|Out-Null}
    Row @{Label='Independent credential of the same account remains active after writer-token revocation';Pass=(Request 'YouTubePlugin/MyProfile' $subjects.a.Headers).Status -eq 200}
}
