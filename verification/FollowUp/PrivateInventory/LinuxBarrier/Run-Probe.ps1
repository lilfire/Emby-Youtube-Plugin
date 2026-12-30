param([string]$Image='sha256:997e8c1ea1fde7d303eb455143e7be77dc4f20cb06acb11ffdcbcfaa87186ec2')
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$name='emby-youtube-linux-source-barrier'
if($name -in @(docker container ls -a --format '{{.Names}}')){throw 'Isolated probe container already exists'}
$bin=Join-Path $PSScriptRoot 'bin'
if(-not (Test-Path (Join-Path $bin 'baseline.dll'))){throw 'Preserve the released baseline DLL before building the candidate'}
Copy-Item (Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll') (Join-Path $bin 'candidate.dll')
$created=$false
try{
    $script='set -eu; ulimit -c 0; mkdir -p /lib64 /tmp/barrier; if test ! -e /lib64/ld-linux-x86-64.so.2; then ln -s /lib/ld-linux-x86-64.so.2 /lib64/ld-linux-x86-64.so.2; fi; cp /audit/linux/* /tmp/barrier/; chmod +x /tmp/barrier/RuntimeProbe; /tmp/barrier/RuntimeProbe /system /audit/baseline.dll /tmp/baseline.json baseline; /tmp/barrier/RuntimeProbe /system /audit/candidate.dll /tmp/unsupported.json unsupported; /tmp/barrier/RuntimeProbe /system /audit/candidate.dll /tmp/candidate.json'
    & docker create --name $name --label purpose=emby-youtube-linux-source-barrier --network none --memory 512m --cpus 2 --entrypoint /bin/sh --mount "type=bind,source=$bin,target=/audit,readonly" $Image -c $script | Out-Null
    if($LASTEXITCODE){throw 'Container creation failed'}
    $created=$true
    & docker start --attach $name
    if($LASTEXITCODE){throw 'Runtime probe failed'}
    foreach($mode in @('baseline','unsupported','candidate')){
        & docker cp "${name}:/tmp/$mode.json" (Join-Path $PSScriptRoot ($mode.ToUpper()+'-RUNTIME.json'))
        if($LASTEXITCODE){throw 'Evidence copy failed'}
        $e=Get-Content (Join-Path $PSScriptRoot ($mode.ToUpper()+'-RUNTIME.json')) -Raw|ConvertFrom-Json
        if(-not $e.Completed -or @($e.Observations|Where-Object {-not $_.Pass}).Count){throw 'Incomplete runtime evidence'}
    }
}finally{
    if($created){
        $identity=(docker inspect $name|ConvertFrom-Json)[0]
        if($identity.Config.Labels.purpose -ne 'emby-youtube-linux-source-barrier'){throw 'Unexpected container identity'}
        docker rm --force $name | Out-Null
        if($LASTEXITCODE){throw 'Container cleanup failed'}
    }
}
if($name -in @(docker container ls -a --format '{{.Names}}')){throw 'Container cleanup readback failed'}
Write-Output 'Isolated Linux runtime probe complete; container removal verified.'
