# Linux bootstrap only: the assertions and native transport calls stay shared.
if($LinuxContainer -notmatch '\Acodex-emby-b-linux-final-[a-z0-9-]+\z'){throw 'Owned Linux container required'}
$installedPlugin=Join-Path $root 'plugins/Emby.YouTubePlugin.dll'
function Start-BLinuxClients {
    & python (Join-Path $PSScriptRoot 'LinuxClientFixture.py') --fixture $root --container $LinuxContainer
    if($LASTEXITCODE -ne 0){throw 'Linux native clients failed to start'}
}
function Stop-BLinuxClients {
    & python (Join-Path $PSScriptRoot 'LinuxClientFixture.py') --fixture $root --container $LinuxContainer --stop
    if($LASTEXITCODE -ne 0){throw 'Linux native clients failed to clean up'}
}
