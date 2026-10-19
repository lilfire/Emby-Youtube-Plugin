param(
    [string]$Commit='HEAD',
    [ValidateSet('candidate-not-approved','closed-alpha-ready')][string]$Status='candidate-not-approved',
    # Evidence JSON produced by native/regression runs against the exact DLL
    # this script builds. Required for closed-alpha-ready, recorded otherwise.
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
    if($version -notmatch '^(\d+)\.(\d+)\.(\d+)-alpha\.[1-9]\d*$'){throw 'Commit does not carry an alpha prerelease version'}
    $assemblyExpected="$($Matches[1]).$($Matches[2]).$($Matches[3]).0"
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
    foreach($path in $ApprovalEvidence){
        $full=[IO.Path]::GetFullPath($path)
        $evidence=Get-Content -LiteralPath $full -Raw | ConvertFrom-Json
        $rows=@(@($evidence.Observations)+@($evidence.Checks)|Where-Object {$_})
        $failed=@($rows|Where-Object { ($_.PSObject.Properties.Name -contains 'Pass' -and -not $_.Pass) -or ($_.PSObject.Properties.Name -contains 'Passed' -and -not $_.Passed) }).Count
        $bound=[string]$evidence.PluginSHA256 -eq $pluginHash
        $approvals+=[ordered]@{Path=([IO.Path]::GetFileName($full));SHA256=(Hash $full);PluginSHA256Matches=$bound;
            Completed=[bool]$evidence.Completed;Observations=$rows.Count;Failed=$failed}
    }
    $approved=$approvals.Count -gt 0 -and -not @($approvals|Where-Object { -not ($_.PluginSHA256Matches -and $_.Completed -and $_.Observations -gt 0 -and $_.Failed -eq 0) }).Count
    if($Status -eq 'closed-alpha-ready' -and -not $approved){throw 'closed-alpha-ready requires passing evidence bound to the built DLL hash'}

    $candidate=Join-Path $packages "$version-$($sha.Substring(0,12))-$stamp"
    New-Item -ItemType Directory $candidate | Out-Null
    $sources=[ordered]@{'Emby.YouTubePlugin.dll'=$dll;'thumb.png'=(Join-Path $work 'thumb.png');'LICENSE'=(Join-Path $work 'LICENSE');
        'INSTALL.md'=(Join-Path $work 'verification/PersonalChannels/alpha-package/INSTALL.md');
        'KNOWN-LIMITS.md'=(Join-Path $work 'verification/PersonalChannels/alpha-package/KNOWN-LIMITS.md')}
    foreach($name in $sources.Keys){Copy-Item -LiteralPath $sources[$name] -Destination (Join-Path $candidate $name)}
    $entries=@($sources.Keys|Sort-Object|ForEach-Object{[ordered]@{Name=$_;SHA256=(Hash (Join-Path $candidate $_));Bytes=(Get-Item -LiteralPath (Join-Path $candidate $_)).Length}})
    [ordered]@{Version=$version;AssemblyVersion=$assembly;InformationalVersion=$informational;Commit=$sha;Status=$Status;
        Build=[ordered]@{Sdk=$sdk;Configuration='Release';ContinuousIntegrationBuild=$true;HarmonyPackageVersion=[string]$group.HarmonyPackageVersion};
        Approval=@($approvals);Files=$entries}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $candidate 'manifest.json') -Encoding UTF8
    $zip=$candidate+'.zip'
    Compress-Archive -Path (Join-Path $candidate '*') -DestinationPath $zip
    $zipHash=Hash $zip
    $verified=Native { python (Join-Path $PSScriptRoot 'verify_package.py') $zip --sha256 $zipHash } | Out-String | ConvertFrom-Json
    Remove-Item -LiteralPath $candidate -Recurse -Force
    $result=[ordered]@{Completed=$true;Commit=$sha;Version=$version;InformationalVersion=$informational;Status=$Status;
        PluginSHA256=$pluginHash;ArchiveSHA256=$zipHash;Archive=[IO.Path]::GetFileName($zip);Sdk=$sdk;Approved=$approved;
        Approval=@($approvals);Verification=$verified;Published=$false}
    if($Output){$result|ConvertTo-Json -Depth 8|Set-Content -LiteralPath $Output -Encoding UTF8}
    $result|ConvertTo-Json -Depth 8
    # Publishing is a separate, explicit step (see INSTALLATION-PLAN.md).
} finally {
    if($worktree){ & git -C $repository worktree remove --force $work | Out-Null }
    if(Test-Path -LiteralPath $work){ Remove-Item -LiteralPath $work -Recurse -Force }
    & git -C $repository worktree prune | Out-Null
}
