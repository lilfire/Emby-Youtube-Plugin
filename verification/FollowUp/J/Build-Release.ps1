param(
    [string]$Commit='HEAD',
    [ValidateSet('candidate-not-approved','preview-ready','release-ready')][string]$Status='candidate-not-approved',
    # Reviewed suite reports for this exact DLL. See verification/RELEASE.md.
    [string[]]$ApprovalEvidence=@(),
    [string]$Output=''
)
# Commit-bound release build. Builds only from a detached, clean checkout of
# $Commit (never from the working copy), binds InformationalVersion to the
# commit, ties Status to evidence for the built DLL hash and verifies the ZIP.
# It publishes nothing: no tag, push or GitHub release is created here.
$ErrorActionPreference='Stop'
$repository=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
function Native([scriptblock]$Action){ $result=& $Action; if($LASTEXITCODE){throw 'Release command failed'}; $result }
function Hash([string]$Path){ (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }

$sha=(Native { git -C $repository rev-parse --verify ($Commit+'^{commit}') }).Trim()
if($sha -notmatch '^[0-9a-f]{40}$'){throw 'Commit must resolve to one full SHA'}
$stamp=(Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssfff')
$work=Join-Path ([IO.Path]::GetTempPath()) ('youtube-release-'+$sha.Substring(0,12)+'-'+$stamp)
$packages=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'bin/release-packages'))
New-Item -ItemType Directory -Force $packages | Out-Null
$worktree=$false
try {
    Native { git -C $repository worktree add --detach --quiet $work $sha } | Out-Null
    $worktree=$true
    if(@(Native { git -C $work status --porcelain --untracked-files=all }).Count){throw 'Release checkout is not clean'}
    [xml]$project=Get-Content -LiteralPath (Join-Path $work 'Emby.YouTubePlugin.csproj') -Raw
    $group=@($project.Project.PropertyGroup)[0]
    $version=[string]$group.Version
    if($version -cnotmatch '^([0-9]+)\.([0-9]+)\.([0-9]+)(?:-preview\.[1-9][0-9]*)?$'){throw 'Expected X.Y.Z or X.Y.Z-preview.N'}
    $assemblyExpected="$($Matches[1]).$($Matches[2]).$($Matches[3]).0"
    $readyStatus=if($version.Contains('-preview.')){'preview-ready'}else{'release-ready'}
    if($Status -ne 'candidate-not-approved' -and $Status -ne $readyStatus){throw 'Status does not match Version'}
    if([string]$group.AssemblyVersion -ne $assemblyExpected){throw 'AssemblyVersion does not match Version'}
    $sdk=(Native { dotnet --version }).Trim()
    # ContinuousIntegrationBuild maps source paths, so the same commit gives
    # the same DLL independent of checkout directory.
    Native { dotnet build (Join-Path $work 'Emby.YouTubePlugin.csproj') -c Release --nologo -v quiet "-p:SourceRevisionId=$sha" -p:ContinuousIntegrationBuild=true -p:Deterministic=true } | Out-Null
    $dll=Join-Path $work 'bin/Release/net6.0/Emby.YouTubePlugin.dll'
    $informational=[Diagnostics.FileVersionInfo]::GetVersionInfo($dll).ProductVersion
    if($informational -ne "$version+$sha"){throw 'InformationalVersion is not bound to the release commit'}
    $assembly=[Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString()
    if($assembly -ne $assemblyExpected){throw 'Built assembly version mismatch'}
    $pluginHash=Hash $dll

    $approvals=@()
    if ($ApprovalEvidence.Count) {
        $approvals=@((Native { python (Join-Path $PSScriptRoot 'release_evidence.py') $sha $pluginHash @ApprovalEvidence } | Out-String | ConvertFrom-Json))
    }
    $approved=$approvals.Count -gt 0
    if($Status -eq $readyStatus -and -not $approved){throw "$Status requires the full K review bound to the commit and DLL"}

    $candidate=Join-Path $packages "$version-$($sha.Substring(0,12))-$stamp"
    New-Item -ItemType Directory $candidate | Out-Null
    $sources=[ordered]@{'Emby.YouTubePlugin.dll'=$dll;'thumb.png'=(Join-Path $work 'thumb.png');'LICENSE'=(Join-Path $work 'LICENSE');
        'INSTALL.md'=(Join-Path $work 'verification/PersonalChannels/package/INSTALL.md');
        'KNOWN-LIMITS.md'=(Join-Path $work 'verification/PersonalChannels/package/KNOWN-LIMITS.md')}
    foreach($name in $sources.Keys){Copy-Item -LiteralPath $sources[$name] -Destination (Join-Path $candidate $name)}
    $entries=@($sources.Keys|Sort-Object|ForEach-Object{[ordered]@{Name=$_;SHA256=(Hash (Join-Path $candidate $_));Bytes=(Get-Item -LiteralPath (Join-Path $candidate $_)).Length}})
    [ordered]@{Version=$version;AssemblyVersion=$assembly;InformationalVersion=$informational;Commit=$sha;Status=$Status;
        Build=[ordered]@{Sdk=$sdk;Configuration='Release';ContinuousIntegrationBuild=$true;HarmonyPackageVersion=[string]$group.HarmonyPackageVersion};
        Approval=@($approvals);Files=$entries}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $candidate 'manifest.json') -Encoding UTF8
    $zip=$candidate+'.zip'
    Compress-Archive -Path (Join-Path $candidate '*') -DestinationPath $zip
    $zipHash=Hash $zip
    $verified=Native { python (Join-Path $PSScriptRoot 'verify_package.py') $zip --sha256 $zipHash } | Out-String | ConvertFrom-Json
    if ($verified.PluginSHA256 -ne $pluginHash -or $verified.Status -ne $Status -or $verified.Approved -ne $approved) {
        throw 'Packaged result differs from release metadata'
    }
    "$zipHash  $([IO.Path]::GetFileName($zip))" | Set-Content -LiteralPath ($zip + '.sha256') -Encoding ASCII
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($candidate)) -ne $packages) { throw 'Unexpected candidate directory' }
    Remove-Item -LiteralPath $candidate -Recurse -Force
    $result=[ordered]@{Completed=$true;Commit=$sha;Version=$version;InformationalVersion=$informational;Status=$Status;
        PluginSHA256=$pluginHash;ArchiveSHA256=$zipHash;Archive=[IO.Path]::GetFileName($zip);Sdk=$sdk;Approved=$approved;
        Approval=@($approvals);Verification=$verified;Published=$false}
    if($Output){$result|ConvertTo-Json -Depth 8|Set-Content -LiteralPath $Output -Encoding UTF8}
    $result|ConvertTo-Json -Depth 8
    # Publishing is a separate, explicit step (see verification/RELEASE.md).
} finally {
    if($worktree){ & git -C $repository worktree remove --force $work | Out-Null }
}
