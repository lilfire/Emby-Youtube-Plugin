param([Parameter(Mandatory=$true)][ValidatePattern('\A[0-9]{2}\z')][string]$Suffix,[switch]$Aliases)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$destination=Join-Path 'D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019' "d-closure-file-20261027-$Suffix"
& python (Join-Path $repo 'verification/FollowUp/B/Prepare-Isolated.py') --baseline C:/git/Emby-Youtube-Plugin/verification/WatchState/bin/emby-isolated --destination $destination --port 18180 --disable-hardware-detection
if($LASTEXITCODE -ne 0){throw 'D Windows raw-file preparation failed'}
$env:PERSONAL_YOUTUBE_TEST_ROOT=$destination; $env:PERSONAL_YOUTUBE_TEST_PORT='18180'; $env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT='0x18000000'
Copy-Item (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') (Join-Path $destination 'data/plugins/FollowUpBFixture.dll')
$start=Join-Path $repo 'verification/PersonalChannels/Start-NativeClientFixture.ps1'
try {
    & $start | Out-Null
    $probeArgs=@('--fixture',$destination)
    if($Aliases){$probeArgs+='--aliases'}
    & python (Join-Path $PSScriptRoot 'Probe-FileRoute.py') @probeArgs
    if($LASTEXITCODE -ne 0){throw 'D Windows raw-file probe failed'}
} finally {
    & $start -Stop | Out-Null
    Copy-Item (Join-Path $repo 'verification/PersonalChannels/bin/native-client-cleanup.json') (Join-Path $destination 'native-cleanup.json')
}
