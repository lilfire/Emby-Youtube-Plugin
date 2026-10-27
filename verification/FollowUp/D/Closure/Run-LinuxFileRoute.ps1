param([Parameter(Mandatory=$true)][ValidatePattern('\A[a-z0-9-]{3,20}\z')][string]$Suffix,[switch]$Loopback)
$ErrorActionPreference='Stop'
$destination=Join-Path 'D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019' "d-closure-linux-derived-20261027-$Suffix"
$container="codex-emby-d-file-$Suffix"
$image='codex-emby-d-verified:4.10.1.0'
& python (Join-Path $PSScriptRoot 'Prepare-Linux.py') --baseline C:/git/Emby-Youtube-Plugin/verification/WatchState/bin/emby-isolated --destination $destination --image $image
if($LASTEXITCODE -ne 0){throw 'D Linux raw-file preparation failed'}
$mount="type=bind,source=$([IO.Path]::GetFullPath($destination)),target=/config"
& python (Join-Path $PSScriptRoot 'docker_control.py') run -d --name $container --cap-drop ALL --security-opt no-new-privileges --cpus 2 --memory 2048m -e DOTNET_GCHeapHardLimit=0x18000000 -e DOTNET_GCConserveMemory=9 -p 127.0.0.1:18182:18180 --mount $mount --tmpfs /config/data/youtube-personal:rw,nosuid,size=768m --entrypoint /system/EmbyServer $image -programdata /config -ffdetect /bin/ffdetect -ffmpeg /bin/ffmpeg -ffprobe /bin/ffprobe -noautorunwebapp -nosplash -service
if($LASTEXITCODE -ne 0){throw 'D Linux raw-file container failed to start'}
try {
    & python (Join-Path $PSScriptRoot 'Linux-Clients.py') --fixture $destination --container $container
    if($LASTEXITCODE -ne 0){throw 'D Linux native clients failed'}
    $probeArgs=@('--fixture',$destination,'--container',$container)
    if($Loopback){$probeArgs+='--loopback'}
    & python (Join-Path $PSScriptRoot 'Probe-FileRoute.py') @probeArgs
    if($LASTEXITCODE -ne 0){throw 'D Linux raw-file probe failed'}
} finally {
    & python (Join-Path $PSScriptRoot 'Linux-Clients.py') --fixture $destination --container $container --stop
    if($LASTEXITCODE -ne 0){throw 'D Linux raw-file export or cleanup failed'}
}
