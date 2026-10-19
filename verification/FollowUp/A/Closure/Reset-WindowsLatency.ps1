$ErrorActionPreference='Stop'
$workspace=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$owned=[IO.Path]::GetFullPath('C:/git/.codex-worktrees/emby-A-latency-20261019')
$native=Join-Path $owned 'verification/WatchState/bin/emby-isolated'
if((Get-Content -LiteralPath (Join-Path $native '.A-latency-owner') -Raw).Trim() -ne 'Private native Windows A latency fixture 2026-10-19'){throw 'Wrong owner'}
if(Get-Process EmbyServer -ErrorAction SilentlyContinue){throw 'All portable servers must be stopped'}
$source=Join-Path $workspace 'verification/WatchState/bin/emby-isolated'
$data=Join-Path $native 'data';$archive=Join-Path $native 'data-before-latency-entrykeys'
$media=Join-Path $owned 'verification/PersonalChannels/bin/native-client'
$journal=Join-Path $owned 'verification/PersonalChannels/bin/native-client-state.json'
$targets=@($data,$archive,$media,$journal,(Join-Path $archive 'client-media'),(Join-Path $archive 'native-client-state.json'))
foreach($path in $targets){if(-not [IO.Path]::GetFullPath($path).StartsWith($owned+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Archive escaped owned worktree'}}
foreach($path in @($data,$media)) {
 if(Test-Path -LiteralPath $path) {
  if((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected reparse point'}
  if(Get-ChildItem -LiteralPath $path -Recurse -Force -Attributes ReparsePoint){throw 'Unexpected nested reparse point'}
 }
}
if(Test-Path -LiteralPath $archive){throw 'Existing failed snapshot must not be overwritten'}
$failedHash=(Get-FileHash -LiteralPath (Join-Path $data 'data/library.db')).Hash
$prepared=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'LATENCY-WINDOWS-PREPARE.json') -Raw | ConvertFrom-Json
if((Get-FileHash -LiteralPath (Join-Path $source 'data/data/library.db')).Hash -ne $prepared.OriginalDatabaseSHA256){throw 'Original baseline changed'}
Move-Item -LiteralPath $data -Destination $archive
if(Test-Path -LiteralPath $media){Move-Item -LiteralPath $media -Destination (Join-Path $archive 'client-media')}
if(Test-Path -LiteralPath $journal){Move-Item -LiteralPath $journal -Destination (Join-Path $archive 'native-client-state.json')}
foreach($name in @('stdout.log','stderr.log','latency-setup.log')) {
 $log=Join-Path $native $name
 if(Test-Path -LiteralPath $log){Copy-Item -LiteralPath $log -Destination (Join-Path $archive $name)}
}
Copy-Item -LiteralPath (Join-Path $source 'data') -Destination $data -Recurse
Copy-Item -LiteralPath (Join-Path $source 'test-auth.json') -Destination (Join-Path $native 'test-auth.json')
Copy-Item -LiteralPath (Join-Path $owned 'bin/Release/net6.0/Emby.YouTubePlugin.dll') -Destination (Join-Path $data 'plugins/Emby.YouTubePlugin.dll')
$record=@{PreviousStatePreserved=$true;PreviousDatabaseSHA256=$failedHash;ArchivedDatabaseByteIdentical=((Get-FileHash -LiteralPath (Join-Path $archive 'data/library.db')).Hash -eq $failedHash);OriginalDatabaseByteIdentical=((Get-FileHash -LiteralPath (Join-Path $source 'data/data/library.db')).Hash -eq $prepared.OriginalDatabaseSHA256);FreshDatabaseByteIdentical=((Get-FileHash -LiteralPath (Join-Path $data 'data/library.db')).Hash -eq $prepared.OriginalDatabaseSHA256)}
if(-not $record.ArchivedDatabaseByteIdentical -or -not $record.OriginalDatabaseByteIdentical -or -not $record.FreshDatabaseByteIdentical){throw 'Windows reset readback failed'}
$record|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $PSScriptRoot 'LATENCY-WINDOWS-RESET.json') -Encoding UTF8
Write-Output 'Failed disposable snapshot preserved; fresh coordinated Windows baseline verified.'
