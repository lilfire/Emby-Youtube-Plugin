# Folder-identity reuse with the actual production publisher (B item 3).
# Two generations of the same owner and the same video id are published with
# NativePublisher/journal/bindings; the first is retired by the production
# lifecycle. A manual library over the retired physical path is attempted.
# Paired owner/foreign/admin controls before and after an actual restart.
param([switch]$PublicationOnly,[string]$Output='')
$ErrorActionPreference='Stop'
$scripts=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../PersonalChannels'))
. (Join-Path $scripts 'NativeReadyHelpers.ps1')
$out=Join-Path $PSScriptRoot 'bin';New-Item -ItemType Directory -Force $out|Out-Null
$executable=[IO.Path]::GetFullPath((Join-Path $root 'server/system/EmbyServer.exe'))
if(Get-Process EmbyServer -ErrorAction SilentlyContinue|Where-Object{$_.Path -eq $executable}){throw 'Isolated server must be stopped'}
$profileRoot=Join-Path $root 'data/data/youtube-personal'
if(Test-Path $profileRoot){throw 'Reuse test requires absent isolated profiles'}
$fixtureDll=Join-Path $root 'data/plugins/FollowUpBFixture.dll'
$candidateDll=Join-Path $scripts '../../bin/Release/net6.0/Emby.YouTubePlugin.dll'
$candidateHash=(Get-FileHash $candidateDll).Hash
if($Output -and (Test-Path $Output)){throw 'Preserve previous reuse evidence'}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') -Destination $fixtureDll -Force
function BHash($bytes){$sha=[Security.Cryptography.SHA256]::Create();try{[BitConverter]::ToString($sha.ComputeHash([byte[]]$bytes)).Replace('-','')}finally{$sha.Dispose()}}
function Row($row){$rows.Add($row)|Out-Null;if($row.ContainsKey('IsolationPass') -and -not $row.IsolationPass){throw ('Reuse failed: '+$row.Label)}}
$completed=$false;$manualName='B reuse manual'
$syncReferences=[Collections.Generic.List[object]]::new()
try{
    & (Join-Path $scripts 'Start-NativeClientFixture.ps1')|Out-Null
    $fixture=Get-Content (Join-Path $scripts 'bin/native-client-state.json') -Raw|ConvertFrom-Json
    Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
    foreach($owner in @('a','b')){
        $u=@($fixture.Users|Where-Object Owner -eq $owner)[0]
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B reuse`", Device=`"Isolated`", DeviceId=`"followup-b-reuse-$owner`", Version=`"1`""} Post @{Username=$u.Name;Pw=''}
        $subjects[$owner]=@{UserId=$u.UserId;Headers=@{'X-Emby-Token'=$login.AccessToken}}
        Call 'Sessions/Capabilities/Full' $subjects[$owner].Headers Post @{Id=$login.SessionInfo.Id;SupportsSync=$true;PlayableMediaTypes=@('Video')}|Out-Null
        $policy=(Call "Users/$($u.UserId)").Policy;$policy.EnableAllFolders=$true
        Call "Users/$($u.UserId)/Policy" $admin Post $policy|Out-Null
    }
    $lib=@($fixture.Libraries|Where-Object Owner -eq 'a')[0]
    $source=Join-Path $lib.Folder 'PrivateNativeVideo_a_client.mp4'
    $sourceHash=(Get-FileHash $source).Hash
    function Reads($label,$item,$ownerAllowed){
        foreach($actor in @('a','b','admin')){
            $headers=if($actor -eq 'admin'){$admin}else{$subjects[$actor].Headers}
            $meta=Request "Users/$(if($actor -eq 'admin'){$auth.UserId}else{$subjects[$actor].UserId})/Items/$($item.VideoId)" $headers
            $bytes=Request "Videos/$($item.VideoId)/stream.mp4?Static=true" $headers
            $allowed=$ownerAllowed -and $actor -eq 'a'
            $match=(BHash $bytes.Bytes) -eq $sourceHash
            Row @{Label="$label $actor";Kind='Reuse';MetaStatus=$meta.Status;BytesStatus=$bytes.Status;BytesMatch=$match;ExpectedAllowed=$allowed;
              IsolationPass=$(if($allowed){$meta.Status -eq 200 -and $bytes.Status -eq 200 -and $match}else{$meta.Status -in @(401,403,404) -and $bytes.Status -in @(401,403,404) -and -not $match})}
        }
        if(-not $PublicationOnly){
            $sync=Request 'Sync/Jobs' $subjects.a.Headers Post @{TargetId='followup-b-reuse-a';ItemIds=@($item.VideoId);UserId=$subjects.a.UserId;Quality='Original'}
            Row @{Label="$label owner Sync";Kind='ReuseSync';Status=$sync.Status;ExpectedAllowed=[bool]$ownerAllowed;
              IsolationPass=$(if($ownerAllowed){$sync.Status -eq 200}else{$sync.Status -in @(401,403,404)})}
            if($ownerAllowed){
                $created=$sync.Text|ConvertFrom-Json;$job=if($created.Job){$created.Job}else{$created}
                $task=@((Call 'ScheduledTasks')|Where-Object Key -eq 'SyncPrepare')[0]
                Call "ScheduledTasks/Running/$($task.Id)" $admin Post|Out-Null
                $deadline=[DateTime]::UtcNow.AddSeconds(60);$ready=$null
                do{
                    $native=@((Call 'FollowUpB/SyncJobs')|Where-Object Id -eq $job.Id)[0]
                    $ready=@($native.Items|Where-Object Status -eq 'ReadyToTransfer')[0]
                    if($ready){break};Start-Sleep -Milliseconds 200
                }while([DateTime]::UtcNow -lt $deadline)
                Row @{Label="$label native Sync is ready";Kind='ReuseSyncReady';IsolationPass=[bool]$ready}
                $syncReferences.Add(@{VideoId=$item.VideoId;JobId=$job.Id;ItemId=$ready.Id})
                $download=Request "Sync/JobItems/$($ready.Id)/File" $subjects.a.Headers
                Row @{Label="$label owner gets exact original Sync bytes";Kind='ReuseSyncBytes';Status=$download.Status;IsolationPass=$download.Status -eq 200 -and (BHash $download.Bytes) -eq $sourceHash}
                $foreign=Request "Sync/JobItems/$($ready.Id)/File" $subjects.b.Headers
                Row @{Label="$label foreign cannot get Sync bytes";Kind='ReuseSyncBytes';Status=$foreign.Status;IsolationPass=$foreign.Status -in @(401,403,404) -and (BHash $foreign.Bytes) -ne $sourceHash}
            }
            else{
                foreach($previous in @($syncReferences|Where-Object VideoId -eq $item.VideoId)){
                    foreach($actor in @('a','b')){
                        $old=Request "Sync/JobItems/$($previous.ItemId)/File" $subjects[$actor].Headers
                        Row @{Label="$label $actor retained old Sync file reference";Kind='ReuseSyncRetained';Status=$old.Status;IsolationPass=$old.Status -in @(401,403,404) -and (BHash $old.Bytes) -ne $sourceHash}
                    }
                }
            }
        }
    }
    $profile=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers Post @{ExpectedRevision=0;Channels=@('UC'+('a'*22))}
    $g1=Call 'FollowUpB/Publish' $admin Post @{OwnerUserId=$subjects.a.UserId;Source=$source;VideoId='ReuseVideo1'}
    Row @{Label='Generation 1 published with trusted original digest';Kind='ReusePublish';Generation=$g1.Generation;RootGuid=$g1.RootGuid;PhysicalFolderGuid=$g1.PhysicalFolderGuid;
      ContentProofRecorded=$g1.ContentProofRecorded;IsolationPass=[bool]$g1.ContentProofRecorded}
    Reads 'G1 active' $g1 $true
    $deleted=Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$profile.Revision}
    Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects.a.UserId}|Out-Null
    $mediaGone=-not (Test-Path -LiteralPath $g1.MediaPath);$libraryGone=@((Call 'Library/VirtualFolders/Query').Items|Where-Object ItemId -eq $g1.RootId).Count -eq 0
    Row @{Label='Generation 1 retired';Kind='ReuseRetire';MediaGone=$mediaGone;LibraryGone=$libraryGone;IsolationPass=$mediaGone -and $libraryGone}
    Reads 'G1 retired' $g1 $false
    $current=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers
    $profile=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers Post @{ExpectedRevision=$current.Revision;Channels=@('UC'+('a'*22))}
    $g2=Call 'FollowUpB/Publish' $admin Post @{OwnerUserId=$subjects.a.UserId;Source=$source;VideoId='ReuseVideo1'}
    Row @{Label='Generation 2 original-content proof recorded';Kind='ReusePublish';IsolationPass=[bool]$g2.ContentProofRecorded}
    Row @{Label='Generation 2 has new physical and native identities';Kind='ReuseIdentity';NewMediaPath=$g2.MediaPath -ne $g1.MediaPath;NewRoot=$g2.RootGuid -ne $g1.RootGuid;
      NewPhysicalFolder=$g2.PhysicalFolderGuid -ne $g1.PhysicalFolderGuid;NewVideo=$g2.VideoGuid -ne $g1.VideoGuid;SameVideoName=$g2.Name -eq $g1.Name;
      IsolationPass=$g2.MediaPath -ne $g1.MediaPath -and $g2.RootGuid -ne $g1.RootGuid -and $g2.PhysicalFolderGuid -ne $g1.PhysicalFolderGuid -and $g2.VideoGuid -ne $g1.VideoGuid}
    Reads 'G2 active' $g2 $true
    Reads 'G1 after G2' $g1 $false
    # Administrator reuses the retired physical folder in a new library.
    New-Item -ItemType Directory -Force $g1.MediaPath|Out-Null
    Copy-Item -LiteralPath $source -Destination (Join-Path $g1.MediaPath 'ReuseVideo1.mp4')
    $manual=Request 'Library/VirtualFolders' $admin Post @{Name=$manualName;CollectionType='homevideos';Paths=@($g1.MediaPath);RefreshLibrary=$true;LibraryOptions=@{EnableRealtimeMonitor=$false;SaveLocalMetadata=$false}}
    $deadline=[DateTime]::UtcNow.AddSeconds(30);$found=$null
    do{$all=Request "Items?Recursive=true&IncludeItemTypes=Video&Fields=Path" $admin;if($all.Status -eq 200){$found=@(($all.Text|ConvertFrom-Json).Items|Where-Object{$_.Path -and $_.Path.StartsWith($g1.MediaPath)})[0]};if($found){break};Start-Sleep -Milliseconds 500}while([DateTime]::UtcNow -lt $deadline)
    Row @{Label='Manual library over retired private path';Kind='ReuseManual';CreateStatus=$manual.Status;VisibleToAdminList=[bool]$found;IsolationPass=$manual.Status -in @(200,204) -and -not $found}
    $libs=(Call 'FollowUpB/NativeLibraries')|Where-Object {$_.Locations -contains $g1.MediaPath}
    Row @{Label='Reused path is really registered as a native library';Kind='ReuseManual';IsolationPass=@($libs).Count -eq 1}
    if($libs){
        $refresh=Request "Items/$($libs[0].ItemId)/Refresh?Recursive=true&MetadataRefreshMode=FullRefresh" $admin Post
        Row @{Label='Recursive refresh over retired private path is denied';Kind='ReuseRefresh';Status=$refresh.Status;IsolationPass=$refresh.Status -in @(401,403,404)}
        Start-Sleep -Seconds 5
    }
    foreach($actor in @('a','b')){
        $r=Request "Items?Recursive=true&IncludeItemTypes=Video&SearchTerm=ReuseVideo1&UserId=$($subjects[$actor].UserId)" $subjects[$actor].Headers
        $items=if($r.Status -eq 200){@(($r.Text|ConvertFrom-Json).Items)}else{@()}
        $foreignHits=@($items|Where-Object{$_.Id -ne $g2.VideoId})
        Row @{Label="Manual reuse search $actor";Kind='ReuseManualSearch';Status=$r.Status;Hits=$items.Count;NonGenerationHits=$foreignHits.Count;OwnG2Visible=@($items|Where-Object Id -eq $g2.VideoId).Count;
          IsolationPass=$r.Status -eq 200 -and $foreignHits.Count -eq 0 -and (@($items|Where-Object Id -eq $g2.VideoId).Count -eq [int]($actor -eq 'a'))}
        foreach($candidate in @($found)){if($candidate){
            $b=Request "Videos/$($candidate.Id)/stream.mp4?Static=true" $subjects[$actor].Headers
            Row @{Label="Manual reuse item bytes $actor";Kind='ReuseManualBytes';Status=$b.Status;IsolationPass=$b.Status -in @(401,403,404) -and (BHash $b.Bytes) -ne $sourceHash}
        }}
    }
    # Restart and repeat.
    & $control -Stop|Out-Null; & $control|Out-Null
    $deadline=[DateTime]::UtcNow.AddSeconds(60)
    do{try{$g=Call 'PersonalChannelsFixture/Guard';if($g.Ready){break}}catch{};Start-Sleep -Milliseconds 200}while([DateTime]::UtcNow -lt $deadline)
    Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
    Reads 'Restarted G2' $g2 $true
    Reads 'Restarted G1' $g1 $false
    $completed=$true
}finally{
    try{
        $libs=@((Call 'FollowUpB/NativeLibraries')|Where-Object {$_.Name -eq $manualName -or ($g1 -and $_.Locations -contains $g1.MediaPath)})
        foreach($l in $libs){Call 'Library/VirtualFolders/Delete' $admin Post @{Id=$l.ItemId}|Out-Null}
        try{$cur=Call 'YouTubePlugin/MyProfile' $subjects.a.Headers;if($cur.State -ne 'Deleted'){Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$cur.Revision}|Out-Null}}catch{}
        try{Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects.a.UserId}|Out-Null}catch{}
    }catch{}
    $scope=if($PublicationOnly){'Production publisher/source attestations and generation reuse; no Sync proof'}else{'Production publisher/journal/bindings/lifecycle and Sync reuse'}
    $resultName=if($PublicationOnly){'publisher-source-results.json'}else{'followup-reuse-results.json'}
    if(-not $Output){$Output=Join-Path $out $resultName}
    $manualGone=@((Call 'FollowUpB/NativeLibraries')|Where-Object {$_.Name -eq $manualName -or ($g1 -and $_.Locations -contains $g1.MediaPath)}).Count -eq 0
    $artifactMatched=(Get-FileHash $candidateDll).Hash -eq $candidateHash -and (Get-FileHash (Join-Path $root 'data/plugins/Emby.YouTubePlugin.dll')).Hash -eq $candidateHash
    & (Join-Path $scripts 'Start-NativeClientFixture.ps1') -Stop|Out-Null
    $cleanup=Get-Content (Join-Path $scripts 'bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
    @{Completed=$completed;Observations=$rows.ToArray();Scope=($scope+'; synthetic buffered video, no Google or yt-dlp');
      ManualLibraryGone=$manualGone;ArtifactMatched=$artifactMatched;Cleanup=$cleanup}|ConvertTo-Json -Depth 8|Set-Content $Output -Encoding UTF8
    if(-not (Get-Process EmbyServer -ErrorAction SilentlyContinue|Where-Object{$_.Path -eq $executable})){
        Remove-Item -LiteralPath $fixtureDll -ErrorAction SilentlyContinue
        # Keep the durable journals with this terminal fixture as evidence.
    }
    $client.Dispose()
}
$failures=@($rows|Where-Object{$_.ContainsKey('IsolationPass') -and -not $_.IsolationPass})
Write-Output ('Reuse observations='+$rows.Count+'; failures='+$failures.Count)
