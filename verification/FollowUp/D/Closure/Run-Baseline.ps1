param([string]$Fixture='verification/FollowUp/D/Closure/bin/win-baseline-001',[switch]$SourceBoundaries,[switch]$DescribeResults,[switch]$HlsChain,[switch]$OtherHls,[switch]$MetadataTransports,[switch]$VerbMatrix,[switch]$HlsVerbsOnly,[switch]$RangeMatrix,[string]$Matrix)
$ErrorActionPreference='Stop'
if($HlsChain -or $OtherHls -or $MetadataTransports){$DescribeResults=$true}
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$destination=if([IO.Path]::IsPathRooted($Fixture)){[IO.Path]::GetFullPath($Fixture)}else{[IO.Path]::GetFullPath((Join-Path $repo $Fixture))}
$env:PERSONAL_YOUTUBE_TEST_ROOT=$destination;$env:PERSONAL_YOUTUBE_TEST_PORT='18180';$env:PERSONAL_YOUTUBE_TEST_HEAP_LIMIT='0x18000000'
$native=Join-Path $destination 'transport-baseline.json'
if(Test-Path $native){throw 'Preserve previous baseline'}
$fixtureDll=if($SourceBoundaries -or $DescribeResults -or $RangeMatrix -or $Matrix){Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll'}else{Join-Path $repo 'verification/FollowUp/B/Fixture/bin/Release/net6.0/FollowUpBFixture.dll'}
Copy-Item -LiteralPath $fixtureDll -Destination (Join-Path $destination 'data/plugins/FollowUpBFixture.dll')
$start=Join-Path $repo 'verification/PersonalChannels/Start-NativeClientFixture.ps1'
try{
    & $start|Out-Null
    $arguments=@((Join-Path $PSScriptRoot 'Probe-Transport.py'),'--fixture',$destination,'--output',$native)
    if($SourceBoundaries){$arguments+='--source-boundaries'}
    if($DescribeResults){$arguments+='--describe-results'}
    if($HlsChain){$arguments+='--hls-chain'}
    if($OtherHls){$arguments+='--other-hls'}
    if($MetadataTransports){$arguments+='--metadata-transports'}
    if($VerbMatrix){$arguments+='--verb-matrix'}
    if($HlsVerbsOnly){$arguments+='--hls-verbs-only'}
    if($RangeMatrix){$arguments+='--range-matrix'}
    if($Matrix){$arguments+=@('--matrix',$Matrix)}
    & python @arguments
    if($LASTEXITCODE -ne 0){throw 'D baseline collection failed'}
}finally{
    & $start -Stop|Out-Null
    if(Test-Path $native){
        $result=Get-Content $native -Raw|ConvertFrom-Json
        $cleanup=Get-Content (Join-Path $repo 'verification/PersonalChannels/bin/native-client-cleanup.json') -Raw|ConvertFrom-Json
        $result|Add-Member -NotePropertyName NativeCleanup -NotePropertyValue $cleanup
        $result|ConvertTo-Json -Depth 14|Set-Content $native -Encoding UTF8
    }
}
