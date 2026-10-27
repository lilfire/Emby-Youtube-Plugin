param([ValidatePattern('\A[0-9]{2}\z')][string]$Suffix='01',
    [ValidateSet('dynamic','universal','adaptive','legacy')][string[]]$Transport=@(),
    [ValidatePattern('\A[0-9]{2}\z')][string]$AssetSet='02',[switch]$RevokeOnly)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$storage='D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019'
$destination=Join-Path $storage ('d-closure-derived-20261027-'+$Suffix)
$asset=Join-Path $storage ('d-derived-assets-20261027-'+$AssetSet+'/PrivateNativeVideo_noise_client.mp4')
& python (Join-Path $repo 'verification/FollowUp/B/Prepare-Isolated.py') --baseline C:/git/Emby-Youtube-Plugin/verification/WatchState/bin/emby-isolated --destination $destination --port 18180 --disable-hardware-detection
if($LASTEXITCODE -ne 0){throw 'D Windows preparation failed'}
$env:PERSONAL_YOUTUBE_TEST_ROOT=$destination; $env:PERSONAL_YOUTUBE_TEST_PORT='18180'; $env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT='0x18000000'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') -Destination (Join-Path $destination 'data/plugins/FollowUpBFixture.dll')
$start=Join-Path $repo 'verification/PersonalChannels/Start-NativeClientFixture.ps1'
try {
    & $start|Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'verification/PersonalChannels/bin/native-client-state.json') -Destination (Join-Path $destination 'client-state.json')
    $probeArgs=@('--fixture',$destination,'--asset',$asset)
    foreach($value in $Transport){$probeArgs+=@('--transport',$value)}
    if($RevokeOnly){$probeArgs+='--revoke-only'}
    & python (Join-Path $PSScriptRoot 'Probe-DerivedBackpressure.py') @probeArgs
    if($LASTEXITCODE -ne 0){throw 'D derived backpressure failed'}
} finally {
    & $start -Stop|Out-Null
    $native=Join-Path $destination 'derived-backpressure.json'
    if(Test-Path $native){
        $result=Get-Content $native -Raw|ConvertFrom-Json
        $cleanup=Get-Content (Join-Path $repo 'verification/PersonalChannels/bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
        $result|Add-Member -NotePropertyName NativeCleanup -NotePropertyValue $cleanup
        $result|ConvertTo-Json -Depth 20|Set-Content $native -Encoding UTF8
    }
}
