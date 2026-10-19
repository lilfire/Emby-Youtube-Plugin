$ErrorActionPreference='Stop'
$owned=[IO.Path]::GetFullPath('C:/git/.codex-worktrees/emby-A-closure-20261016')
$native=[IO.Path]::GetFullPath((Join-Path $owned 'verification/WatchState/bin/emby-isolated'))
if((Get-Content -LiteralPath (Join-Path $native '.A-closure-owner') -Raw).Trim() -ne 'Private native Windows A closure fixture 2026-10-16'){throw 'Wrong fixture ownership marker'}
if(Get-CimInstance Win32_Process -Filter "name='EmbyServer.exe'" | Where-Object {$_.ExecutablePath -eq (Join-Path $native 'server/system/EmbyServer.exe')}){throw 'Owned server must be stopped before decommissioning'}
$source=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../../verification/WatchState/bin/emby-isolated/data/data/library.db'))
$sourceBefore=(Get-FileHash -LiteralPath $source).Hash
$targets=@('data','data-before-release','data-before-release-winretry','data-before-release-winretry2') | ForEach-Object {[IO.Path]::GetFullPath((Join-Path $native $_))}
$targets+=@([IO.Path]::GetFullPath((Join-Path $owned 'verification/PersonalChannels/bin/native-client')))
foreach($target in $targets){
 if(-not $target.StartsWith($owned+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Cleanup escaped owned worktree'}
 if(Test-Path -LiteralPath $target){
  if((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected fixture reparse point'}
  if(Get-ChildItem -LiteralPath $target -Recurse -Force -Attributes ReparsePoint -ErrorAction Stop){throw 'Unexpected nested fixture reparse point'}
 }
}
# Decommission the entire disposable server state together, like removing a
# test container plus its volumes. Never delete only its private authority.
foreach($target in $targets){if(Test-Path -LiteralPath $target){Remove-Item -LiteralPath $target -Recurse -Force}}
$files=@((Join-Path $native 'test-auth.json'),(Join-Path $native 'server.pid'),(Join-Path $owned 'verification/PersonalChannels/bin/native-client-state.json'))
foreach($file in $files){
 $resolved=[IO.Path]::GetFullPath($file)
 if(-not $resolved.StartsWith($owned+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe owned fixture file'}
 if(Test-Path -LiteralPath $resolved){Remove-Item -LiteralPath $resolved -Force}
}
$record=@{Decommissioned=$true;Method='Entire stopped disposable Windows programdata and its archived runs removed together; original shared fixture unchanged';OwnedWorktree=$owned;OwnedServerStopped=$true;TargetsGone=(@($targets|Where-Object{Test-Path -LiteralPath $_}).Count -eq 0);AuthAndJournalCopiesGone=(@($files|Where-Object{Test-Path -LiteralPath $_}).Count -eq 0);OriginalDatabaseSHA256=$sourceBefore;OriginalDatabaseByteIdentical=((Get-FileHash -LiteralPath $source).Hash -eq $sourceBefore)}
if(-not $record.TargetsGone -or -not $record.AuthAndJournalCopiesGone -or -not $record.OriginalDatabaseByteIdentical){throw 'Windows cleanup readback failed'}
$record|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $PSScriptRoot 'WINDOWS-RELEASE-CLEANUP.json') -Encoding UTF8
Write-Output 'Owned Windows fixture decommissioned; cleanup and original database readback verified.'
