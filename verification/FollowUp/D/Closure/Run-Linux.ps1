param([Parameter(Mandatory=$true)][string]$Suffix,[switch]$DescribeResults,[switch]$HlsChain,[switch]$OtherHls,[switch]$MetadataTransports,[switch]$RangeMatrix,
    [ValidateSet('clients','routes','providers','providerio')][string]$Matrix,
    [ValidateSet('emby/embyserver:4.10.1.0','codex-emby-d-verified:4.10.1.0','emby/embyserver@sha256:3aafff933d3f28d23ed0bc201022abe71c0aa80deb17177566c726b9bbc686c6')][string]$Image='codex-emby-d-verified:4.10.1.0')
$ErrorActionPreference='Stop'
if($HlsChain -or $OtherHls -or $MetadataTransports){$DescribeResults=$true}
if($Suffix -notmatch '\A[a-z0-9-]{3,20}\z'){throw 'Safe unique suffix required'}
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
. (Join-Path $PSScriptRoot 'Locations.ps1')
$destination=Join-Path $DStorage "d-closure-linux-derived-20261027-$Suffix"
$container="codex-emby-d-source-$Suffix"
$output=Join-Path $destination 'transport-baseline.json'
Push-Location $repo
try{
    & python (Join-Path $PSScriptRoot 'Prepare-Linux.py') --baseline $DSharedBaseline --destination $destination --image $Image
    if($LASTEXITCODE -ne 0){throw 'D Linux preparation failed'}
    $mount="type=bind,source=$([IO.Path]::GetFullPath($destination)),target=/config"
    & python (Join-Path $PSScriptRoot 'docker_control.py') run -d --name $container --cap-drop ALL --security-opt no-new-privileges --cpus 2 --memory 2048m -e DOTNET_GCHeapHardLimit=0x18000000 -e DOTNET_GCConserveMemory=9 -p 127.0.0.1:18182:18180 --mount $mount --tmpfs /config/data/youtube-personal:rw,nosuid,size=256m --entrypoint /system/EmbyServer $Image -programdata /config -ffdetect /bin/ffdetect -ffmpeg /bin/ffmpeg -ffprobe /bin/ffprobe -noautorunwebapp -nosplash -service
    if($LASTEXITCODE -ne 0){throw 'D owned Linux container failed to start'}
    try{
        $clientArgs=@((Join-Path $PSScriptRoot 'Linux-Clients.py'),'--fixture',$destination,'--container',$container)
        if($Matrix -in 'providers','providerio'){$clientArgs+='--provider-media'}
        & python @clientArgs
        if($LASTEXITCODE -ne 0){throw 'Linux native clients failed to start'}
        $probeArguments=@((Join-Path $PSScriptRoot 'Probe-Transport.py'),'--fixture',$destination,'--container',$container,'--port','18182','--platform','Linux','--output',$output)
        if($RangeMatrix){$probeArguments+='--range-matrix'}elseif($Matrix){$probeArguments+=@('--matrix',$Matrix)}else{$probeArguments+='--source-boundaries'}
        if($DescribeResults){$probeArguments+='--describe-results'}
        if($HlsChain){$probeArguments+='--hls-chain'}
        if($OtherHls){$probeArguments+='--other-hls'}
        if($MetadataTransports){$probeArguments+='--metadata-transports'}
        & python @probeArguments
        if($LASTEXITCODE -ne 0){throw 'Linux native source probe failed'}
    }finally{
        & python (Join-Path $PSScriptRoot 'Linux-Clients.py') --fixture $destination --container $container --stop
        if($LASTEXITCODE -ne 0){throw 'D native Linux teardown or private-state export failed'}
        if(Test-Path $output){
            $result=Get-Content $output -Raw|ConvertFrom-Json
            $cleanup=Get-Content (Join-Path $destination 'client-cleanup.json') -Raw|ConvertFrom-Json
            $result|Add-Member -NotePropertyName NativeCleanup -NotePropertyValue $cleanup
            $result|ConvertTo-Json -Depth 14|Set-Content $output -Encoding UTF8
        }
    }
}finally{Pop-Location}
