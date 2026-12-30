param([Parameter(Mandatory=$true)][string]$Suffix,[int]$LoadSeconds=300)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Locations.ps1')
if($Suffix -notmatch '\A[a-z0-9-]{3,20}\z' -or $LoadSeconds -lt 0 -or $LoadSeconds -gt 600){throw 'Owned suffix and bounded duration required'}
$destination=Join-Path $PSScriptRoot "bin/linux-source-$Suffix"
$container="codex-emby-d-source-$Suffix"
$output=Join-Path $destination 'backpressure.json'
& python (Join-Path $PSScriptRoot 'Prepare-Linux.py') --baseline $DSharedBaseline --destination $destination --image codex-emby-d-verified:4.10.1.0
if($LASTEXITCODE -ne 0){throw 'D Linux preparation failed'}
$mount="type=bind,source=$([IO.Path]::GetFullPath($destination)),target=/config"
& python (Join-Path $PSScriptRoot 'docker_control.py') run -d --name $container --cap-drop ALL --security-opt no-new-privileges --cpus 2 --memory 1280m -e DOTNET_GCHeapHardLimit=0x18000000 -e DOTNET_GCConserveMemory=9 -p 127.0.0.1:18182:18180 --mount $mount --tmpfs /config/data/youtube-personal:rw,nosuid,size=256m --entrypoint /system/EmbyServer codex-emby-d-verified:4.10.1.0 -programdata /config -ffdetect /bin/ffdetect -ffmpeg /bin/ffmpeg -ffprobe /bin/ffprobe -noautorunwebapp -nosplash -service
if($LASTEXITCODE -ne 0){throw 'D owned Linux container failed to start'}
try{
    & python (Join-Path $PSScriptRoot 'Linux-Clients.py') --fixture $destination --container $container
    if($LASTEXITCODE -ne 0){throw 'Linux native clients failed to start'}
    & python (Join-Path $PSScriptRoot 'Probe-Backpressure.py') --fixture $destination --container $container --load-seconds $LoadSeconds
    if($LASTEXITCODE -ne 0){throw 'Linux native backpressure probe failed'}
}finally{
    & python (Join-Path $PSScriptRoot 'Linux-Clients.py') --fixture $destination --container $container --stop
    if($LASTEXITCODE -ne 0){throw 'D native Linux teardown or private-state export failed'}
    if(Test-Path $output){
        $result=Get-Content $output -Raw|ConvertFrom-Json
        $cleanup=Get-Content (Join-Path $destination 'client-cleanup.json') -Raw|ConvertFrom-Json
        $result|Add-Member -NotePropertyName NativeCleanup -NotePropertyValue $cleanup
        $result|ConvertTo-Json -Depth 20|Set-Content $output -Encoding UTF8
    }
}
