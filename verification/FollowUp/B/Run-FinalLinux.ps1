param([Parameter(Mandatory=$true)][string]$Suffix)
$ErrorActionPreference='Stop'
if($Suffix -notmatch '\A[a-z0-9-]{3,24}\z'){throw 'Safe unique fixture suffix required'}
$engine=& docker info --format '{{.OSType}}' 2>$null
if($LASTEXITCODE -ne 0 -or $engine -ne 'linux'){throw 'A working local Linux Docker engine is required'}
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$destination="D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019/native-linux-final-$Suffix"
$container="codex-emby-b-linux-final-$Suffix"
$native=Join-Path $PSScriptRoot "bin/LINUX-FINAL-$Suffix.json"
$evidence=Join-Path $PSScriptRoot "LINUX-FINAL-$Suffix-EVIDENCE.json"
if((Test-Path -LiteralPath $destination) -or (Test-Path -LiteralPath $native) -or (Test-Path -LiteralPath $evidence)){throw 'Preserve prior Linux evidence'}
Push-Location $repo
try{
    & python (Join-Path $PSScriptRoot 'Prepare-Linux.py') --baseline verification/WatchState/bin/emby-isolated --destination $destination
    if($LASTEXITCODE -ne 0){throw 'Linux fixture preparation failed'}
    $mount="type=bind,source=$([IO.Path]::GetFullPath($destination)),target=/config"
    & docker run -d --name $container --cap-drop ALL --security-opt no-new-privileges --cpus 2 --memory 1024m -e DOTNET_GCHeapHardLimit=0x18000000 -e DOTNET_GCConserveMemory=9 -p 127.0.0.1:18172:18170 --mount $mount --entrypoint /system/EmbyServer emby/embyserver:4.10.1.0 -programdata /config -ffdetect /bin/ffdetect -ffmpeg /bin/ffmpeg -ffprobe /bin/ffprobe -noautorunwebapp -nosplash -service
    if($LASTEXITCODE -ne 0){throw 'Owned Linux container did not start'}
    & python (Join-Path $PSScriptRoot 'Run-LinuxLive.py') --fixture $destination --container $container --output $native
    if($LASTEXITCODE -ne 0){throw 'Native Linux live validation failed; preserve its fixture'}
    & python (Join-Path $PSScriptRoot 'Record-LinuxLiveEvidence.py') --fixture $destination --native $native --output $evidence
    if($LASTEXITCODE -ne 0){throw 'Native Linux evidence verification failed'}
}finally{Pop-Location}
