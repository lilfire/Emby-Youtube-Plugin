param([switch]$Stop)
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $PSScriptRoot 'NativeTestLocation.ps1')
$isolatedRoot = $IsolatedTestRoot
$executable = Join-Path $isolatedRoot 'server/system/EmbyServer.exe'
$testPort=$IsolatedTestPort
$pidFile = Join-Path $isolatedRoot 'server.pid'
if (-not (Test-Path -LiteralPath $executable)) { throw 'Download/extract the portable test server first.' }
if (Test-Path -LiteralPath $pidFile) {
    $testProcessId = [int](Get-Content -LiteralPath $pidFile)
    $existing = Get-Process -Id $testProcessId -ErrorAction SilentlyContinue
    if ($existing) {
        if ($existing.Path -ne $executable) { throw 'Refusing to control an unrelated process.' }
        if (-not $Stop) { throw 'The isolated server is already running.' }
        $auth = Get-Content -LiteralPath (Join-Path $isolatedRoot 'test-auth.json') -Raw | ConvertFrom-Json
        Invoke-RestMethod -Uri "http://127.0.0.1:$testPort/emby/System/Shutdown" -Method Post -Headers @{ 'X-Emby-Token' = $auth.Token } | Out-Null
        if (-not $existing.WaitForExit(10000)) { Stop-Process -Id $testProcessId -ErrorAction Stop }
    }
}
if ($Stop) {
    Remove-Item -LiteralPath $pidFile -ErrorAction SilentlyContinue
    Write-Output 'Isolated server stopped.'
    exit 0
}
$pluginSource=if($env:PERSONAL_YOUTUBE_PLUGIN_DLL){$env:PERSONAL_YOUTUBE_PLUGIN_DLL}else{Join-Path $repository 'bin/Release/net6.0/Emby.YouTubePlugin.dll'}
Copy-Item -LiteralPath $pluginSource -Destination (Join-Path $isolatedRoot 'data/plugins/Emby.YouTubePlugin.dll')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'bin/Release/net6.0/WatchStateFixture.dll') -Destination (Join-Path $isolatedRoot 'data/plugins/WatchStateFixture.dll')
$previousHeapLimit = [Environment]::GetEnvironmentVariable('DOTNET_GCHeapHardLimit', 'Process')
$fixtureHeapLimit=if($env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT){$env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT}else{'0x40000000'}
if($fixtureHeapLimit -notmatch '^0x[0-9a-fA-F]{1,8}$'){throw 'Invalid fixture heap limit'}
$fixtureHeapBytes=[Convert]::ToUInt64($fixtureHeapLimit.Substring(2),16)
if($fixtureHeapBytes -lt 128MB -or $fixtureHeapBytes -gt 1GB){throw 'Fixture heap limit outside test bounds'}
try {
    # Bound only the portable fixture's managed heap on this shared desktop.
    # This is not a setting for the installed Emby server.
    [Environment]::SetEnvironmentVariable('DOTNET_GCHeapHardLimit', $fixtureHeapLimit, 'Process')
    $testProcess = Start-Process -FilePath $executable -ArgumentList @('-programdata', (Join-Path $isolatedRoot 'data'), '-noautorunwebapp', '-nosplash', '-service') -WorkingDirectory (Join-Path $isolatedRoot 'server/system') -WindowStyle Hidden -RedirectStandardOutput (Join-Path $isolatedRoot 'stdout.log') -RedirectStandardError (Join-Path $isolatedRoot 'stderr.log') -PassThru
} finally { [Environment]::SetEnvironmentVariable('DOTNET_GCHeapHardLimit', $previousHeapLimit, 'Process') }
$testProcess.Id | Set-Content -LiteralPath $pidFile
Write-Output ('Isolated server started: ' + $testProcess.Id)
