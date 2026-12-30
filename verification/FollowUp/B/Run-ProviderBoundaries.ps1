param([Parameter(Mandatory=$true)][string]$Output,[switch]$KeepOnFailure)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$scripts=Join-Path $repo 'verification/PersonalChannels'
. (Join-Path $scripts 'NativeReadyHelpers.ps1')
if(-not $env:PERSONAL_YOUTUBE_TEST_ROOT -or (Test-Path (Join-Path $root 'data/data/youtube-personal')) -or (Test-Path $Output)){throw 'Fresh owned fixture and unused output required'}
$candidate=Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll';$hash=(Get-FileHash $candidate).Hash
Copy-Item (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') (Join-Path $root 'data/plugins/FollowUpBFixture.dll')
$published=@{};$exports=[Collections.Generic.List[object]]::new();$cloud=$null;$failure=$null;$cleanup=$null
function Row($entry){$rows.Add($entry)|Out-Null;if(-not $entry.Pass){throw ('Provider boundary failed: '+$entry.Label)}}
function CreateJob($actor,$target,$ids){
    $created=Call 'Sync/Jobs' $subjects[$actor].Headers Post @{TargetId=$target;UserId=$subjects[$actor].UserId;ItemIds=$ids;Quality='Original';Profile='General'}
    if($created.Job){return $created.Job};return $created
}
try{
    & (Join-Path $scripts 'Start-NativeClientFixture.ps1')|Out-Null
    $fixture=Get-Content (Join-Path $scripts 'bin/native-client-state.json') -Raw|ConvertFrom-Json
    Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
    foreach($owner in @('a','b')){
        $u=@($fixture.Users|Where-Object Owner -eq $owner)[0]
        $login=Call 'Users/AuthenticateByName' @{Authorization="MediaBrowser Client=`"B providers`",Device=`"Isolated`",DeviceId=`"b-providers-$owner`",Version=`"1`""} Post @{Username=$u.Name;Pw=''}
        $subjects[$owner]=@{UserId=$u.UserId;Headers=@{'X-Emby-Token'=$login.AccessToken}}
        $policy=(Call "Users/$($u.UserId)").Policy;$policy.EnableAllFolders=$true
        foreach($permission in @('EnableMediaConversion','EnableContentDownloading','EnableSyncTranscoding')){if($policy.PSObject.Properties.Name -contains $permission){$policy.$permission=$true}}
        Call "Users/$($u.UserId)/Policy" $admin Post $policy|Out-Null
        Call 'Sessions/Capabilities/Full' $subjects[$owner].Headers Post @{Id=$login.SessionInfo.Id;SupportsSync=$true;PlayableMediaTypes=@('Video')}|Out-Null
        Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers Post @{ExpectedRevision=0;Channels=@('UC'+('a'*22))}|Out-Null
        $source=Join-Path (@($fixture.Libraries|Where-Object Owner -eq $owner)[0].Folder) "PrivateNativeVideo_${owner}_client.mp4"
        $published[$owner]=Call 'FollowUpB/Publish' $admin Post @{OwnerUserId=$u.UserId;Source=$source;VideoId=$(if($owner -eq 'a'){'ProviderAAA'}else{'ProviderBBB'})}
        Row @{Label="$owner actual publication is attested";Pass=[bool]$published[$owner].ContentProofRecorded}
    }
    $cloud=Call 'FollowUpB/CloudProvider' $admin Post @{OwnerUserId=$subjects.a.UserId}
    Row @{Label='Controlled native remote-provider interface is attached';Pass=[bool]$cloud.Attached -and [bool]$cloud.TargetId}
    $targets=Call 'Sync/Targets' $subjects.a.Headers
    foreach($target in @('originalmediafolder','originalmediafolderreplace',$cloud.TargetId)){
        Row @{Label="Actual provider target is discoverable: $target";Pass=@($targets|Where-Object Id -eq $target).Count -eq 1}
    }
    $foreignTargets=Call 'Sync/Targets' $subjects.b.Headers
    Row @{Label='Remote provider keeps its actual owner target private';Pass=@($foreignTargets|Where-Object Id -eq $cloud.TargetId).Count -eq 0}
    $publicLibrary=@($fixture.Libraries|Where-Object Owner -eq 'a')[0]
    $public=@((Call "Items?ParentId=$($publicLibrary.LibraryId)&Recursive=true&IncludeItemTypes=Video&Fields=Path&Limit=1").Items)[0]
    $publicHash=(Get-FileHash $public.Path).Hash
    $privateJob=CreateJob 'a' 'b-providers-a' @($published.a.VideoId)
    Row @{Label='Authenticated app target remains supported for private Sync';Pass=[bool]$privateJob.Id}
    foreach($target in @('originalmediafolder','originalmediafolderreplace',$cloud.TargetId)){
        foreach($actor in @('a','b')){
            $before=@(Call 'FollowUpB/SyncJobs').Count
            $r=Request 'Sync/Jobs' $subjects[$actor].Headers Post @{TargetId=$target;UserId=$subjects.a.UserId;ItemIds=@($published.a.VideoId);Quality='Original';Profile='General'}
            Row @{Label="$actor private source cannot use server exporter $target";Pass=$r.Status -in @(401,403,404) -and @(Call 'FollowUpB/SyncJobs').Count -eq $before;Status=$r.Status}
        }
        $r=Request 'Sync/Jobs' $subjects.a.Headers Post @{TargetId=$target;UserId=$subjects.a.UserId;ItemIds=@($public.Id,$published.a.VideoId);Quality='Original';Profile='General'}
        Row @{Label="Mixed public/private export is rejected atomically: $target";Pass=$r.Status -in @(401,403,404);Status=$r.Status}
    }
    foreach($target in @('originalmediafolder',$cloud.TargetId)){
        $job=CreateJob 'a' $target @($public.Id)
        Row @{Label="Actual public native job supports exporter $target";Pass=[bool]$job.Id}
        $probe=Call 'FollowUpB/ProviderProbe' $admin Post @{JobId=[long]$job.Id;TargetId=$target;Stamp=[guid]::NewGuid().ToString()}
        Row @{Label="Actual public provider writes exact bytes: $target";Pass=-not $probe.Denied -and $probe.FileExists -and $probe.SHA256 -eq $publicHash -and $probe.Path -ne $public.Path -and $probe.OriginalPreserved}
        $export=@{JobId=[long]$job.Id;TargetId=$target;Path=$probe.Path;SHA256=$probe.SHA256};$exports.Add($export)
        $before=Call 'FollowUpB/CloudProvider'
        $denied=Call 'FollowUpB/ProviderProbe' $admin Post @{JobId=[long]$privateJob.Id;TargetId=$target;Stamp=[guid]::NewGuid().ToString()}
        $after=Call 'FollowUpB/CloudProvider'
        Row @{Label="Retained private native job cannot bypass provider writer: $target";Pass=$denied.Denied -and $denied.OriginalPreserved -and $after.Sends -eq $before.Sends}
        $deniedDelete=Call 'FollowUpB/ProviderProbe' $admin Post @{JobId=[long]$privateJob.Id;TargetId=$target;Stamp=[guid]::NewGuid().ToString();Delete=$true;Path=$export.Path}
        Row @{Label="Private job cannot delete another provider output: $target";Pass=$deniedDelete.Denied -and $deniedDelete.FileExists -and $deniedDelete.SHA256 -eq $publicHash -and $deniedDelete.OriginalPreserved}
    }
    foreach($export in $exports){
        $deleted=Call 'FollowUpB/ProviderProbe' $admin Post @{JobId=$export.JobId;TargetId=$export.TargetId;Stamp=[guid]::NewGuid().ToString();Delete=$true;Path=$export.Path}
        if($export.TargetId -eq 'originalmediafolder'){
            Row @{Label='Builtin folder provider retains its exported copy and original';Pass=-not $deleted.Denied -and $deleted.FileExists -and $deleted.SHA256 -eq $publicHash -and $deleted.OriginalPreserved}
            $export.Retained=$true
        }else{
            Row @{Label="Public remote-provider cleanup removes only its new output: $($export.TargetId)";Pass=-not $deleted.Denied -and -not $deleted.FileExists -and $deleted.OriginalPreserved}
            $export.Retained=$false
        }
    }
    $cloud=Call 'FollowUpB/CloudProvider'
    Row @{Label='Actual native remote send/delete callbacks were observed';Pass=$cloud.Sends -eq 1 -and $cloud.Deletes -eq 1 -and $cloud.Files -eq 0}
    $completed=$true
}catch{$failure=$_.Exception.GetType().Name;throw}
finally{
    try{
        if($failure -and $KeepOnFailure){$cleanup=@{RetainedForDiagnosis=$true;ServerStopped=$false}}
        else{
            foreach($export in $exports){if(-not $export.Retained -and (Test-Path $export.Path)){try{Call 'FollowUpB/ProviderProbe' $admin Post @{JobId=$export.JobId;TargetId=$export.TargetId;Stamp=[guid]::NewGuid().ToString();Delete=$true;Path=$export.Path}|Out-Null}catch{}}}
            if($cloud){try{Call 'FollowUpB/CloudProvider' $admin Delete|Out-Null}catch{}}
            foreach($owner in @('a','b')){if($subjects.ContainsKey($owner)){try{$p=Call 'YouTubePlugin/MyProfile' $subjects[$owner].Headers;if($p.State -ne 'Deleted'){Call 'YouTubePlugin/MyProfile/Delete' $subjects[$owner].Headers Post @{ExpectedRevision=$p.Revision}|Out-Null};Call 'FollowUpB/Retire' $admin Post @{OwnerUserId=$subjects[$owner].UserId}|Out-Null}catch{}}}
            try{Call 'FollowUpB/Sweep' $admin Post|Out-Null}catch{}
            & (Join-Path $scripts 'Start-NativeClientFixture.ps1') -Stop|Out-Null
            $cleanup=Get-Content (Join-Path $scripts 'bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
        }
    }finally{
        $client.Dispose()
        @{Completed=$completed;ErrorType=$failure;Observations=$rows.ToArray();Cleanup=$cleanup;RemoteProvider=$cloud;Exports=$exports.ToArray();PublicSourceSHA256=$publicHash;
          ArtifactMatched=(Get-FileHash $candidate).Hash -eq $hash -and (Get-FileHash (Join-Path $root 'data/plugins/Emby.YouTubePlugin.dll')).Hash -eq $hash;
          Scope='Actual builtin folder and controlled remote-provider interfaces/writers with real native API jobs; remote receiver stores owned local bytes, no vendor-cloud claim. Private external exports are explicitly unsupported; authenticated app downloads remain supported.'}|ConvertTo-Json -Depth 10|Set-Content $Output -Encoding UTF8
    }
}
Write-Output ('Provider controls='+$rows.Count+'; completed='+$completed)
