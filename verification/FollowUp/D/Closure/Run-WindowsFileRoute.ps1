param([Parameter(Mandatory=$true)][ValidatePattern('\A[0-9]{2}\z')][string]$Suffix,[switch]$Aliases,[switch]$ShortNames)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Locations.ps1')
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$archive=Join-Path $DStorage "d-closure-file-20261027-$Suffix"
if(Test-Path -LiteralPath $archive){throw 'Preserve existing route evidence'}
if($ShortNames){
    $Aliases=$true
    $repo=& (Join-Path $PSScriptRoot 'Stage-ShortNames.ps1') -Suffix $Suffix
}
$destination=Join-Path $repo "bin/d/d-closure-file-20261027-$Suffix"
$tools=Join-Path $repo 'verification/FollowUp/D/Closure'
& python (Join-Path $repo 'verification/FollowUp/B/Prepare-Isolated.py') --baseline $DSharedBaseline --destination $destination --port 18180 --disable-hardware-detection
if($LASTEXITCODE -ne 0){throw 'D Windows raw-file preparation failed'}
$env:PERSONAL_YOUTUBE_TEST_ROOT=$destination; $env:PERSONAL_YOUTUBE_TEST_PORT='18180'; $env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT='0x18000000'
Copy-Item -LiteralPath (Join-Path $tools 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll') -Destination (Join-Path $destination 'data/plugins/FollowUpBFixture.dll')
$start=Join-Path $repo 'verification/PersonalChannels/Start-NativeClientFixture.ps1'
try {
    & $start | Out-Null
    $probeArgs=@('--fixture',$destination)
    if($Aliases){$probeArgs+='--aliases'}
    & python (Join-Path $tools 'Probe-FileRoute.py') @probeArgs
    if($LASTEXITCODE -ne 0){throw 'D Windows raw-file probe failed'}
} finally {
    & $start -Stop | Out-Null
    Copy-Item (Join-Path $repo 'verification/PersonalChannels/bin/native-client-cleanup.json') (Join-Path $destination 'native-cleanup.json')
}
if($ShortNames){
    $expected=[IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) "Emby-D-ShortNames-$Suffix"))
    if((Resolve-Path -LiteralPath $repo).Path -ne $expected -or [IO.Path]::GetDirectoryName($archive) -ne [IO.Path]::GetFullPath($DStorage)){throw 'Unexpected archive location'}
    $result=Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $destination 'file-route.json')|ConvertFrom-Json
    if(-not $result.Completed -or @($result.Observations | Where-Object PathVariant -eq 'ShortName').Count -ne 12){throw 'No complete 8.3 coverage on this volume'}
    if(Get-ChildItem -LiteralPath $repo -Force -Recurse -Attributes ReparsePoint){throw 'Refusing to archive a linked test tree'}
    Copy-Item -LiteralPath $destination -Destination $archive -Recurse
    foreach($file in Get-ChildItem -LiteralPath $destination -Recurse -File -Force){
        $retained=Join-Path $archive $file.FullName.Substring($destination.Length+1)
        if((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $retained).Hash){throw 'Short-name archive mismatch'}
    }
    # Only this run's staging tree after comparing it to the retained fixture.
    if((Resolve-Path -LiteralPath $repo).Path -ne $expected){throw 'Staging path changed'}
    Remove-Item -LiteralPath $expected -Recurse -Force
}
