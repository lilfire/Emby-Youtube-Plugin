param([string]$Worktree='C:/git/.codex-worktrees/emby-A-closure-20261016')
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$target=[IO.Path]::GetFullPath($Worktree)
$purpose='Emby chapter A closure 2026-10-16'
$created=$false
if(-not(Test-Path -LiteralPath $target)){
    git -C $repo worktree add --detach $target HEAD
    if($LASTEXITCODE -ne 0){throw 'Cannot create isolated worktree'}
    $created=$true
}
$marker=Join-Path $target '.codex-A-closure-purpose'
if($created){Set-Content -LiteralPath $marker -Value $purpose -Encoding UTF8}
if(-not(Test-Path -LiteralPath $marker) -or (Get-Content -LiteralPath $marker -Raw).Trim() -ne $purpose){
    throw 'Worktree ownership marker missing; use a new task-owned worktree and add its purpose marker before copying sources'
}
if($target -eq $repo){throw 'Build worktree must differ from shared workspace'}
foreach($pattern in @('*.cs','*.csproj','*.html','*.png')){
    Get-ChildItem -LiteralPath $repo -Filter $pattern -File | Copy-Item -Destination $target -Force
}
foreach($tree in @('Configuration','src')) { Copy-Item -LiteralPath (Join-Path $repo $tree) -Destination $target -Recurse -Force }
foreach($relative in @('verification/PersonalChannels','verification/FollowUp/A','verification/FollowUp/A/Closure','verification/FollowUp/PrivateInventory','verification/FollowUp/PrivateInventory/LinuxBarrier','verification/FollowUp/NextFive2/ScopeChecks')){
    $destination=Join-Path $target $relative
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $repo $relative) -File | Where-Object Extension -in @('.cs','.csproj','.py','.js') | Copy-Item -Destination $destination -Force
}
$paths=@()
foreach($project in @('Emby.YouTubePlugin.csproj','verification/PersonalChannels/PersonalChannels.csproj','verification/FollowUp/PrivateInventory/Probe.csproj','verification/FollowUp/NextFive2/ScopeChecks/ScopeChecks.csproj')){
    $file=Join-Path $target $project
    $properties=(& dotnet msbuild $file -p:Configuration=Release '-getProperty:MSBuildProjectDirectory,BaseIntermediateOutputPath,OutputPath' | ConvertFrom-Json).Properties
    if($LASTEXITCODE -ne 0){throw 'Cannot resolve build paths'}
    foreach($property in @('BaseIntermediateOutputPath','OutputPath')){
        $resolved=[IO.Path]::GetFullPath((Join-Path $properties.MSBuildProjectDirectory $properties.$property))
        if(-not $resolved.StartsWith($target+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Build output escaped isolated worktree'}
        $paths+=@{Project=$project;Kind=$property;Path=$resolved}
    }
}
$paths | ConvertTo-Json
dotnet build (Join-Path $target 'verification/PersonalChannels/PersonalChannels.csproj') -c Release --nologo
if($LASTEXITCODE -ne 0){throw 'Isolated build failed'}
