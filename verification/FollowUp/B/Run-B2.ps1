param([switch]$PublicSource,[switch]$Upgrade)
# Chapter B follow-up matrix on the isolated server of this worktree.
# -Upgrade: baseline plugin first, candidate after the harness restart.
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$scripts=Join-Path $repo 'verification/PersonalChannels'
$root=Join-Path $repo 'verification/WatchState/bin/emby-isolated'
$out=Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force $out|Out-Null
$executable=[IO.Path]::GetFullPath((Join-Path $root 'server/system/EmbyServer.exe'))
if(Get-Process EmbyServer -ErrorAction SilentlyContinue|Where-Object{$_.Path -eq $executable}){throw 'Isolated server must be reserved and stopped'}
$fixtureDll=Join-Path $root 'data/plugins/FollowUpBFixture.dll'
$built=Join-Path $PSScriptRoot 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll'
Copy-Item -LiteralPath $built -Destination $fixtureDll -Force
$plugin=Join-Path $repo 'bin/Release/net6.0/Emby.YouTubePlugin.dll'
$hashes=@{Plugin=(Get-FileHash $plugin).Hash;Fixture=(Get-FileHash (Join-Path $scripts 'bin/Release/net6.0/PersonalChannelsFixture.dll')).Hash;BFixture=(Get-FileHash $built).Hash}
$previous=$env:PERSONAL_YOUTUBE_A_PROBE
try{
    $env:PERSONAL_YOUTUBE_A_PROBE=Join-Path $PSScriptRoot $(if($Upgrade){'Probe-Upgrade.ps1'}else{'Probe-B2.ps1'})
    if($Upgrade){
        $env:PERSONAL_YOUTUBE_CANDIDATE_DLL=$plugin
        $env:PERSONAL_YOUTUBE_PLUGIN_DLL=[IO.Path]::GetFullPath((Join-Path $repo '../Emby-Youtube-Plugin-wt-Bbase/bin/Release/net6.0/Emby.YouTubePlugin.dll'))
        $hashes.Baseline=(Get-FileHash $env:PERSONAL_YOUTUBE_PLUGIN_DLL).Hash
    }
    & (Join-Path $scripts 'Test-ProductionDiscoveryLists.ps1') -DiscoveryFamily Metadata -InspectMetadataReferences -PublicMetadataA:$PublicSource
}finally{
    $env:PERSONAL_YOUTUBE_A_PROBE=$previous;$env:PERSONAL_YOUTUBE_PLUGIN_DLL=$null;$env:PERSONAL_YOUTUBE_CANDIDATE_DLL=$null
    $source=Join-Path $scripts ('bin/production-discovery-metadata-references-'+$(if($PublicSource){'public-a-'})+'diagnostic-results.json')
    $name=if($Upgrade){'followup-upgrade'}elseif($PublicSource){'followup-public'}else{'followup-private'}
    if(Test-Path $source){Copy-Item $source (Join-Path $out "$name-results.json") -Force}
    $deadline=[DateTime]::UtcNow.AddSeconds(15)
    do{if(-not(Get-Process EmbyServer -ErrorAction SilentlyContinue|Where-Object{$_.Path -eq $executable})){break};Start-Sleep -Milliseconds 200}while([DateTime]::UtcNow -lt $deadline)
    $stopped=-not [bool](Get-Process EmbyServer -ErrorAction SilentlyContinue|Where-Object{$_.Path -eq $executable})
    if($stopped){Remove-Item -LiteralPath $fixtureDll -ErrorAction SilentlyContinue}
    $hashes.PluginAfter=(Get-FileHash $plugin).Hash;$hashes.InstalledPlugin=(Get-FileHash (Join-Path $root 'data/plugins/Emby.YouTubePlugin.dll')).Hash
    @{ServerStopped=$stopped;BFixtureGone=-not(Test-Path $fixtureDll);
      JournalGone=-not(Test-Path (Join-Path $scripts 'bin/native-client-state.json'));
      ProfilesGone=-not(Test-Path (Join-Path $root 'data/data/youtube-personal'));
      DlnaConfig=$(if(Test-Path (Join-Path $root 'data/config/dlna.xml')){[string](Get-Content (Join-Path $root 'data/config/dlna.xml') -Raw)}else{''});
      NativeCleanup=$(if(Test-Path (Join-Path $scripts 'bin/native-client-cleanup.json')){Get-Content (Join-Path $scripts 'bin/native-client-cleanup.json') -Raw|ConvertFrom-Json});
      Commit=(git -C $repo rev-parse HEAD);Hashes=$hashes;PublicSource=[bool]$PublicSource}|ConvertTo-Json -Depth 6|Set-Content (Join-Path $out "$name-cleanup.json") -Encoding UTF8
}
