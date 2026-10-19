$ErrorActionPreference='Stop'
$workspace=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$owned=[IO.Path]::GetFullPath('C:/git/.codex-worktrees/emby-A-latency-20261019')
if((Get-Content -LiteralPath (Join-Path $owned '.codex-A-latency-purpose') -Raw).Trim() -ne 'Isolated metadata latency follow-up 2026-10-19'){throw 'Wrong worktree'}
if(Get-Process EmbyServer -ErrorAction SilentlyContinue){throw 'Windows fixture preparation requires stopped servers'}
$source=Join-Path $workspace 'verification/WatchState/bin/emby-isolated'
if(Test-Path -LiteralPath (Join-Path $source 'data/data/youtube-personal')){throw 'Original isolated baseline is not clean'}
$native=Join-Path $owned 'verification/WatchState/bin/emby-isolated'
if(Test-Path -LiteralPath $native){throw 'Existing native environment must be inspected, never overwritten'}
New-Item -ItemType Directory -Path $native -Force | Out-Null
Set-Content -LiteralPath (Join-Path $native '.A-latency-owner') -Value 'Private native Windows A latency fixture 2026-10-19'
$baselineHash=(Get-FileHash -LiteralPath (Join-Path $source 'data/data/library.db')).Hash
Copy-Item -LiteralPath 'C:/git/.codex-worktrees/emby-A-closure-20261016/verification/WatchState/bin/emby-isolated/server' -Destination (Join-Path $native 'server') -Recurse
Copy-Item -LiteralPath (Join-Path $source 'data') -Destination (Join-Path $native 'data') -Recurse
Copy-Item -LiteralPath (Join-Path $source 'test-auth.json') -Destination (Join-Path $native 'test-auth.json')
$watch=Join-Path $owned 'verification/EmbyFixture/bin/Release/net6.0'
New-Item -ItemType Directory -Path $watch -Force | Out-Null
Copy-Item -LiteralPath 'C:/git/.codex-worktrees/emby-A-closure-20261016/verification/EmbyFixture/bin/Release/net6.0/WatchStateFixture.dll' -Destination (Join-Path $watch 'WatchStateFixture.dll')
$dll=Join-Path $owned 'bin/Release/net6.0/Emby.YouTubePlugin.dll'
if((Get-FileHash -LiteralPath $dll).Hash -ne 'F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A'){throw 'Candidate changed'}
Copy-Item -LiteralPath $dll -Destination (Join-Path $native 'data/plugins/Emby.YouTubePlugin.dll')
$record=@{Prepared=$true;ServerStopped=$true;OwnedWorktree=$owned;OriginalDatabaseSHA256=$baselineHash;OriginalDatabaseByteIdentical=((Get-FileHash -LiteralPath (Join-Path $source 'data/data/library.db')).Hash -eq $baselineHash);CopiedDatabaseByteIdentical=((Get-FileHash -LiteralPath (Join-Path $native 'data/data/library.db')).Hash -eq $baselineHash);PluginSHA256=(Get-FileHash -LiteralPath (Join-Path $native 'data/plugins/Emby.YouTubePlugin.dll')).Hash}
if(-not $record.OriginalDatabaseByteIdentical -or -not $record.CopiedDatabaseByteIdentical){throw 'Baseline copy readback failed'}
$record|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $PSScriptRoot 'LATENCY-WINDOWS-PREPARE.json') -Encoding UTF8
Write-Output 'New owned Windows environment prepared; original baseline unchanged.'
