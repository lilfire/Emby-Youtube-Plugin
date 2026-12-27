param([string]$Fixture='verification/FollowUp/D/Closure/bin/win-refresh-001',[switch]$Derived)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Locations.ps1')
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$destination=if([IO.Path]::IsPathRooted($Fixture)){[IO.Path]::GetFullPath($Fixture)}else{[IO.Path]::GetFullPath((Join-Path $repo $Fixture))}
$storage='D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019'
$external=[IO.Path]::GetFullPath($storage)
if(-not $destination.StartsWith((Join-Path $PSScriptRoot 'bin')+[IO.Path]::DirectorySeparatorChar) -and
    -not ((Split-Path $destination -Parent) -eq $external -and (Split-Path $destination -Leaf) -match '\Ad-closure-refresh-20261027-[a-z0-9-]+\z')){throw 'Owned D fixture required'}
if(Test-Path (Join-Path $destination 'refresh-runtime.json')){throw 'Preserve previous evidence'}
if(-not (Test-Path -LiteralPath $destination)){
    & python (Join-Path $repo 'verification/FollowUp/B/Prepare-Isolated.py') --baseline $DSharedBaseline --destination $destination --port 18180 --disable-hardware-detection
    if($LASTEXITCODE -ne 0){throw 'Fresh D fixture preparation failed'}
}
$env:PERSONAL_YOUTUBE_TEST_ROOT=$destination
$env:PERSONAL_YOUTUBE_TEST_PORT='18180'
$env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT='0x18000000'
[IO.File]::WriteAllText((Join-Path $destination 'data/data/followup-d-refresh.fixture'),"isolated-d-refresh`n")
Copy-Item -LiteralPath (Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll') -Destination (Join-Path $destination 'data/plugins/Emby.YouTubePlugin.dll')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') -Destination (Join-Path $destination 'data/plugins/FollowUpBFixture.dll')
$start=Join-Path $repo 'verification/PersonalChannels/Start-NativeClientFixture.ps1'
try {
    & $start|Out-Null
    $probeArgs=@((Join-Path $PSScriptRoot 'Probe-Refresh.py'),'--fixture',$destination)
    if($Derived){$probeArgs+='--derived'}
    & python @probeArgs
    if($LASTEXITCODE -ne 0){throw 'D runtime refresh verification failed'}
} finally {
    & $start -Stop|Out-Null
    $native=Join-Path $destination 'refresh-runtime.json'
    if(Test-Path $native){
        $result=Get-Content $native -Raw|ConvertFrom-Json
        $cleanup=Get-Content (Join-Path $repo 'verification/PersonalChannels/bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
        $result|Add-Member -NotePropertyName NativeCleanup -NotePropertyValue $cleanup
        $result|ConvertTo-Json -Depth 18|Set-Content $native -Encoding UTF8
    }
}
