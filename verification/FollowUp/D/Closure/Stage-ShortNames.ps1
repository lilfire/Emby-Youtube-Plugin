# Stage the exact candidate and the scripts it uses in a private, fresh
# directory on an NTFS volume with short names. Keep the original server,
# Emby settings and machine-wide NTFS settings untouched.
param([Parameter(Mandatory=$true)][ValidatePattern('\A[0-9]{2}\z')][string]$Suffix)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Locations.ps1')
$temporary=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$stage=Join-Path $temporary "Emby-D-ShortNames-$Suffix"
if(Test-Path -LiteralPath $stage){throw 'Preserve existing short-name fixture'}
for($cursor=$temporary;$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)){
    if((Get-Item -Force -LiteralPath $cursor).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked staging ancestor'}
}
New-Item -ItemType Directory -Path $stage -ErrorAction Stop | Out-Null
$manifest='verification/FollowUp/B/bin/candidate-build.json'
$build=Get-Content -Encoding UTF8 -Raw -LiteralPath (Join-Path $DRepository $manifest) | ConvertFrom-Json
$paths=@($build.SourceSHA256.PSObject.Properties.Name)+@(
    $manifest, 'bin/Release/net6.0/Emby.YouTubePlugin.dll',
    'verification/FollowUp/B/Prepare-Isolated.py',
    'verification/EmbyFixture/NativeTestLocation.ps1',
    'verification/EmbyFixture/Start-IsolatedServer.ps1',
    'verification/EmbyFixture/bin/Release/net6.0/WatchStateFixture.dll',
    'verification/PersonalChannels/Start-NativeClientFixture.ps1',
    'verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll',
    'verification/FollowUp/D/Closure/Fixture/bin/Release/net6.0/FollowUpBFixture.dll',
    'verification/FollowUp/D/Closure/Probe-FileRoute.py',
    'verification/FollowUp/D/Closure/Locations.ps1',
    'verification/FollowUp/D/Closure/Run-WindowsFileRoute.ps1',
    'verification/FollowUp/D/Closure/Stage-ShortNames.ps1',
    'verification/FollowUp/D/Closure/FixturePaths.py',
    'verification/FollowUp/D/Closure/docker_control.py')
foreach($folder in @('verification/FollowUp/B/Fixture','verification/FollowUp/D/Closure/Fixture')){
    foreach($sourceFile in Get-ChildItem -LiteralPath (Join-Path $DRepository $folder) -File){
        if($sourceFile.Extension -in '.cs','.csproj'){
            $paths+=($folder+'/'+$sourceFile.Name)
        }
    }
}
foreach($relative in $paths | Sort-Object -Unique){
    $source=[IO.Path]::GetFullPath((Join-Path $DRepository $relative))
    $target=[IO.Path]::GetFullPath((Join-Path $stage $relative))
    if(-not $source.StartsWith($DRepository+'\') -or -not $target.StartsWith($stage+'\')){throw 'Path outside short-name staging'}
    New-Item -ItemType Directory -Force -Path ([IO.Path]::GetDirectoryName($target))|Out-Null
    Copy-Item -LiteralPath $source -Destination $target
    if((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $target).Hash){throw 'Staged input mismatch'}
}
$stage
