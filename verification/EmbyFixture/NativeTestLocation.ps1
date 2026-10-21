# One explicit location for the task-owned portable fixture. Overrides must
# remain in this repository/worktree; never point a test at an installed server.
$testRepository=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$IsolatedTestRoot=if($env:PERSONAL_YOUTUBE_TEST_ROOT){[IO.Path]::GetFullPath($env:PERSONAL_YOUTUBE_TEST_ROOT)}else{Join-Path $testRepository 'verification/WatchState/bin/emby-isolated'}
$taskStorage='D:\CodexFixtures\Emby-Youtube-Plugin-B-20261019'
if(-not $IsolatedTestRoot.StartsWith($testRepository+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -and
   -not $IsolatedTestRoot.StartsWith($taskStorage+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Test root must be inside this worktree or its dedicated B fixture storage'}
$testCursor=$IsolatedTestRoot
while($testCursor){
    if(Test-Path -LiteralPath $testCursor){
        if((Get-Item -LiteralPath $testCursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked test root or ancestor'}
    }
    $testCursor=[IO.Path]::GetDirectoryName($testCursor)
}
$IsolatedTestPort=if($env:PERSONAL_YOUTUBE_TEST_PORT){[int]$env:PERSONAL_YOUTUBE_TEST_PORT}else{18096}
if($IsolatedTestPort -lt 1024 -or $IsolatedTestPort -gt 65535){throw 'Invalid isolated test port'}
$IsolatedTestBase="http://127.0.0.1:$IsolatedTestPort/emby"
