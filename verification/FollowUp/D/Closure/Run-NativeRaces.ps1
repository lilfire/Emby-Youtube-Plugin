param([Parameter(Mandatory=$true)][ValidatePattern('\A[a-z0-9-]{3,20}\z')][string]$Suffix,
    [ValidateSet('Windows','Linux')][string]$Platform='Windows',[switch]$RestartChecks,[switch]$ExtendedIO)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Locations.ps1')
$repo=$DRepository
$linux=$Platform -eq 'Linux'
if($linux -and $RestartChecks){throw 'Persistent Linux restart checks require Run-NativeRecovery.ps1'}
$prefix=if($linux){'d-closure-linux-derived-20261027-'}else{'d-closure-verbs-20261027-'}
$destination=Join-Path 'D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019' ($prefix+$Suffix)
$native=Join-Path $destination 'native-races.json'
$probe=Join-Path $PSScriptRoot 'Probe-NativeRaces.py'
if($linux){
    $container='codex-emby-d-source-'+$Suffix
    & python (Join-Path $PSScriptRoot 'Prepare-Linux.py') --baseline $DSharedBaseline --destination $destination --image codex-emby-d-verified:4.10.1.0
    if($LASTEXITCODE -ne 0){throw 'Native race Linux preparation failed'}
    $mount="type=bind,source=$([IO.Path]::GetFullPath($destination)),target=/config"
    & python (Join-Path $PSScriptRoot 'docker_control.py') run -d --name $container --cap-drop ALL --security-opt no-new-privileges --cpus 2 --memory 2048m -e DOTNET_GCHeapHardLimit=0x18000000 -e DOTNET_GCConserveMemory=9 -p 127.0.0.1:18182:18180 --mount $mount --tmpfs /config/data/youtube-personal:rw,nosuid,size=256m --entrypoint /system/EmbyServer codex-emby-d-verified:4.10.1.0 -programdata /config -ffdetect /bin/ffdetect -ffmpeg /bin/ffmpeg -ffprobe /bin/ffprobe -noautorunwebapp -nosplash -service
    if($LASTEXITCODE -ne 0){throw 'Native race Linux server failed'}
    $start=Join-Path $PSScriptRoot 'Linux-Clients.py'
    try{
        & python $start --fixture $destination --container $container
        if($LASTEXITCODE -ne 0){throw 'Native race Linux clients failed'}
        $probeArgs=@($probe,'--fixture',$destination,'--platform','Linux','--container',$container)
        if($ExtendedIO){$probeArgs+='--extended-io'}
        & python @probeArgs
        if($LASTEXITCODE -ne 0){throw 'Native race Linux probe failed'}
    }finally{
        & python $start --fixture $destination --container $container --stop
        if($LASTEXITCODE -ne 0){throw 'Native race Linux cleanup failed'}
        if(Test-Path $native){
            $result=Get-Content $native -Raw|ConvertFrom-Json
            $result|Add-Member -NotePropertyName NativeCleanup -NotePropertyValue (Get-Content (Join-Path $destination 'client-cleanup.json') -Raw|ConvertFrom-Json)
            $result|ConvertTo-Json -Depth 20|Set-Content $native -Encoding UTF8
        }
    }
}else{
    & python (Join-Path $repo 'verification/FollowUp/B/Prepare-Isolated.py') --baseline $DSharedBaseline --destination $destination --port 18180 --disable-hardware-detection
    if($LASTEXITCODE -ne 0){throw 'Native race Windows preparation failed'}
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') -Destination (Join-Path $destination 'data/plugins/FollowUpBFixture.dll')
    $env:PERSONAL_YOUTUBE_TEST_ROOT=$destination
    $env:PERSONAL_YOUTUBE_TEST_PORT='18180'
    $env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT='0x18000000'
    $start=Join-Path $repo 'verification/PersonalChannels/Start-NativeClientFixture.ps1'
    try{
        & $start|Out-Null
        $probeArgs=@($probe,'--fixture',$destination)
        if($RestartChecks){$probeArgs+='--restart-checks'}
        if($ExtendedIO){$probeArgs+='--extended-io'}
        & python @probeArgs
        if($LASTEXITCODE -ne 0){throw 'Native race Windows probe failed'}
    }finally{
        & $start -Stop|Out-Null
        if(Test-Path $native){
            $result=Get-Content $native -Raw|ConvertFrom-Json
            $result|Add-Member -NotePropertyName NativeCleanup -NotePropertyValue (Get-Content (Join-Path $repo 'verification/PersonalChannels/bin/native-client-cleanup.json') -Raw|ConvertFrom-Json)
            $result|ConvertTo-Json -Depth 20|Set-Content $native -Encoding UTF8
        }
    }
}
