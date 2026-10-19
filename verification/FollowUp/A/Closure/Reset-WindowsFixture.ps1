param([ValidatePattern('^data-before-release(?:-[A-Za-z0-9]+)?$')][string]$ArchiveName='data-before-release')
$ErrorActionPreference='Stop'
$workspace=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$owned=[IO.Path]::GetFullPath('C:/git/.codex-worktrees/emby-A-closure-20261016')
$native=Join-Path $owned 'verification/WatchState/bin/emby-isolated'
if((Get-Content -LiteralPath (Join-Path $native '.A-closure-owner') -Raw).Trim() -ne 'Private native Windows A closure fixture 2026-10-16'){throw 'Wrong owned Windows fixture'}
if(Get-Process EmbyServer -ErrorAction SilentlyContinue){throw 'Windows fixture reset requires stopped servers'}
$source=[IO.Path]::GetFullPath((Join-Path $workspace 'verification/WatchState/bin/emby-isolated/data'))
if(Test-Path -LiteralPath (Join-Path $source 'data/youtube-personal')){throw 'Source is no longer a clean baseline'}
$destination=[IO.Path]::GetFullPath((Join-Path $native 'data'))
$archive=[IO.Path]::GetFullPath((Join-Path $native $ArchiveName))
foreach($path in @($destination,$archive)){
 if(-not $path.StartsWith($native+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe Windows fixture target'}
}
if(Test-Path -LiteralPath $archive){throw 'Release reset archive already exists'}
Move-Item -LiteralPath $destination -Destination $archive
Copy-Item -LiteralPath $source -Destination $destination -Recurse
Copy-Item -LiteralPath (Join-Path $workspace 'verification/WatchState/bin/emby-isolated/test-auth.json') -Destination (Join-Path $native 'test-auth.json')
Copy-Item -LiteralPath (Join-Path $owned 'bin/Release/net6.0/Emby.YouTubePlugin.dll') -Destination (Join-Path $destination 'plugins/Emby.YouTubePlugin.dll')
$journal=Join-Path $owned 'verification/PersonalChannels/bin/native-client-state.json'
if(Test-Path -LiteralPath $journal){Move-Item -LiteralPath $journal -Destination (Join-Path $archive 'native-client-state-before-release.json')}
@{Source='Original stopped isolated Windows baseline, 43 native rows, no personal authority';Destination=$destination;PreviousFixturePreserved=$true;PluginSHA256=(Get-FileHash -LiteralPath (Join-Path $destination 'plugins/Emby.YouTubePlugin.dll')).Hash;ServerStopped=(@(Get-Process EmbyServer -ErrorAction SilentlyContinue).Count -eq 0)} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'WINDOWS-RELEASE-RESET.json') -Encoding UTF8
Write-Output 'Owned Windows database and authority reset together; previous state preserved.'
