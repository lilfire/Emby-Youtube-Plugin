param([string]$Output='',[switch]$Extended,[switch]$CacheAliases,[ValidateSet('mpeg4','hevc')][string]$ConversionCodec='mpeg4',[switch]$AlternateOwnerProfile,[switch]$StoreFailure,[switch]$KeepOnFailure)
# Actual production publication -> native Sync -> native HTTP writers.
# Every negative reference is paired with an owner response containing bytes.
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$scripts=Join-Path $repo 'verification/PersonalChannels'
. (Join-Path $scripts 'NativeReadyHelpers.ps1')
. (Join-Path $PSScriptRoot 'SyncStorageFailureControls.ps1')
if(-not $env:PERSONAL_YOUTUBE_TEST_ROOT){throw 'Explicit task-owned test root required'}
if(Test-Path (Join-Path $root 'data/data/youtube-personal')){throw 'A fresh fixture is required'}
if(-not $Output){$Output=Join-Path $PSScriptRoot 'bin/sync-core-results.json'}
if(Test-Path -LiteralPath $Output){throw 'Preserve previous evidence before replay'}
$plugin=Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll'
$bfixture=Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll'
$before=@{Plugin=(Get-FileHash $plugin).Hash;BFixture=(Get-FileHash $bfixture).Hash;Fixture=(Get-FileHash (Join-Path $scripts 'bin/Release/net6.0/PersonalChannelsFixture.dll')).Hash}
Copy-Item -LiteralPath $bfixture -Destination (Join-Path $root 'data/plugins/FollowUpBFixture.dll')
$published=@{};$profiles=@{};$jobs=[Collections.Generic.List[object]]::new();$cleanup=@{};$failure=$null;$readback=$null;$cacheAliasLibrary=$null;$cacheAliasReferences=@();$cacheAliasGone=$null
if($CacheAliases -and -not $Extended){throw 'Cache aliases require the full Sync control matrix'}
function Row($entry){$rows.Add($entry)|Out-Null;if($entry.ContainsKey('Pass') -and -not $entry.Pass){throw ('B Sync control failed: '+$entry.Label)}}
function Hash($bytes){$sha=[Security.Cryptography.SHA256]::Create();try{[BitConverter]::ToString($sha.ComputeHash([byte[]]$bytes)).Replace('-','')}finally{$sha.Dispose()}}
function JobData($id){@((Call 'FollowUpB/SyncJobs')|Where-Object Id -eq $id)[0]}
function WaitBServer {
    $deadline=[DateTime]::UtcNow.AddSeconds(60)
    do{try{$r=Request 'System/Info';if($r.Status -eq 200){return}}catch{};Start-Sleep -Milliseconds 200}while([DateTime]::UtcNow -lt $deadline)
    throw 'Owned B server did not become ready'
}
try{
    & (Join-Path $scripts 'Start-NativeClientFixture.ps1')|Out-Null
    $preparation=Get-Content (Join-Path $root 'preparation.json') -Raw|ConvertFrom-Json
    if($preparation.HardwareDetectionStartupDisabled){
        $software=Call 'FollowUpB/SoftwareFixture' $admin Post @{}
        Row @{Label='Marked fixture initializes actual native software FFmpeg capabilities and codecs';Pass=$software.Configured -and $software.Installed -and $software.NativeSoftwareCapabilitiesReady -and $software.NativeSoftwareCodecsReady;Fixture=$software}
    }
    $fixture=Get-Content (Join-Path $scripts 'bin/native-client-state.json') -Raw|ConvertFrom-Json
    Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
    $gate=Call 'FollowUpB/Gate' $admin
    Row @{Label='Production Sync contract and hooks installed';Pass=[bool]$gate.Installed;Gate=$gate}
    foreach($owner in @('a','b')){
        $u=@($fixture.Users|Where-Object Owner -eq $owner)[0]
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B Sync closure`",Device=`"Isolated`",DeviceId=`"b-core-$owner`",Version=`"1`""} Post @{Username=$u.Name;Pw=''}
        $subjects[$owner]=@{UserId=$u.UserId;Headers=@{'X-Emby-Token'=$login.AccessToken}}
        $policy=(Call "Users/$($u.UserId)").Policy;$policy.EnableAllFolders=$true
        Call "Users/$($u.UserId)/Policy" $admin Post $policy|Out-Null
        $ownerCodec=if($AlternateOwnerProfile -and $owner -eq 'b'){if($ConversionCodec -eq 'mpeg4'){'hevc'}else{'mpeg4'}}else{$ConversionCodec}
        Call 'Sessions/Capabilities/Full' $subjects[$owner].Headers Post @{Id=$login.SessionInfo.Id;SupportsSync=$true;PlayableMediaTypes=@('Video');DeviceProfile=@{Name="B native $ownerCodec";DirectPlayProfiles=@();TranscodingProfiles=@(@{Container='mp4';Type='Video';VideoCodec=$ownerCodec;AudioCodec='aac';Context='Static';Protocol='http'})}}|Out-Null
        $profiles[$owner]=Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers Post @{ExpectedRevision=0;Channels=@('UC'+('a'*22))}
        $source=Join-Path (@($fixture.Libraries|Where-Object Owner -eq $owner)[0].Folder) "PrivateNativeVideo_${owner}_client.mp4"
        $published[$owner]=Call 'FollowUpB/Publish' $admin Post @{OwnerUserId=$u.UserId;Source=$source;VideoId=$(if($owner -eq 'a'){'SyncVideoA1'}else{'SyncVideoB1'})}
        Row @{Label="$owner published original content proof";Pass=[bool]$published[$owner].ContentProofRecorded}
        foreach($quality in @('Original','Custom')){
            $r=Request 'Sync/Jobs' $subjects[$owner].Headers Post @{TargetId="b-core-$owner";ItemIds=@($published[$owner].VideoId);UserId=$u.UserId;Quality=$quality;Profile='General';Bitrate=100000;Container='mp4';VideoCodec=$ownerCodec;AudioCodec='aac'}
            $created=if($r.Status -eq 200){$r.Text|ConvertFrom-Json}else{$null}
            $job=if($created.Job){$created.Job}else{$created}
            Row @{Label="$owner creates own $quality Sync";Pass=$r.Status -eq 200 -and [bool]$job.Id;Status=$r.Status}
            $jobs.Add(@{Owner=$owner;Quality=$quality;Codec=$ownerCodec;Id=[string]$job.Id})
        }
    }
    $task=@((Call 'ScheduledTasks')|Where-Object Key -eq 'SyncPrepare')[0]
    Call "ScheduledTasks/Running/$($task.Id)" $admin Post|Out-Null
    $deadline=[DateTime]::UtcNow.AddSeconds(90)
    do{
        $pending=@($jobs|Where-Object{$native=JobData $_.Id;-not $native -or -not @($native.Items).Count -or @($native.Items|Where-Object Status -ne 'ReadyToTransfer').Count})
        if(-not $pending.Count){break};Start-Sleep -Milliseconds 200
    }while([DateTime]::UtcNow -lt $deadline)
    if($Extended){
        foreach($actor in @('a','b')){
            $ownIds=@($jobs|Where-Object Owner -eq $actor|ForEach-Object Id)
            $list=Call 'Sync/Jobs?EnableTotalRecordCount=true&Limit=1&StartIndex=1' $subjects[$actor].Headers
            Row @{Label="$actor job paging and counts exclude other owner";Pass=@($list.Items).Count -eq 1 -and $list.TotalRecordCount -eq 2 -and [string]$list.Items[0].Id -in $ownIds;Count=$list.TotalRecordCount}
            $list=Call 'Sync/JobItems?EnableTotalRecordCount=true&Limit=1&StartIndex=0' $subjects[$actor].Headers
            Row @{Label="$actor unscoped job-item paging and counts exclude other owner";Pass=@($list.Items).Count -eq 1 -and $list.TotalRecordCount -eq 2 -and [string]$list.Items[0].JobId -in $ownIds;Count=$list.TotalRecordCount}
            # Windows PowerShell ConvertFrom-Json emits its Object[] as one
            # pipeline object. Direct assignment retains the native list;
            # wrapping Call in @() would add another array dimension.
            $ready=Call "Sync/Items/Ready?TargetId=b-core-$actor" $subjects[$actor].Headers
            Row @{Label="$actor own Ready target returns exactly own prepared jobs";Pass=$ready.Count -eq 2 -and @($ready|Where-Object{[string]$_.SyncJobId -notin $ownIds}).Count -eq 0;Count=$ready.Count}
            $other=if($actor -eq 'a'){'b'}else{'a'}
            $forged=Request "Sync/Jobs?UserId=$($subjects[$other].UserId)" $subjects[$actor].Headers
            Row @{Label="$actor forged list subject is denied";Pass=$forged.Status -in @(401,403,404);Status=$forged.Status}
        }
    }
    foreach($job in $jobs){
        $native=JobData $job.Id;$item=@($native.Items)[0]
        Row @{Label="$($job.Owner) $($job.Quality) reaches native ReadyToTransfer";Pass=$item -and $item.Status -eq 'ReadyToTransfer';Status=$item.Status;Gate=(Call 'FollowUpB/Gate' $admin)}
        $job.ItemId=[string]$item.Id;$job.Hash=(Get-FileHash -LiteralPath $item.OutputPath).Hash;$job.OutputPath=[string]$item.OutputPath
        if($job.Quality -eq 'Custom'){
            $probeText=& (Join-Path $root 'server/system/ffprobe.exe') -v error -select_streams v:0 -show_entries stream=codec_name -of json $job.OutputPath
            $probe=$probeText|ConvertFrom-Json
            $original=Join-Path (@($fixture.Libraries|Where-Object Owner -eq $job.Owner)[0].Folder) "PrivateNativeVideo_$($job.Owner)_client.mp4"
            Row @{Label="$($job.Owner) native conversion produces the requested $($job.Codec) profile with distinct bytes";Pass=$LASTEXITCODE -eq 0 -and $probe.streams[0].codec_name -eq $job.Codec -and $job.Hash -ne (Get-FileHash -LiteralPath $original).Hash;Codec=$probe.streams[0].codec_name}
        }
        $other=if($job.Owner -eq 'a'){'b'}else{'a'}
        foreach($actor in @($job.Owner,$other,'admin','anonymous')){
            $headers=if($actor -eq 'admin'){$admin}elseif($actor -eq 'anonymous'){@{}}else{$subjects[$actor].Headers}
            foreach($path in @("Sync/Jobs/$($job.Id)","Sync/JobItems?JobId=$($job.Id)","Sync/JobItems/$($job.ItemId)/File")){
                $r=Request $path $headers
                $allowed=$actor -eq $job.Owner
                $isFile=$path.EndsWith('/File')
                $matches=$isFile -and (Hash $r.Bytes) -eq $job.Hash
                Row @{Label="$actor reads $($job.Owner) $($job.Quality) $(if($isFile){'bytes'}else{'metadata'})";Status=$r.Status;
                  MatchesOutput=[bool]$matches;Pass=$(if($allowed){$r.Status -eq 200 -and (-not $isFile -or $matches)}else{$r.Status -in @(401,403,404) -and -not $matches})}
            }
        }
        if($Extended){
            $filePath="Sync/JobItems/$($job.ItemId)/File"
            $head=Request $filePath $subjects[$job.Owner].Headers Head
            Row @{Label="$($job.Owner) own $($job.Quality) HEAD";Status=$head.Status;Pass=$head.Status -eq 200 -and $head.Bytes.Length -eq 0}
            $rangeHeaders=@{};foreach($k in $subjects[$job.Owner].Headers.Keys){$rangeHeaders[$k]=$subjects[$job.Owner].Headers[$k]};$rangeHeaders.Range='bytes=4-23'
            $partial=Request $filePath $rangeHeaders
            $expected=[IO.File]::ReadAllBytes($job.OutputPath)[4..23]
            Row @{Label="$($job.Owner) own $($job.Quality) exact range bytes";Status=$partial.Status;Pass=$partial.Status -eq 206 -and (Hash $partial.Bytes) -eq (Hash $expected) -and $partial.Bytes.Length -eq 20}
            $denied=Request $filePath $subjects[$other].Headers Head
            $entity=@($denied.HeaderNames|Where-Object{$_ -in @('ETag','Content-Disposition','Content-Range','Last-Modified')})
            Row @{Label="$other foreign $($job.Quality) HEAD has no entity headers";Status=$denied.Status;EntityHeaders=$entity;Pass=$denied.Status -in @(401,403,404) -and $entity.Count -eq 0}
        }
    }
    if($StoreFailure){SyncStorageFailureControls}
    if($CacheAliases){
        $converted=@($jobs|Where-Object{$_.Owner -eq 'a' -and $_.Quality -eq 'Custom'})[0]
        $aliasPath=Split-Path $converted.OutputPath
        $aliasName='B private Sync cache alias'
        Call 'Library/VirtualFolders' $admin Post @{Name=$aliasName;CollectionType='homevideos';Paths=@($aliasPath);RefreshLibrary=$true;LibraryOptions=@{EnableRealtimeMonitor=$false;SaveLocalMetadata=$false}}|Out-Null
        $cacheAliasLibrary=@((Call 'FollowUpB/NativeLibraries')|Where-Object Name -eq $aliasName)[0]
        Row @{Label='A real native library is registered over the private converted cache';Pass=[bool]$cacheAliasLibrary.ItemId}
        # Creation already requests a native refresh. The protected HTTP
        # refresh endpoint correctly rejects this internal-cache root.
        $deadline=[DateTime]::UtcNow.AddSeconds(30);$aliases=@()
        do{$aliases=Call "FollowUpB/NativeCacheItems?LibraryId=$($cacheAliasLibrary.ItemId)";if(@($aliases).Count -gt 0){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
        Row @{Label='The cache alias contains an actually indexed native video';Pass=@($aliases).Count -gt 0}
        $cacheAliasReferences=@([string]$cacheAliasLibrary.ItemId)+@($aliases|ForEach-Object{[string]$_.Id;[string]$_.Guid})
        foreach($actor in @('a','b','admin','anonymous')){
            $headers=if($actor -eq 'admin'){$admin}elseif($actor -eq 'anonymous'){@{}}else{$subjects[$actor].Headers}
            $r=Request "Items?ParentId=$($cacheAliasLibrary.ItemId)&Recursive=true&IncludeItemTypes=Video" $headers
            $visible=@();if($r.Status -eq 200){$visible=@(($r.Text|ConvertFrom-Json).Items)}
            Row @{Label="$actor cannot discover an internal Sync cache as library media";Pass=$r.Status -in @(200,401,403,404) -and $visible.Count -eq 0;Status=$r.Status;VisibleCount=$visible.Count;VisibleIds=@($visible|ForEach-Object Id)}
            $rootReference=Request "Items/$($cacheAliasLibrary.ItemId)" $headers
            Row @{Label="$actor cannot read the internal cache library root";Pass=$rootReference.Status -in @(401,403,404);Status=$rootReference.Status}
            foreach($alias in $aliases){foreach($reference in @($alias.Id,$alias.Guid)){
                foreach($path in @("Items/$reference","Videos/$reference/stream.mp4?Static=true","Items/$reference/Download")){
                    $r=Request $path $headers
                    Row @{Label="$actor cannot use a cache-alias direct reference: $path";Pass=$r.Status -in @(401,403,404) -and (Hash $r.Bytes) -ne $converted.Hash;Status=$r.Status}
                }
            }}
        }
        $r=Request "Sync/JobItems/$($converted.ItemId)/File" $subjects.a.Headers
        Row @{Label='The owner still receives exact bytes through the supported Sync writer';Pass=$r.Status -eq 200 -and (Hash $r.Bytes) -eq $converted.Hash}
        $ordinary=@($fixture.Libraries|Where-Object Owner -eq 'a')[0]
        $r=Request "Videos/$($ordinary.VideoId)/stream.mp4?Static=true" $subjects.a.Headers
        $ordinaryHash=(Get-FileHash (Join-Path $ordinary.Folder 'PrivateNativeVideo_a_client.mp4')).Hash
        Row @{Label='Ordinary public library bytes remain available with a cache alias present';Pass=$r.Status -eq 200 -and (Hash $r.Bytes) -eq $ordinaryHash}
    }
    if($Extended){
        $aJob=@($jobs|Where-Object Owner -eq 'a')[0]
        foreach($operation in @(@{Path="Sync/Jobs/$($aJob.Id)";Method='Delete'},@{Path="Sync/Jobs/$($aJob.Id)";Method='Post'},
            @{Path="Sync/JobItems/$($aJob.ItemId)/Enable";Method='Post'},@{Path="Sync/JobItems/$($aJob.ItemId)/MarkForRemoval";Method='Post'},
            @{Path="Sync/JobItems/$($aJob.ItemId)/UnmarkForRemoval";Method='Post'},@{Path="Sync/JobItems/$($aJob.ItemId)/Transferred";Method='Post'},
            @{Path="Sync/JobItems/$($aJob.ItemId)";Method='Delete'})){
            $r=Request $operation.Path $subjects.b.Headers $operation.Method @{}
            Row @{Label="Foreign mutation $($operation.Method) $($operation.Path)";Status=$r.Status;Pass=$r.Status -in @(401,403,404)}
        }
        $dto=Call "Sync/Jobs/$($aJob.Id)" $subjects.a.Headers;$dto.Name='B closure owner rename'
        $r=Request "Sync/Jobs/$($aJob.Id)" $subjects.a.Headers Post $dto
        $own=Call "Sync/Jobs/$($aJob.Id)" $subjects.a.Headers
        Row @{Label='Owner update persists through native Sync manager';Status=$r.Status;Pass=$r.Status -in @(200,204) -and $own.Name -eq 'B closure owner rename'}
        $p=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers
        Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$p.Revision}|Out-Null
        Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects.a.UserId}|Out-Null
        $deadline=[DateTime]::UtcNow.AddSeconds(15)
        do{$gate=Call 'FollowUpB/Sweep' $admin Post;if($gate.Purged -ge 2){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
        foreach($job in @($jobs|Where-Object Owner -eq 'a')){
            foreach($path in @("Sync/Jobs/$($job.Id)","Sync/JobItems/$($job.ItemId)/File")){
                $r=Request $path $subjects.a.Headers
                Row @{Label="Retired A reference $path";Status=$r.Status;Pass=$r.Status -in @(401,403,404) -and (Hash $r.Bytes) -ne $job.Hash}
            }
            Row @{Label="Retired A $($job.Quality) filesystem output is gone";Pass=-not(Test-Path -LiteralPath $job.OutputPath)}
        }
        if($CacheAliases){
            $aliasId=[string]$cacheAliasLibrary.ItemId
            Call 'Library/VirtualFolders/Delete' $admin Post @{Id=$aliasId}|Out-Null
            $cacheAliasGone=@((Call 'FollowUpB/NativeLibraries')|Where-Object ItemId -eq $aliasId).Count -eq 0
            Row @{Label='The manually indexed cache alias is removed from native registration';Pass=$cacheAliasGone}
            $cacheAliasLibrary=$null
        }
        $beforePid=[int](Get-Content (Join-Path $root 'server.pid'))
        & $control -Stop|Out-Null;& $control|Out-Null;WaitBServer
        $deadline=[DateTime]::UtcNow.AddSeconds(60)
        do{try{$guard=Call 'PersonalChannelsFixture/Guard';if($guard.Ready){break}}catch{};Start-Sleep -Milliseconds 200}while([DateTime]::UtcNow -lt $deadline)
        Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
        $afterPid=[int](Get-Content (Join-Path $root 'server.pid'))
        Row @{Label='Actual native restart restores production Sync contract';Pass=$beforePid -ne $afterPid -and [bool](Call 'FollowUpB/Gate' $admin).Installed}
        if($CacheAliases){foreach($actor in @('a','b','admin','anonymous')){
            $headers=if($actor -eq 'admin'){$admin}elseif($actor -eq 'anonymous'){@{}}else{$subjects[$actor].Headers}
            foreach($reference in $cacheAliasReferences){
                $r=Request "Items/$reference" $headers
                Row @{Label="$actor historical cache alias remains denied after deletion and restart: $reference";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
            }
        }}
        foreach($job in $jobs){
            $r=Request "Sync/JobItems/$($job.ItemId)/File" $subjects[$job.Owner].Headers
            $match=(Hash $r.Bytes) -eq $job.Hash
            Row @{Label="Restarted $($job.Owner) $($job.Quality) retained file reference";Status=$r.Status;MatchesOutput=$match;
              Pass=$(if($job.Owner -eq 'a'){$r.Status -in @(401,403,404) -and -not $match}else{$r.Status -eq 200 -and $match})}
        }
        $orphan=@($jobs|Where-Object{$_.Owner -eq 'b' -and $_.Quality -eq 'Custom'})[0]
        $dropped=Call 'FollowUpB/DropNativeJob' $admin Post @{JobId=[long]$orphan.Id}
        Row @{Label='Native job rows removed without a filesystem cleanup';Pass=$dropped.NativeJobGone -and -not $dropped.FilesystemCleanupInvoked}
        $deadline=[DateTime]::UtcNow.AddSeconds(15)
        do{Call 'FollowUpB/Sweep' $admin Post|Out-Null;if(-not(Test-Path -LiteralPath $orphan.OutputPath)){break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $deadline)
        Row @{Label='Durable provenance purges orphan output without native job lookup';Pass=-not(Test-Path -LiteralPath $orphan.OutputPath)}
        $remaining=@($jobs|Where-Object{$_.Owner -eq 'b' -and $_.Quality -eq 'Original'})[0]
        $r=Request "Sync/JobItems/$($remaining.ItemId)/File" $subjects.b.Headers
        Row @{Label='Other B job remains usable after orphan cleanup';Status=$r.Status;Pass=$r.Status -eq 200 -and (Hash $r.Bytes) -eq $remaining.Hash}
    }
    foreach($actor in @('a','b')){
        $other=if($actor -eq 'a'){'b'}else{'a'}
        $r=Request 'Sync/Jobs' $subjects[$actor].Headers Post @{TargetId="b-core-$actor";ItemIds=@($published[$other].VideoId);UserId=$subjects[$other].UserId;Quality='Original'}
        Row @{Label="$actor cannot create with foreign source and forged owner";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
        $r=Request "Sync/Items/Ready?TargetId=b-core-$other" $subjects[$actor].Headers
        Row @{Label="$actor cannot read foreign Ready target";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
    }
    $completed=$true
}catch{$failure=$_.Exception.GetType().Name;throw}
finally{
    try{
        $installed=(Get-FileHash (Join-Path $root 'data/plugins/Emby.YouTubePlugin.dll')).Hash
        $readback=@{Before=$before;InstalledPlugin=$installed;BuildAfter=(Get-FileHash $plugin).Hash;Matched=$installed -eq $before.Plugin -and (Get-FileHash $plugin).Hash -eq $before.Plugin}
        if($failure -and $KeepOnFailure){$cleanup=@{RetainedForDiagnosis=$true;ServerStopped=$false}}else{
        if($cacheAliasLibrary){Call 'Library/VirtualFolders/Delete' $admin Post @{Id=$cacheAliasLibrary.ItemId}|Out-Null}
        foreach($owner in @('a','b')){
            if($subjects.ContainsKey($owner)){
                try{$p=Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers;if($p.State -ne 'Deleted'){Call 'YouTubePlugin/MyProfile/Delete' $subjects[$owner].Headers Post @{ExpectedRevision=$p.Revision}|Out-Null};Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects[$owner].UserId}|Out-Null}catch{}
            }
        }
        try{Call 'FollowUpB/Sweep' $admin Post|Out-Null}catch{}
        & (Join-Path $scripts 'Start-NativeClientFixture.ps1') -Stop|Out-Null
        $cleanup=Get-Content (Join-Path $scripts 'bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
        }
    }finally{
        $client.Dispose()
        @{Completed=$completed;ErrorType=$failure;Observations=$rows.ToArray();ArtifactReadback=$readback;Cleanup=$cleanup;
          Jobs=$jobs.ToArray();ConversionCodec=$ConversionCodec;AlternateOwnerProfile=[bool]$AlternateOwnerProfile;Extended=[bool]$Extended;CacheAliases=[bool]$CacheAliases;CacheAliasLibraryGone=$cacheAliasGone;Scope='Native Publisher and Sync Original/Custom, native HTTP writers, and optional paging/mutations/revocation/restart/orphan cleanup; synthetic buffered video and synthetic SupportsSync client; no physical/offline client claim'}|ConvertTo-Json -Depth 12|Set-Content -LiteralPath $Output -Encoding UTF8
    }
}
Write-Output ('Sync core controls='+$rows.Count+'; completed='+$completed)
