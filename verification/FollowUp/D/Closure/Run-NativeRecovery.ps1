param([Parameter(Mandatory=$true)][ValidatePattern('\A[a-z0-9-]{3,20}\z')][string]$Suffix,
    [ValidateSet('Windows','Linux')][string]$Platform='Windows',[switch]$ExtendedIO)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Locations.ps1')
if($Platform -eq 'Windows'){
    & (Join-Path $PSScriptRoot 'Run-NativeRaces.ps1') -Suffix $Suffix -Platform Windows -RestartChecks -ExtendedIO:$ExtendedIO
    exit $LASTEXITCODE
}
$destination=Join-Path 'D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019' ('d-closure-linux-derived-20261027-'+$Suffix)
$container='codex-emby-d-source-'+$Suffix
$volume='codex-emby-d-private-'+$Suffix
$native=Join-Path $destination 'native-races.json'
& python (Join-Path $PSScriptRoot 'Prepare-Linux.py') --baseline $DSharedBaseline --destination $destination --image codex-emby-d-verified:4.10.1.0
if($LASTEXITCODE -ne 0){throw 'Native recovery preparation failed'}
& python -c 'import subprocess,sys; r=subprocess.run(sys.argv[1:],capture_output=True,timeout=20); sys.exit(0 if r.returncode and b''no such volume'' in r.stderr.lower() else 4)' python (Join-Path $PSScriptRoot 'docker_control.py') volume inspect $volume
if($LASTEXITCODE -ne 0){throw 'A new private test volume was not confirmed absent'}
& python (Join-Path $PSScriptRoot 'docker_control.py') volume create --label codex-task=emby-d-recovery $volume|Out-Null
if($LASTEXITCODE -ne 0){throw 'Native recovery volume creation failed'}
$mount="type=bind,source=$([IO.Path]::GetFullPath($destination)),target=/config"
$privateMount="type=volume,source=$volume,target=/config/data/youtube-personal"
& python (Join-Path $PSScriptRoot 'docker_control.py') run -d --name $container --cap-drop ALL --security-opt no-new-privileges --cpus 2 --memory 2048m -e DOTNET_GCHeapHardLimit=0x18000000 -e DOTNET_GCConserveMemory=9 -p 127.0.0.1:18182:18180 --mount $mount --mount $privateMount --entrypoint /system/EmbyServer codex-emby-d-verified:4.10.1.0 -programdata /config -ffdetect /bin/ffdetect -ffmpeg /bin/ffmpeg -ffprobe /bin/ffprobe -noautorunwebapp -nosplash -service
if($LASTEXITCODE -ne 0){throw 'Native recovery Linux server failed; preserve private volume'}
$clients=Join-Path $PSScriptRoot 'Linux-Clients.py'
try{
    & python $clients --fixture $destination --container $container --private-volume $volume
    if($LASTEXITCODE -ne 0){throw 'Native recovery clients failed'}
    $probeArgs=@((Join-Path $PSScriptRoot 'Probe-NativeRaces.py'),'--fixture',$destination,'--platform','Linux',
        '--container',$container,'--restart-checks','--private-volume',$volume)
    if($ExtendedIO){$probeArgs+='--extended-io'}
    & python @probeArgs
    if($LASTEXITCODE -ne 0){throw 'Native recovery probe failed'}
}finally{
    & python $clients --fixture $destination --container $container --private-volume $volume --stop
    if($LASTEXITCODE -ne 0){throw 'Native recovery terminal export failed; preserve volume'}
    if(Test-Path $native){
        $result=Get-Content $native -Raw|ConvertFrom-Json
        $result|Add-Member -NotePropertyName NativeCleanup -NotePropertyValue (Get-Content (Join-Path $destination 'client-cleanup.json') -Raw|ConvertFrom-Json)
        $result|ConvertTo-Json -Depth 20|Set-Content $native -Encoding UTF8
    }
}
# Preserve the stopped owned container and its named volume until terminal
# state/exports have been independently verified. Never prune shared storage.
