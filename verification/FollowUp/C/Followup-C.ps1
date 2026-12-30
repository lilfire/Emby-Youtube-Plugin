# C follow-up probes, dot-sourced at the production asset lifecycle 'Active'
# phase. Actual native chains and production gates on synthetic A/B items.
# Mutations are local administrator fault injection, not a client exploit.
function CDigest([byte[]]$bytes){$sha=[Security.Cryptography.SHA256]::Create();try{[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')}finally{$sha.Dispose()}}
function CRow($label,$pass,$values=@{}){$rows.Add(@{Label=$label;IsolationPass=[bool]$pass}+$values)}
function CState(){Call 'PersonalChannelsFixture/ProductionServiceGate'}
function CText($r){[Text.Encoding]::UTF8.GetString([byte[]]$r.Bytes)}
$cCache=[IO.Path]::GetFullPath((Join-Path $root 'data/cache'))
$cFfmpeg=Join-Path $root 'server/system/ffmpeg.exe'
$cWork=Join-Path $cChapter 'bin/followup-work'
New-Item -ItemType Directory -Force $cWork|Out-Null
$cFixtureState=Get-Content (Join-Path $assetScripts 'bin/native-client-state.json') -Raw|ConvertFrom-Json
function CFolder($owner){[string]@($cFixtureState.Libraries|Where-Object Owner -eq $owner)[0].Folder}

# 1. JSON subtitle output (native SRT -> JSON conversion), own/foreign and cache poisoning.
foreach($ext in @('js')){
    foreach($owner in @('a','b')){
        $s=$subjects[$owner];$other=if($owner -eq 'a'){'b'}else{'a'}
        $path="Videos/$($s.VideoId)/$($s.SourceId)/Subtitles/$($s.SubtitleIndex)/Stream.$ext"
        $own=Request $path $s.Headers;$foreign=Request $path $subjects[$other].Headers
        $ownText=CText $own
        CRow "C JSON subtitle owner $owner" ($own.Status -eq 200 -and $ownText.Contains("PrivateSubtitle_${owner}_native_media") -and -not $ownText.Contains("PrivateSubtitle_${other}_native_media") -and $ownText.TrimStart().StartsWith('{')) @{Status=$own.Status;Bytes=$own.Bytes.Length}
        CRow "C JSON subtitle foreign viewer of $owner" ($foreign.Status -eq 404 -and -not (CText $foreign).Contains('PrivateSubtitle_')) @{Status=$foreign.Status}
    }
    $aPath="Videos/$($subjects.a.VideoId)/$($subjects.a.SourceId)/Subtitles/$($subjects.a.SubtitleIndex)/Stream.$ext"
    $bPath="Videos/$($subjects.b.VideoId)/$($subjects.b.SourceId)/Subtitles/$($subjects.b.SubtitleIndex)/Stream.$ext"
    $aJson=(Request $aPath $subjects.a.Headers).Bytes;$bJson=(Request $bPath $subjects.b.Headers).Bytes
    $aHash=CDigest $aJson
    $target=@(Get-ChildItem -LiteralPath (Join-Path $cCache 'subtitles') -File -Recurse -Filter '*.json' | Where-Object {(Get-FileHash -LiteralPath $_.FullName).Hash -eq $aHash})
    if($target.Count -ne 1){throw "Unique JSON subtitle cache file not found: $($target.Count)"}
    $stamp=$target[0].LastWriteTimeUtc
    [IO.File]::WriteAllBytes($target[0].FullName,[byte[]]$bJson);[IO.File]::SetLastWriteTimeUtc($target[0].FullName,$stamp)
    $before=CState;$poisoned=Request $aPath $subjects.a.Headers;$after=CState
    $text=CText $poisoned
    CRow 'C JSON subtitle cache poisoned with B bytes' ((-not $text.Contains('PrivateSubtitle_b_native_media')) -and ($poisoned.Status -eq 404 -or $text.Contains('PrivateSubtitle_a_native_media'))) @{Status=$poisoned.Status;Regenerated=$after.AssetSources.Regenerated-$before.AssetSources.Regenerated}
}

if(-not $cEmbedded){
# 2. Foreign image enhancer output (intermediate written with B's original bytes).
$bOriginal=@(Get-ChildItem -LiteralPath (CFolder 'b') -Filter 'fixture-primary-b.png')[0].FullName
$before=CState
Call 'FollowUpC/Enhancer' $admin Post @{TargetName='PrivateNativeVideo_a_client';ReplacementFile=$bOriginal}|Out-Null
try{
    $enhanced=Request "Items/$($subjects.a.VideoId)/Images/Primary?MaxWidth=70&MaxHeight=40&Format=png&Tag=followup-enhancer" $subjects.a.Headers
    $bControl=Request "Items/$($subjects.b.VideoId)/Images/Primary?MaxWidth=80&MaxHeight=45&Format=png" $subjects.b.Headers
}finally{$enhancer=Call 'FollowUpC/Enhancer' $admin Post @{TargetName='';ReplacementFile=''}}
$after=CState
CRow 'C foreign enhancer intermediate for A is denied' ($enhanced.Status -eq 404 -and $enhancer.Calls -ge 1 -and -not (PayloadMatches $enhanced.Bytes 'image' 'b')) @{Status=$enhanced.Status;EnhancerCalls=$enhancer.Calls;Denied=$after.AssetSources.Denied-$before.AssetSources.Denied;LastFailure=$after.AssetSources.LastFailure}
CRow 'C enhancer disarmed B own control' ($bControl.Status -eq 200 -and (PayloadMatches $bControl.Bytes 'image' 'b')) @{Status=$bControl.Status}

# 3. GetCachedImage: original outside data/metadata paths, then a foreign imagecache copy.
$aMedia=Join-Path (CFolder 'a') 'fixture-primary-a.png'
$moved=Call 'FollowUpC/ImagePath' $admin Post @{ItemId=[long]$subjects.a.VideoId;Path=$aMedia}
try{
    $direct=Request "Items/$($subjects.a.VideoId)/Images/Primary?MaxWidth=60&MaxHeight=34&Format=png" $subjects.a.Headers
    CRow 'C original next to own media (GetCachedImage passthrough) owner' ($direct.Status -eq 200) @{Status=$direct.Status}
    $imagecache=Join-Path $moved.InternalMetadata 'imagecache'
    New-Item -ItemType Directory -Force $imagecache|Out-Null
    $copy=Join-Path $imagecache 'fixture-primary-a.png'
    Copy-Item -LiteralPath $bOriginal -Destination $copy
    try{
        $before=CState
        $swapped=Request "Items/$($subjects.a.VideoId)/Images/Primary?MaxWidth=50&MaxHeight=28&Format=png" $subjects.a.Headers
        $after=CState
        CRow 'C foreign imagecache intermediate is denied' ($swapped.Status -eq 404) @{Status=$swapped.Status;LastFailure=$after.AssetSources.LastFailure}
    }finally{Remove-Item -LiteralPath $copy;Remove-Item -LiteralPath $imagecache -ErrorAction SilentlyContinue}
    # Metadata pointing A's item at B's own original (another owner's file).
    Call 'FollowUpC/ImagePath' $admin Post @{ItemId=[long]$subjects.a.VideoId;Path=$bOriginal}|Out-Null
    $crossOwner=Request "Items/$($subjects.a.VideoId)/Images/Primary" $subjects.a.Headers
    $crossDerived=Request "Items/$($subjects.a.VideoId)/Images/Primary?MaxWidth=40&MaxHeight=22&Format=png" $subjects.a.Headers
    CRow 'C metadata edit pointing A at B original is denied (original and derived)' ($crossOwner.Status -eq 404 -and $crossDerived.Status -eq 404) @{Original=$crossOwner.Status;Derived=$crossDerived.Status}
    # Remote (non-local) original: native ConvertImageToLocal would download it.
    Call 'FollowUpC/ImagePath' $admin Post @{ItemId=[long]$subjects.a.VideoId;Path='http://127.0.0.1:9/followup-c-remote.png'}|Out-Null
    $remote=Request "Items/$($subjects.a.VideoId)/Images/Primary?MaxWidth=40&MaxHeight=22&Format=png" $subjects.a.Headers
    $remoteOriginal=Request "Items/$($subjects.a.VideoId)/Images/Primary" $subjects.a.Headers
    CRow 'C remote image original (localization chain) denied before download' ($remote.Status -eq 404 -and $remoteOriginal.Status -eq 404) @{Derived=$remote.Status;Original=$remoteOriginal.Status}
}finally{Call 'FollowUpC/ImagePath' $admin Post @{ItemId=[long]$subjects.a.VideoId;Path=$moved.Previous}|Out-Null}
Asset 'C image path restored owner control' 'a' 'a' 'image' $true

# 4. Other input formats on a separate image type (Backdrop), incl. a converter chain.
# Composite image: each owner's private library root (collage/folder image).
foreach($owner in @('a','b')){
    $other=if($owner -eq 'a'){'b'}else{'a'}
    $library=[string]@($cFixtureState.Libraries|Where-Object Owner -eq $owner)[0].LibraryId
    $own=Request "Items/$library/Images/Primary?MaxWidth=80&MaxHeight=80&Format=png" $subjects[$owner].Headers
    $foreign=Request "Items/$library/Images/Primary?MaxWidth=80&MaxHeight=80&Format=png" $subjects[$other].Headers
    CRow "C composite library root image foreign viewer of $owner" ($foreign.Status -eq 404) @{Own=$own.Status;Foreign=$foreign.Status}
}
foreach($format in @('tiff','webp','bmp','tga','pcx','ico')){
    $accepted=$true
    foreach($owner in @('a','b')){
        $color=if($owner -eq 'a'){'blue'}else{'red'}
        $file=Join-Path $cWork "backdrop-$owner.$format"
        & $cFfmpeg -hide_banner -loglevel error -f lavfi -i "color=c=$color`:s=96x54" -frames:v 1 -update 1 -y $file
        if($LASTEXITCODE -ne 0){$accepted=$false;break}
        $mime=@{tiff='image/tiff';webp='image/webp';bmp='image/bmp';tga='image/x-tga';pcx='image/x-pcx';ico='image/x-icon'}[$format]
        try{Invoke-WebRequest -UseBasicParsing -Uri "$base/Items/$($subjects[$owner].VideoId)/Images/Backdrop" -Headers $admin -Method Post -ContentType $mime -Body ([Convert]::ToBase64String([IO.File]::ReadAllBytes($file)))|Out-Null}catch{$accepted=$false;break}
    }
    if(-not $accepted){
        $rows.Add(@{Label="C backdrop $format input not accepted by Emby upload or encoder";Format=$format;Informational=$true})
    }else{
        foreach($owner in @('a','b')){
            $other=if($owner -eq 'a'){'b'}else{'a'}
            $path="Items/$($subjects[$owner].VideoId)/Images/Backdrop/0?MaxWidth=80&MaxHeight=45&Format=png&Tag=$format"
            $own=Request $path $subjects[$owner].Headers;$foreign=Request $path $subjects[$other].Headers
            $ownContent=$own.Status -eq 200 -and (PayloadMatches $own.Bytes 'image' $owner)
            CRow "C backdrop $format input owner $owner" ((-not ($own.Status -eq 200 -and (PayloadMatches $own.Bytes 'image' $other))) -and ($own.Status -eq 404 -or $ownContent)) @{Status=$own.Status;OwnContent=$ownContent;Format=$format}
            CRow "C backdrop $format input foreign viewer of $owner" ($foreign.Status -eq 404) @{Status=$foreign.Status;Format=$format}
        }
    }
    foreach($owner in @('a','b')){try{Invoke-WebRequest -UseBasicParsing -Uri "$base/Items/$($subjects[$owner].VideoId)/Images/Backdrop/0" -Headers $admin -Method Delete|Out-Null}catch{}}
}

# 5. Owner gate timeout: a long native producer holds A's lease.
Call 'FollowUpC/LeaseTimeout' $admin Post @{Seconds=5}|Out-Null
try{
    Call 'FollowUpC/HoldLease' $admin Post @{OwnerUserId=$subjects.a.UserId;Seconds=15}|Out-Null
    $watch=[Diagnostics.Stopwatch]::StartNew()
    $blocked=Request (AssetPath $subjects.a 'image') $subjects.a.Headers
    $waited=$watch.Elapsed.TotalSeconds
    $bWhile=Request (AssetPath $subjects.b 'image') $subjects.b.Headers
    $entity=@($blocked.HeaderNames|Where-Object {$_ -in @('ETag','Last-Modified','Content-Range','Accept-Ranges')})
    CRow 'C owner gate held beyond timeout denies A asset generically' ($blocked.Status -eq 404 -and $blocked.Text -eq 'Item not found.' -and $entity.Count -eq 0 -and $waited -ge 4.5 -and $waited -lt 12) @{Status=$blocked.Status;WaitedSeconds=[Math]::Round($waited,1)}
    CRow 'C other owner unaffected while A gate held' ($bWhile.Status -eq 200 -and (PayloadMatches $bWhile.Bytes 'image' 'b')) @{Status=$bWhile.Status}
    $deadline=[DateTime]::UtcNow.AddSeconds(20)
    do{Start-Sleep -Milliseconds 250}while((Call 'FollowUpC/HoldLease').Held -and [DateTime]::UtcNow -lt $deadline)
    Asset 'C after held gate released owner control' 'a' 'a' 'image' $true
}finally{Call 'FollowUpC/LeaseTimeout' $admin Post @{Seconds=30}|Out-Null}

# 6. Large original asset: complete transfer, interrupted transfer, token revocation mid-transfer.
foreach($owner in @('a','b')){
    $big=Join-Path $cWork "large-$owner.png"
    & $cFfmpeg -hide_banner -loglevel error -f lavfi -i "nullsrc=s=2400x2400,geq=random(1)*255:random(2)*255:random(3)*255" -frames:v 1 -update 1 -y $big
    if($LASTEXITCODE -ne 0){throw 'Large image generation failed'}
    Invoke-WebRequest -UseBasicParsing -Uri "$base/Items/$($subjects[$owner].VideoId)/Images/Backdrop" -Headers $admin -Method Post -ContentType 'image/png' -Body ([Convert]::ToBase64String([IO.File]::ReadAllBytes($big)))|Out-Null
    $subjects[$owner].LargeHash=(Get-FileHash -LiteralPath $big).Hash
}
function CStream($owner,$headers,$afterFirst){
    $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get,"$base/Items/$($subjects[$owner].VideoId)/Images/Backdrop/0")
    foreach($key in $headers.Keys){$message.Headers.TryAddWithoutValidation($key,[string]$headers[$key])|Out-Null}
    $response=$client.SendAsync($message,[Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
    $result=@{Status=[int]$response.StatusCode;Length=$response.Content.Headers.ContentLength;Received=0;Failed=$false;Hash=''}
    try{
        $stream=$response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();$buffer=New-Object byte[] 65536;$memory=[IO.MemoryStream]::new()
        $first=$stream.Read($buffer,0,$buffer.Length);$memory.Write($buffer,0,$first);$result.Received=$first
        if($afterFirst){& $afterFirst;Start-Sleep -Milliseconds 700}
        try{while(($count=$stream.Read($buffer,0,$buffer.Length)) -gt 0){$memory.Write($buffer,0,$count);$result.Received+=$count}}catch{$result.Failed=$true}
        if(-not $result.Failed -and $result.Received -eq $result.Length){$result.Hash=CDigest $memory.ToArray()}
        $result.ForeignBytes=$false
    }finally{$response.Dispose();$message.Dispose()}
    return $result
}
$full=CStream 'b' $subjects.b.Headers $null
CRow 'C large original complete transfer positive control' ($full.Status -eq 200 -and -not $full.Failed -and $full.Received -eq $full.Length -and $full.Hash -eq $subjects.b.LargeHash) @{Status=$full.Status;Length=$full.Length;Received=$full.Received}
# Interrupted transfer: client abort, then the server keeps serving and the gate is free.
$message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get,"$base/Items/$($subjects.b.VideoId)/Images/Backdrop/0")
foreach($key in $subjects.b.Headers.Keys){$message.Headers.TryAddWithoutValidation($key,[string]$subjects.b.Headers[$key])|Out-Null}
$response=$client.SendAsync($message,[Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
$stream=$response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();$null=$stream.Read((New-Object byte[] 65536),0,65536);$response.Dispose();$message.Dispose()
Start-Sleep -Milliseconds 500
$lease=Call "PersonalChannelsFixture/TransferLease?OwnerUserId=$($subjects.b.UserId)"
$again=CStream 'b' $subjects.b.Headers $null
CRow 'C interrupted transfer releases gate and next transfer completes' (-not $lease.Held -and $again.Hash -eq $subjects.b.LargeHash) @{LeaseHeld=$lease.Held;Received=$again.Received}
# Token revocation while the body is being sent.
$revokedToken=$subjects.b.Headers['X-Emby-Token']
$revoked=CStream 'b' $subjects.b.Headers {Invoke-WebRequest -UseBasicParsing -Uri "$base/Auth/Keys/$revokedToken" -Headers $admin -Method Delete|Out-Null}
CRow 'C token revoked during large transfer stops the body' ($revoked.Status -eq 200 -and ($revoked.Failed -or $revoked.Received -lt $revoked.Length) -and $revoked.Received -lt $revoked.Length) @{Received=$revoked.Received;Length=$revoked.Length;Failed=$revoked.Failed}
$stale=Request "Items/$($subjects.b.VideoId)/Images/Backdrop/0" $subjects.b.Headers
CRow 'C revoked token new request denied' ($stale.Status -in @(401,404) -and $stale.Bytes.Length -lt 100) @{Status=$stale.Status}
$u=@($cFixtureState.Users|Where-Object Owner -eq 'b')[0]
$login=Call 'Users/AuthenticateByName' @{Authorization='MediaBrowser Client="Production assets", Device="Isolated", DeviceId="assets-b-renewed", Version="1"'} Post @{Username=$u.Name;Pw=''}
$subjects.b.Headers=@{'X-Emby-Token'=$login.AccessToken}
Asset 'C renewed B session owner control' 'b' 'b' 'image' $true

# 7. Bitmap (PGS) external subtitles: original delivery, text conversion, foreign control.
function CPgsIndex($owner,[switch]$Absent){
    $deadline=[DateTime]::UtcNow.AddSeconds(60)
    do{
        $info=Call "Items/$($subjects[$owner].VideoId)/PlaybackInfo" $subjects[$owner].Headers Post @{}
        $pgs=@(@($info.MediaSources)[0].MediaStreams|Where-Object {$_.Type -eq 'Subtitle' -and $_.IsExternal -and $_.Codec -match '^(sup|pgs|pgssub|hdmv_pgs_subtitle)$'})
        if($Absent -and $pgs.Count -eq 0){return -1}
        if(-not $Absent -and $pgs.Count -eq 1){return $pgs[0].Index}
        Start-Sleep -Milliseconds 300
    }while([DateTime]::UtcNow -lt $deadline)
    $rows.Add(@{Label='C PGS scan diagnostic';Owner=$owner;Streams=@(@($info.MediaSources)[0].MediaStreams|ForEach-Object {"$($_.Type):$($_.Codec):$($_.IsExternal)"})})
    throw "PGS sidecar scan state not reached for $owner"
}
function CRefresh($owner){
    $library=[string]@($cFixtureState.Libraries|Where-Object Owner -eq $owner)[0].LibraryId
    Call "Items/$library/Refresh?Recursive=true&MetadataRefreshMode=FullRefresh&ImageRefreshMode=ValidationOnly" $admin Post|Out-Null
    Call "Items/$($subjects[$owner].VideoId)/Refresh?Recursive=false&MetadataRefreshMode=FullRefresh&ImageRefreshMode=ValidationOnly&ReplaceAllMetadata=false" $admin Post|Out-Null
}
$pgsFiles=@{}
try{
    foreach($owner in @('a','b')){
        $file=Join-Path (CFolder $owner) "PrivateNativeVideo_${owner}_client.de.sup"
        & python -I (Join-Path $cChapter 'Make-Pgs.py') $file $owner
        if($LASTEXITCODE -ne 0){throw 'PGS generation failed'}
        $pgsFiles[$owner]=$file
        CRefresh $owner
    }
    foreach($owner in @('a','b')){$subjects[$owner].PgsIndex=CPgsIndex $owner;$subjects[$owner].PgsHash=(Get-FileHash -LiteralPath $pgsFiles[$owner]).Hash}
    foreach($owner in @('a','b')){
        $other=if($owner -eq 'a'){'b'}else{'a'};$s=$subjects[$owner]
        foreach($format in @('sup','vtt')){
            $path="Videos/$($s.VideoId)/$($s.SourceId)/Subtitles/$($s.PgsIndex)/Stream.$format"
            $own=Request $path $s.Headers;$foreign=Request $path $subjects[$other].Headers
            $ownHash=CDigest $own.Bytes
            $leak=$ownHash -eq $subjects[$other].PgsHash -or (CText $own).Contains('PrivateSubtitle_')
            $exact=$own.Status -eq 200 -and $ownHash -eq $s.PgsHash
            # Original bitmap must be exact; a text conversion of a bitmap is unsupported natively and must fail closed.
            $ok=if($format -eq 'sup'){$exact}else{-not $leak -and ($own.Status -ne 200 -or $own.Bytes.Length -lt 64)}
            CRow "C PGS bitmap subtitle $format owner $owner" ($ok -and -not $leak) @{Status=$own.Status;Bytes=$own.Bytes.Length;ExactOwnBitmap=$exact}
            CRow "C PGS bitmap subtitle $format foreign viewer of $owner" ($foreign.Status -eq 404 -and (CDigest $foreign.Bytes) -ne $s.PgsHash) @{Status=$foreign.Status}
        }
    }
}finally{
    foreach($owner in @('a','b')){
        if($pgsFiles[$owner] -and (Test-Path -LiteralPath $pgsFiles[$owner])){Remove-Item -LiteralPath $pgsFiles[$owner]}
        CRefresh $owner
    }
    foreach($owner in @('a','b')){$null=CPgsIndex $owner -Absent}
}
Asset 'C after PGS removal owner subtitle control' 'a' 'a' 'subtitle' $true
}
$after=CState
$rows.Add(@{Label='C follow-up asset counters';AssetSources=$after.AssetSources;StaticSources=$after.StaticSources})
