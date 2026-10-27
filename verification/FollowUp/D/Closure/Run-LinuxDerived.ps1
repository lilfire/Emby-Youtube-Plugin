param([Parameter(Mandatory=$true)][ValidatePattern('\A[a-z0-9-]{3,20}\z')][string]$Suffix,
    [ValidateSet('dynamic','universal','adaptive','legacy')][string[]]$Transport=@(),[switch]$RevokeOnly,
    [ValidateSet('emby/embyserver:4.10.1.0','codex-emby-d-verified:4.10.1.0')][string]$Image='emby/embyserver:4.10.1.0')
$ErrorActionPreference='Stop'
$destination=Join-Path 'D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019' "d-closure-linux-derived-20261027-$Suffix"
$container="codex-emby-d-derived-$Suffix"
$output=Join-Path $destination 'derived-backpressure.json'
& python (Join-Path $PSScriptRoot 'Prepare-Linux.py') --baseline C:/git/Emby-Youtube-Plugin/verification/WatchState/bin/emby-isolated --destination $destination --image $Image
if($LASTEXITCODE -ne 0){throw 'D Linux preparation failed'}
New-Item -ItemType Directory -Path (Join-Path $destination 'd-assets')|Out-Null
$assets='D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019/d-derived-assets-20261027-02'
foreach($name in @('asset.json','PrivateNativeVideo_noise_client.mp4')){Copy-Item -LiteralPath (Join-Path $assets $name) -Destination (Join-Path $destination 'd-assets')}
$mount="type=bind,source=$([IO.Path]::GetFullPath($destination)),target=/config"
& python (Join-Path $PSScriptRoot 'docker_control.py') run -d --name $container --cap-drop ALL --security-opt no-new-privileges --cpus 2 --memory 2048m -e DOTNET_GCHeapHardLimit=0x18000000 -e DOTNET_GCConserveMemory=9 -p 127.0.0.1:18182:18180 --mount $mount --tmpfs /config/data/youtube-personal:rw,nosuid,size=768m --entrypoint /system/EmbyServer $Image -programdata /config -ffdetect /bin/ffdetect -ffmpeg /bin/ffmpeg -ffprobe /bin/ffprobe -noautorunwebapp -nosplash -service
if($LASTEXITCODE -ne 0){throw 'D owned Linux container failed to start'}
try{
    & python (Join-Path $PSScriptRoot 'Linux-Clients.py') --fixture $destination --container $container
    if($LASTEXITCODE -ne 0){throw 'Linux native clients failed to start'}
    $probeArgs=@('--fixture',$destination,'--asset',(Join-Path $destination 'd-assets/PrivateNativeVideo_noise_client.mp4'),'--container',$container)
    foreach($value in $Transport){$probeArgs+=@('--transport',$value)}
    if($RevokeOnly){$probeArgs+='--revoke-only'}
    & python (Join-Path $PSScriptRoot 'Probe-DerivedBackpressure.py') @probeArgs
    if($LASTEXITCODE -ne 0){throw 'Linux native derived backpressure probe failed'}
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
