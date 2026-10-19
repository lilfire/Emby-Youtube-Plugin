$ErrorActionPreference='Stop'
$owned=[IO.Path]::GetFullPath('C:/git/.codex-worktrees/emby-A-latency-20261019')
$native=Join-Path $owned 'verification/WatchState/bin/emby-isolated'
if((Get-Content -LiteralPath (Join-Path $native '.A-latency-owner') -Raw).Trim() -ne 'Private native Windows A latency fixture 2026-10-19'){throw 'Wrong fixture owner'}
if(Get-Process EmbyServer -ErrorAction SilentlyContinue){throw 'Windows servers must be stopped before decommissioning'}
$workspace=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$original=Join-Path $workspace 'verification/WatchState/bin/emby-isolated/data/data/library.db'
$prepared=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'LATENCY-WINDOWS-PREPARE.json') -Raw | ConvertFrom-Json
$originalBefore=(Get-FileHash -LiteralPath $original).Hash
if($originalBefore -ne $prepared.OriginalDatabaseSHA256){throw 'Original fixture changed since preparation; inspect before claiming unchanged'}
$targets=@((Join-Path $native 'data'),(Join-Path $native 'data-before-latency-entrykeys'),(Join-Path $owned 'verification/PersonalChannels/bin/native-client'))
$files=@((Join-Path $native 'test-auth.json'),(Join-Path $native 'server.pid'),(Join-Path $native 'stdout.log'),(Join-Path $native 'stderr.log'),(Join-Path $native 'latency-setup.log'),(Join-Path $owned 'verification/PersonalChannels/bin/native-client-state.json'))
foreach($path in @($targets)+@($files)) {
 $resolved=[IO.Path]::GetFullPath($path)
 if(-not $resolved.StartsWith($owned+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Cleanup escaped owned workspace'}
 if(Test-Path -LiteralPath $resolved) {
  if((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected cleanup reparse point'}
  if((Get-Item -LiteralPath $resolved).PSIsContainer -and (Get-ChildItem -LiteralPath $resolved -Recurse -Force -Attributes ReparsePoint)){throw 'Unexpected nested cleanup reparse point'}
 }
}
# Entire stopped programdata, archived programdata and corresponding media go
# together. Never remove private authority alone from a retained active DB.
foreach($path in $targets){if(Test-Path -LiteralPath $path){Remove-Item -LiteralPath $path -Recurse -Force}}
foreach($path in $files){if(Test-Path -LiteralPath $path){Remove-Item -LiteralPath $path -Force}}
$record=@{Decommissioned=$true;OwnedServerStopped=$true;TargetsGone=(@($targets|Where-Object{Test-Path -LiteralPath $_}).Count -eq 0);AuthAndJournalCopiesGone=(@($files|Where-Object{Test-Path -LiteralPath $_}).Count -eq 0);OriginalDatabaseSHA256=$prepared.OriginalDatabaseSHA256;OriginalDatabaseByteIdentical=((Get-FileHash -LiteralPath $original).Hash -eq $prepared.OriginalDatabaseSHA256);Method='Whole stopped disposable programdata, archived programdata, corresponding media and auth copies removed together; retained binaries only';OwnedWorktree=$owned}
if(-not $record.TargetsGone -or -not $record.AuthAndJournalCopiesGone -or -not $record.OriginalDatabaseByteIdentical){throw 'Windows cleanup readback failed'}
$record|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $PSScriptRoot 'LATENCY-WINDOWS-CLEANUP.json') -Encoding UTF8
Write-Output 'Owned Windows state decommissioned and original database readback verified.'
