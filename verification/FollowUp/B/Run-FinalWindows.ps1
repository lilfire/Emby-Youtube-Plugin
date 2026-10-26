param([string]$Prefix='final2',[string]$StartAt='')
$ErrorActionPreference='Stop'
if($Prefix -notmatch '\A[a-z][a-z0-9-]{2,24}\z'){throw 'Safe unique fixture prefix required'}
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$env:PERSONAL_YOUTUBE_TEST_PORT='18170'
$env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT='0x18000000'
$env:DOTNET_gcServer='0';$env:DOTNET_GCConserveMemory='9';$env:UseSharedCompilation='false'
$cases=@(
    @{Key='live-transcode';Script='Run-LiveCore.ps1';Args=@{Transcoding=$true};Recorder='Record-LiveEvidence.py'},
    @{Key='live-restart';Script='Run-LiveCore.ps1';Args=@{Restart=$true};Recorder='Record-LiveEvidence.py'},
    @{Key='live-revocation';Script='Run-LiveCore.ps1';Args=@{Revocation=$true};Recorder='Record-LiveEvidence.py'},
    @{Key='live-encoder';Script='Run-LiveCore.ps1';Args=@{EncodingRevoke=$true};Recorder='Record-LiveEvidence.py'},
    @{Key='live-contract';Script='Run-LiveCore.ps1';Args=@{ContractLoss=$true};Recorder='Record-LiveEvidence.py'},
    @{Key='sessions';Script='Run-EventsCore.ps1';Args=@{Sessions=$true;WebSocket=$true;Revoke=$true;Formats=$true;WriterRaces=$true;Forwarders=$true};Recorder='Record-EventsEvidence.py';Component=$true},
    @{Key='ready';Script='Run-EventsCore.ps1';Args=@{Jobs=$true;WebSocket=$true;Ready=$true;Sessions=$true;Formats=$true;Forwarders=$true};Recorder='Record-EventsEvidence.py';Component=$true},
    @{Key='credentials';Script='Run-EventsCore.ps1';Args=@{WebSocket=$true;Sessions=$true;Credentials=$true;Formats=$true;Forwarders=$true};Recorder='Record-EventsEvidence.py';Component=$true},
    @{Key='global';Script='Run-GlobalCore.ps1';Args=@{};Recorder='Record-GlobalEvidence.py'},
    @{Key='push';Script='Run-PushTransports.ps1';Args=@{};Recorder='Record-PushEvidence.py';Component=$true},
    @{Key='providers';Script='Run-ProviderBoundaries.ps1';Args=@{};Recorder='Record-ProviderEvidence.py'},
    @{Key='reuse';Script='Run-Reuse.ps1';Args=@{};Recorder='Record-ReuseEvidence.py'},
    @{Key='client';Script='Run-DownloadClient.ps1';Args=@{};Recorder='Record-ClientEvidence.py'},
    @{Key='storage';Script='Run-SyncCore.ps1';Args=@{Extended=$true;CacheAliases=$true;AlternateOwnerProfile=$true;StoreFailure=$true};Recorder='Record-SyncEvidence.py'}
)
if($StartAt){
    $index=-1
    for($i=0;$i -lt $cases.Count;$i++){if($cases[$i].Key -eq $StartAt){$index=$i;break}}
    if($index -lt 0){throw 'Unknown final Windows case'}
    $cases=$cases[$index..($cases.Count-1)]
}
Push-Location $repo
try{
    foreach($case in $cases){
        $destination="D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019/native-$Prefix-$($case.Key)"
        $native=Join-Path $PSScriptRoot "bin/$Prefix-$($case.Key).json"
        $evidence=Join-Path $PSScriptRoot "$($Prefix.ToUpperInvariant())-$($case.Key.ToUpperInvariant())-EVIDENCE.json"
        if((Test-Path -LiteralPath $destination) -or (Test-Path -LiteralPath $native) -or (Test-Path -LiteralPath $evidence)){throw 'Do not overwrite a previous final run'}
        Write-Output "Starting final native Windows case: $($case.Key)"
        & python (Join-Path $PSScriptRoot 'Prepare-Isolated.py') --baseline verification/WatchState/bin/emby-isolated --destination $destination --disable-hardware-detection
        if($LASTEXITCODE -ne 0){throw 'Final fixture preparation failed'}
        $env:PERSONAL_YOUTUBE_TEST_ROOT=[IO.Path]::GetFullPath($destination)
        $parameters=$case.Args.Clone();$parameters.Output=$native
        & (Join-Path $PSScriptRoot $case.Script) @parameters
        $result=Get-Content -LiteralPath $native -Raw|ConvertFrom-Json
        if(-not $result.Completed){throw 'A final native control failed'}
        $recordArgs=@((Join-Path $PSScriptRoot $case.Recorder),'--native',$native,'--fixture',$destination,'--output',$evidence)
        if($case.Component){$recordArgs+=@('--component',(Join-Path $PSScriptRoot 'bin/outbound-component-003.json'))}
        & python @recordArgs
        if($LASTEXITCODE -ne 0){throw 'Final native evidence verification failed'}
        Write-Output "Verified final native Windows case: $($case.Key)"
    }
}finally{Pop-Location}
