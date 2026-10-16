# Physical cache purge by the production lifecycle after A's profile deletion
# (dot-sourced at the 'Restarted' phase). The production worker runs cleanup.
$store=Join-Path $root 'data/data/youtube-personal/asset-attestations.json'
function CNorm($g){([string]$g).Replace('-','').ToLowerInvariant()}
function CEntries($owner){@(((Get-Content -LiteralPath $store -Raw|ConvertFrom-Json).Entries)|Where-Object {(CNorm $_.Owner) -eq (CNorm $subjects[$owner].UserId)})}
$aBefore=CEntries 'a';$bBefore=CEntries 'b'
$aFiles=@($aBefore|Where-Object {Test-Path -LiteralPath $_.Path})
$bFiles=@($bBefore|Where-Object {Test-Path -LiteralPath $_.Path})
CRow 'C attested A cache files remain after deletion and restart until lifecycle cleanup' ($aBefore.Count -gt 0 -and $aFiles.Count -gt 0) @{AEntries=$aBefore.Count;AFiles=$aFiles.Count;BEntries=$bBefore.Count}
$started=Call 'PersonalChannelsFixture/PersonalJobs' $admin Post @{}
try{
    $deadline=[DateTime]::UtcNow.AddSeconds(60)
    do{$job=Call 'YouTubePlugin/MyJob' $subjects.a.Headers;if($job.State -in @('Deleted','Failed')){break};Start-Sleep -Milliseconds 250}while([DateTime]::UtcNow -lt $deadline)
    $aAfter=CEntries 'a';$bAfter=CEntries 'b'
    $aLeft=@($aFiles|Where-Object {Test-Path -LiteralPath $_.Path})
    $bLeft=@($bFiles|Where-Object {(Test-Path -LiteralPath $_.Path) -and (Get-FileHash -LiteralPath $_.Path).Hash -eq $_.Sha256})
    CRow 'C production cleanup purges every attested A cache file' ($started.Started -and $job.State -eq 'Deleted' -and $aAfter.Count -eq 0 -and $aLeft.Count -eq 0) @{Job=$job.State;AEntriesAfter=$aAfter.Count;AFilesLeft=$aLeft.Count;APurged=$aFiles.Count}
    CRow 'C cleanup keeps B attested cache files intact' ($bAfter.Count -eq $bBefore.Count -and $bLeft.Count -eq $bFiles.Count) @{BEntries=$bAfter.Count;BFilesIntact=$bLeft.Count}
}catch{$rows.Add(@{Label='C purge probe error';Message=$_.Exception.Message;Line=$_.InvocationInfo.ScriptLineNumber;IsolationPass=$false});throw}
finally{
    Call 'PersonalChannelsFixture/PersonalJobs' $admin Delete|Out-Null
    # The worker's status files are this probe's artifact.
    $jobs=Join-Path $root 'data/data/youtube-personal/jobs'
    if(Test-Path -LiteralPath $jobs){Get-ChildItem -LiteralPath $jobs -File -Filter '*.json'|Remove-Item;Remove-Item -LiteralPath $jobs}
}
Asset 'C B own image after A purge' 'b' 'b' 'image' $true
Asset 'C B own subtitle after A purge' 'b' 'b' 'subtitle' $true
