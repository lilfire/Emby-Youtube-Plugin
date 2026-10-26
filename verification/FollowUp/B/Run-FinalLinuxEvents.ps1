param([Parameter(Mandatory=$true)][string]$Suffix)
$ErrorActionPreference='Stop'
if($Suffix -notmatch '\A[a-z0-9-]{3,18}\z'){throw 'Safe unique fixture suffix required'}
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$previousRoot=$env:PERSONAL_YOUTUBE_TEST_ROOT;$previousPort=$env:PERSONAL_YOUTUBE_TEST_PORT
$cases=@(
    @{Key='sessions';Script='Run-EventsCore.ps1';Args=@{Sessions=$true;WebSocket=$true;Revoke=$true;Formats=$true;WriterRaces=$true;Forwarders=$true}},
    @{Key='ready';Script='Run-EventsCore.ps1';Args=@{Jobs=$true;WebSocket=$true;Ready=$true;Sessions=$true;Formats=$true;Forwarders=$true}},
    @{Key='credentials';Script='Run-EventsCore.ps1';Args=@{WebSocket=$true;Sessions=$true;Credentials=$true;Formats=$true;Forwarders=$true}},
    @{Key='push';Script='Run-PushTransports.ps1';Args=@{}}
)
Push-Location $repo
try{
    foreach($case in $cases){
        $key=$case.Key
        $destination="D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019/native-linux-final-$Suffix-$key"
        $container="codex-emby-b-linux-final-$Suffix-$key"
        $native=Join-Path $PSScriptRoot "bin/LINUX-$Suffix-$key.json"
        $evidence=Join-Path $PSScriptRoot "LINUX-$Suffix-$key-EVIDENCE.json"
        if((Test-Path $destination) -or (Test-Path $native) -or (Test-Path $evidence)){throw 'Preserve previous evidence'}
        & python (Join-Path $PSScriptRoot 'Prepare-Linux.py') --baseline verification/WatchState/bin/emby-isolated --destination $destination
        if($LASTEXITCODE -ne 0){throw 'Linux fixture preparation failed'}
        $mount="type=bind,source=$([IO.Path]::GetFullPath($destination)),target=/config"
        & docker run -d --name $container --cap-drop ALL --security-opt no-new-privileges --cpus 2 --memory 1024m -e DOTNET_GCHeapHardLimit=0x18000000 -e DOTNET_GCConserveMemory=9 -p 127.0.0.1:18172:18170 --mount $mount --entrypoint /system/EmbyServer emby/embyserver:4.10.1.0 -programdata /config -ffdetect /bin/ffdetect -ffmpeg /bin/ffmpeg -ffprobe /bin/ffprobe -noautorunwebapp -nosplash -service
        if($LASTEXITCODE -ne 0){throw 'Owned Linux container failed to start'}
        $env:PERSONAL_YOUTUBE_TEST_ROOT=$destination;$env:PERSONAL_YOUTUBE_TEST_PORT='18172'
        $arguments=$case.Args
        & (Join-Path $PSScriptRoot $case.Script) -Output $native -LinuxContainer $container @arguments
        & python (Join-Path $PSScriptRoot 'Record-LinuxEventsEvidence.py') --fixture $destination --container $container --native $native --output $evidence
        if($LASTEXITCODE -ne 0){throw 'Linux event evidence failed verification'}
    }
}finally{
    $env:PERSONAL_YOUTUBE_TEST_ROOT=$previousRoot;$env:PERSONAL_YOUTUBE_TEST_PORT=$previousPort
    Pop-Location
}
