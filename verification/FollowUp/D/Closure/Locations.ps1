# Read-only shared inputs follow the main worktree when repositories move.
# All builds, deployed candidates and mutable fixture files stay D-owned.
$DRepository=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$DStorage=Join-Path $DRepository 'bin/d'
$DCommonDirectory=& git -C $DRepository rev-parse --path-format=absolute --git-common-dir
if($LASTEXITCODE -ne 0 -or -not $DCommonDirectory){throw 'Cannot locate D repository metadata'}
$DSharedRepository=[IO.Path]::GetFullPath((Join-Path $DCommonDirectory '..'))
$DSharedBaseline=Join-Path $DSharedRepository 'verification/WatchState/bin/emby-isolated'
$DSharedLinuxTools=Join-Path $DSharedRepository 'verification/FollowUp/J/bin/tools'
if(-not (Test-Path -LiteralPath (Join-Path $DSharedBaseline 'test-auth.json'))){throw 'Stopped shared baseline is unavailable'}
