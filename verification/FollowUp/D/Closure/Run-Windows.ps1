param([Parameter(Mandatory=$true)][ValidatePattern('\A[a-z0-9-]{3,20}\z')][string]$Suffix,
      [switch]$SourceBoundaries,[switch]$HlsChain,[switch]$OtherHls,[switch]$MetadataTransports,
      [switch]$RangeMatrix,[switch]$VerbMatrix,[switch]$HlsVerbsOnly,
      [ValidateSet('clients','routes','providers','providerio')][string]$Matrix)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Locations.ps1')
$destination=Join-Path $DStorage "d-closure-verbs-20261027-$Suffix"
& python (Join-Path $DRepository 'verification/FollowUp/B/Prepare-Isolated.py') --baseline $DSharedBaseline --destination $destination --port 18180 --disable-hardware-detection
if($LASTEXITCODE -ne 0){throw 'Windows baseline preparation failed'}
$arguments=@{Fixture=$destination}
foreach($name in $PSBoundParameters.Keys){
    if($name -ne 'Suffix'){$arguments[$name]=$PSBoundParameters[$name]}
}
& (Join-Path $PSScriptRoot 'Run-Baseline.ps1') @arguments
