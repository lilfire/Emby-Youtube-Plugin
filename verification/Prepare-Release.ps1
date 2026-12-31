# Prepare the same four files for local inspection, CI and the release draft.
[CmdletBinding()]
param([string]$Commit = 'HEAD')

$ErrorActionPreference = 'Stop'
$tools = Join-Path $PSScriptRoot 'FollowUp/J'
$report = Join-Path $tools 'bin/build.json'
$dest = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../bin/preview-assets'))
if (Test-Path -LiteralPath $dest) {
    throw "Release output already exists. Choose a clean checkout or move $dest before running again."
}

$sha = git -C $PSScriptRoot rev-parse --verify "$Commit^{commit}"
if ($LASTEXITCODE -or $sha -notmatch '^[0-9a-f]{40}$') { throw 'Invalid source commit' }
& "$tools/Build-Release.ps1" -Commit $sha -Output $report
$build = Get-Content -LiteralPath $report -Raw -Encoding UTF8 | ConvertFrom-Json
if (!$build.Completed -or $build.Commit -ne $sha -or $build.Status -ne 'candidate-not-approved' -or
    $build.Version -cnotmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-preview\.[1-9][0-9]*)?$') {
    throw 'Expected a verified release candidate for this commit'
}

$archive = Join-Path "$tools/bin/release-packages" $build.Archive
python "$tools/test_package.py" $archive "$tools/bin/package-checks.json"
if ($LASTEXITCODE) { throw 'Package tests failed' }

$null = New-Item -ItemType Directory -Path $dest
$zip = Join-Path $dest "Emby.YouTubePlugin-$($build.Version).zip"
$dll = Join-Path $dest 'Emby.YouTubePlugin.dll'
Copy-Item -LiteralPath $archive -Destination $zip
Add-Type -AssemblyName System.IO.Compression.FileSystem
$package = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($package.GetEntry('Emby.YouTubePlugin.dll'), $dll)
} finally { $package.Dispose() }

function Write-VerifiedChecksum([string]$File, [string]$Expected) {
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $File).Hash
    if ($hash -ne $Expected) { throw "SHA-256 mismatch for $File" }
    [IO.File]::WriteAllText("$File.sha256", "$hash  $([IO.Path]::GetFileName($File))" + [char]10, [Text.Encoding]::ASCII)
}
Write-VerifiedChecksum $zip $build.ArchiveSHA256
Write-VerifiedChecksum $dll $build.PluginSHA256

if ($env:GITHUB_OUTPUT) {
    "version=$($build.Version)" | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding Ascii
    "artifact=release-$sha-$env:GITHUB_RUN_ATTEMPT" | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding Ascii
}
Write-Host "Verified release files in $dest"
