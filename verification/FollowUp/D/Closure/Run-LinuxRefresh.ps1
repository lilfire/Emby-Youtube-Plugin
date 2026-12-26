param([Parameter(Mandatory=$true)][string]$Suffix,[switch]$Derived)
$ErrorActionPreference='Stop'
if($Suffix -notmatch '\A[a-z0-9-]{3,20}\z'){throw 'Safe unique suffix required'}
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$destination=Join-Path 'D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019' "d-closure-linux-derived-20261027-$Suffix"
$container="codex-emby-d-source-$Suffix"
$output=Join-Path $destination 'refresh-runtime.json'
$tools='C:/git/Emby-Youtube-Plugin/verification/FollowUp/J/bin/tools'
$manifest=Get-Content (Join-Path $tools 'tools.json') -Raw|ConvertFrom-Json
foreach($tool in @('yt-dlp','node','ffmpeg','ffprobe')){
    if((Get-FileHash -LiteralPath (Join-Path $tools $tool)).Hash -ne $manifest.$tool.SHA256){throw 'Cached tool integrity mismatch'}
}
& python (Join-Path $PSScriptRoot 'Prepare-Linux.py') --baseline C:/git/Emby-Youtube-Plugin/verification/WatchState/bin/emby-isolated --destination $destination --image codex-emby-d-verified:4.10.1.0
if($LASTEXITCODE -ne 0){throw 'D Linux preparation failed'}
[IO.File]::WriteAllText((Join-Path $destination 'data/followup-d-refresh.fixture'),"isolated-d-refresh`n")
$toolWrappers=Join-Path $destination 'personal-tools'
New-Item -ItemType Directory -Path $toolWrappers|Out-Null
foreach($tool in @('yt-dlp','node','ffmpeg','ffprobe')){
    $wrapper='#!/bin/sh'+"`n"+'LD_LIBRARY_PATH=/lib exec /lib/ld-linux-x86-64.so.2 --library-path /lib /d-tools/'+$tool+' "$@"'+"`n"
    [IO.File]::WriteAllText((Join-Path $toolWrappers $tool),$wrapper)
}
Copy-Item -LiteralPath (Join-Path $tools 'tools.json') -Destination (Join-Path $destination 'tools.json')
$mount="type=bind,source=$([IO.Path]::GetFullPath($destination)),target=/config"
$toolMount="type=bind,source=$tools,target=/d-tools,readonly"
& python (Join-Path $PSScriptRoot 'docker_control.py') run -d --name $container --cap-drop ALL --security-opt no-new-privileges --cpus 2 --memory 2048m -e DOTNET_GCHeapHardLimit=0x18000000 -e DOTNET_GCConserveMemory=9 -p 127.0.0.1:18182:18180 --mount $mount --mount $toolMount --tmpfs /config/data/youtube-personal:rw,nosuid,size=256m --entrypoint /system/EmbyServer codex-emby-d-verified:4.10.1.0 -programdata /config -ffdetect /bin/ffdetect -ffmpeg /bin/ffmpeg -ffprobe /bin/ffprobe -noautorunwebapp -nosplash -service
if($LASTEXITCODE -ne 0){throw 'D owned Linux container failed to start'}
try{
    & python (Join-Path $PSScriptRoot 'docker_control.py') exec $container chmod 755 /config/personal-tools/yt-dlp /config/personal-tools/node /config/personal-tools/ffmpeg /config/personal-tools/ffprobe
    if($LASTEXITCODE -ne 0){throw 'Owned tool wrapper setup failed'}
    & python (Join-Path $PSScriptRoot 'Linux-Clients.py') --fixture $destination --container $container
    if($LASTEXITCODE -ne 0){throw 'Linux native clients failed to start'}
    $probeArgs=@((Join-Path $PSScriptRoot 'Probe-Refresh.py'),'--fixture',$destination,'--platform','Linux','--container',$container)
    if($Derived){$probeArgs+='--derived'}
    & python @probeArgs
    if($LASTEXITCODE -ne 0){throw 'Linux native refresh probe failed'}
}finally{
    & python (Join-Path $PSScriptRoot 'Linux-Clients.py') --fixture $destination --container $container --stop
    if($LASTEXITCODE -ne 0){throw 'D native Linux teardown or private-state export failed'}
    if(Test-Path $output){
        $result=Get-Content $output -Raw|ConvertFrom-Json
        $cleanup=Get-Content (Join-Path $destination 'client-cleanup.json') -Raw|ConvertFrom-Json
        $result|Add-Member -NotePropertyName NativeCleanup -NotePropertyValue $cleanup
        $result|ConvertTo-Json -Depth 18|Set-Content $output -Encoding UTF8
    }
}
