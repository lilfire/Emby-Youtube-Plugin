$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$runtime=Join-Path $repo 'verification/FollowUp/NextFive/bin/runtime'
$plugin=Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll'
foreach($entry in @(@{Image='sha256:997e8c1ea1fde7d303eb455143e7be77dc4f20cb06acb11ffdcbcfaa87186ec2';Mode='';Label='KNOWN'},@{Image='emby/embyserver@sha256:3aafff933d3f28d23ed0bc201022abe71c0aa80deb17177566c726b9bbc686c6';Mode='baseline';Label='OTHER-BUILD'})) {
 $name='emby-youtube-finish-five-runtime'
 if($name -in @(docker ps -a --format '{{.Names}}')){throw 'Runtime fixture occupied'}
 try {
  $script='set -eu; ulimit -c 0; mkdir -p /lib64 /tmp/probe; if test ! -e /lib64/ld-linux-x86-64.so.2; then ln -s /lib/ld-linux-x86-64.so.2 /lib64/ld-linux-x86-64.so.2; fi; cp /audit/* /tmp/probe/; chmod +x /tmp/probe/Runtime; /tmp/probe/Runtime /system /plugin.dll /tmp/result.json '+$entry.Mode
  docker create --name $name --label purpose=$name --network none --memory 512m --cpus 2 --entrypoint /bin/sh --mount "type=bind,source=$runtime,target=/audit,readonly" --mount "type=bind,source=$plugin,target=/plugin.dll,readonly" $entry.Image -c $script |Out-Null
  if($LASTEXITCODE){throw 'Create failed'}
  docker start --attach $name
  if($LASTEXITCODE){throw 'Runtime probe failed'}
  docker cp "${name}:/tmp/result.json" (Join-Path $PSScriptRoot ($entry.Label+'-RUNTIME.json'))
  if($LASTEXITCODE){throw 'Evidence readback failed'}
 } finally {
  $info=(docker inspect $name|ConvertFrom-Json)[0]
  if($info.Config.Labels.purpose -ne $name){throw 'Unexpected runtime identity'}
  docker rm --force --volumes $name|Out-Null
  if($LASTEXITCODE){throw 'Cleanup failed'}
 }
 if($name -in @(docker ps -a --format '{{.Names}}')){throw 'Cleanup readback failed'}
}
