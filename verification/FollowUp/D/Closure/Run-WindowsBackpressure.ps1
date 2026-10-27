param([ValidatePattern('\A[0-9]{2}\z')][string]$Suffix='01',[int]$LoadSeconds=300)
$ErrorActionPreference='Stop'
if($LoadSeconds -lt 0 -or $LoadSeconds -gt 600){throw 'Bounded duration required'}
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$storage='D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019'
$destination=[IO.Path]::GetFullPath((Join-Path $storage ('d-closure-pressure-20261027-'+$Suffix)))
if([IO.Path]::GetDirectoryName($destination) -ne [IO.Path]::GetFullPath($storage)){throw 'Owned external fixture required'}
& python (Join-Path $repo 'verification/FollowUp/B/Prepare-Isolated.py') --baseline C:/git/Emby-Youtube-Plugin/verification/WatchState/bin/emby-isolated --destination $destination --port 18180 --disable-hardware-detection
if($LASTEXITCODE -ne 0){throw 'D Windows preparation failed'}
$env:PERSONAL_YOUTUBE_TEST_ROOT=$destination
$env:PERSONAL_YOUTUBE_TEST_PORT='18180'
$env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT='0x18000000'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') -Destination (Join-Path $destination 'data/plugins/FollowUpBFixture.dll')
$start=Join-Path $repo 'verification/PersonalChannels/Start-NativeClientFixture.ps1'
try {
    & $start|Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'verification/PersonalChannels/bin/native-client-state.json') -Destination (Join-Path $destination 'client-state.json')
    & python (Join-Path $PSScriptRoot 'Probe-Backpressure.py') --fixture $destination --platform Windows --load-seconds $LoadSeconds
    if($LASTEXITCODE -ne 0){throw 'D Windows native backpressure verification failed'}
} finally {
    & $start -Stop|Out-Null
    $native=Join-Path $destination 'backpressure.json'
    if(Test-Path $native){
        $result=Get-Content $native -Raw|ConvertFrom-Json
        $cleanup=Get-Content (Join-Path $repo 'verification/PersonalChannels/bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
        $result|Add-Member -NotePropertyName NativeCleanup -NotePropertyValue $cleanup
        $result|ConvertTo-Json -Depth 20|Set-Content $native -Encoding UTF8
    }
}
