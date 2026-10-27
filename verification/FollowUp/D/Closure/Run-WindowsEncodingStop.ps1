param([Parameter(Mandatory=$true)][ValidatePattern('\A[0-9]{2}\z')][string]$Suffix)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$destination=Join-Path 'D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019' "d-closure-stop-20261027-$Suffix"
& python (Join-Path $repo 'verification/FollowUp/B/Prepare-Isolated.py') --baseline C:/git/Emby-Youtube-Plugin/verification/WatchState/bin/emby-isolated --destination $destination --port 18180 --disable-hardware-detection
if($LASTEXITCODE -ne 0){throw 'D encoder-stop preparation failed'}
$env:PERSONAL_YOUTUBE_TEST_ROOT=$destination; $env:PERSONAL_YOUTUBE_TEST_PORT='18180'; $env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT='0x18000000'
$proof=@{
    Candidate=Get-Content (Join-Path $repo 'verification/FollowUp/B/bin/candidate-build.json') -Raw|ConvertFrom-Json
    FixtureSHA256=(Get-FileHash (Join-Path $repo 'verification/FollowUp/B/Fixture/bin/Release/net6.0/FollowUpBFixture.dll')).Hash
    HarnessSHA256=@{}
    FixtureSourceSHA256=@{}
}
foreach($file in Get-ChildItem (Join-Path $repo 'verification/FollowUp/B/Fixture') -File | Where-Object {$_.Extension -in @('.cs','.csproj')}){
    $relative='verification/FollowUp/B/Fixture/'+$file.Name
    $proof.FixtureSourceSHA256[$relative]=(Get-FileHash $file.FullName).Hash
}
foreach($relative in @('verification/FollowUp/B/Run-LiveCore.ps1','verification/FollowUp/B/LiveRevocationControls.ps1','verification/FollowUp/D/Closure/EncodingStopControls.ps1','verification/FollowUp/D/Closure/Run-WindowsEncodingStop.ps1')){
    $proof.HarnessSHA256[$relative]=(Get-FileHash (Join-Path $repo $relative)).Hash
}
$proof|ConvertTo-Json -Depth 12|Set-Content (Join-Path $destination 'encoding-stop-inputs.json') -Encoding UTF8
& (Join-Path $repo 'verification/FollowUp/B/Run-LiveCore.ps1') -Output (Join-Path $destination 'encoding-stop.json') -EncodingStop
if($LASTEXITCODE -ne 0){throw 'D native encoder-stop matrix failed'}
