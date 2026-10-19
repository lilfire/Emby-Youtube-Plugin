# Chapter I isolated server control. Copies the current production DLL and the
# I fixture into the portable Windows Emby 4.10.1.0 test server only.
param([ValidateSet('Start','Stop','Kill','Remove')][string]$Action,[string]$Output)
$ErrorActionPreference='Stop'
$repository=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$root=Join-Path $repository 'verification/WatchState/bin/emby-isolated'
$control=Join-Path $repository 'verification/EmbyFixture/Start-IsolatedServer.ps1'
$fixture=Join-Path $root 'data/plugins/FollowUpIFixture.dll'
function Emit($text){ if($Output){ Set-Content -LiteralPath $Output -Value $text -Encoding UTF8 }; Write-Output $text }
$executable=[IO.Path]::GetFullPath((Join-Path $root 'server/system/EmbyServer.exe'))
if($Action -eq 'Start'){
    if(Get-Process EmbyServer -ErrorAction SilentlyContinue){throw 'An Emby process is already active'}
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpIFixture.dll') -Destination $fixture
    & $control | Out-Null
    $deadline=[DateTime]::UtcNow.AddSeconds(60)
    do{try{$info=Invoke-RestMethod 'http://127.0.0.1:18096/emby/System/Info/Public' -TimeoutSec 3;break}catch{Start-Sleep -Milliseconds 200}}while([DateTime]::UtcNow -lt $deadline)
    if($info.ServerName -ne 'Isolated Watch State Test' -or $info.Version -ne '4.10.1.0'){throw 'Wrong isolated server'}
    Emit (@{Started=$true;Pid=[int](Get-Content (Join-Path $root 'server.pid'));Version=$info.Version}|ConvertTo-Json -Compress)
}elseif($Action -eq 'Stop'){
    & $control -Stop | Out-Null
    Emit '{"Stopped":true}'
}elseif($Action -eq 'Kill'){
    $serverPid=[int](Get-Content (Join-Path $root 'server.pid'))
    $process=Get-Process -Id $serverPid
    if($process.Path -ne $executable){throw 'Refusing to kill an unrelated process'}
    Stop-Process -Id $serverPid -Force
    $null=$process.WaitForExit(15000)
    Remove-Item -LiteralPath (Join-Path $root 'server.pid') -ErrorAction SilentlyContinue
    Emit '{"Killed":true}'
}else{
    if(Get-Process EmbyServer -ErrorAction SilentlyContinue){throw 'Stop the server first'}
    Remove-Item -LiteralPath $fixture -ErrorAction SilentlyContinue
    Emit (@{FixtureRemoved=-not (Test-Path -LiteralPath $fixture)}|ConvertTo-Json -Compress)
}
