"""Verify one candidate across upgrade, native regression and component evidence."""
import pathlib,json,hashlib,datetime,re
HERE=pathlib.Path(__file__).resolve().parent
ROOT=HERE.parents[3]
def read(p):return json.loads(p.read_text(encoding='utf-8-sig'))
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
names=('LEGACY-ADMIN-BOUND-EVIDENCE.json','PLAYLIST-LEGACY-REGRESSION-EVIDENCE.json',
       'LEGACY-COMPONENT-EVIDENCE.json','LEGACY-SCOPE-EVIDENCE.json')
native=read(HERE/names[0]);plugin=native['PluginSHA256'];worktree=pathlib.Path(native['Worktree'])
records={};total=0
for name in names:
    data=read(HERE/name)
    assert data['Completed'] and data['Observations'] and all(r['Pass'] for r in data['Observations']),name
    assert data.get('PluginSHA256',data.get('ProductionDLLSHA256'))==plugin,name
    if 'ArtifactReadback' in data:
        assert data['ArtifactReadback']['Matched'] and all(data['Cleanup'].values()),name
        for phase in ('Before','InstalledAfter','BuildAfter'):
            assert data['ArtifactReadback'][phase]['Plugin']==plugin,name
        for file,sha in data['SourceSHA256'].items():
            assert digest(ROOT/file)==sha and digest(worktree/file)==sha,file
        assert digest(HERE/'PlaylistAudit.cs')==data['FixtureSourceSHA256'],name
    records[name]=dict(SHA256=digest(HERE/name),Controls=len(data['Observations']))
    total+=len(data['Observations'])
assert digest(worktree/'bin/Release/net6.0/Emby.YouTubePlugin.dll')==plugin
assert digest(HERE/'Test-LegacyPlaylists.py')==native['LegacyRunnerSHA256']
regression=read(HERE/names[1])
assert digest(HERE/'Test-PlaylistContract.py')==regression['RunnerSHA256']
assert native['ArtifactReadback']['Before']==regression['ArtifactReadback']['Before']
assert read(HERE/names[2])['TestDataGone']
todo=(ROOT/'TODO.md').read_text(encoding='utf-8-sig').split('## A.',1)[1].split('\n## B.',1)[0]
summary=dict(VerifiedIncrementComplete=True,ChapterAComplete=False,PlaylistTODOComplete=False,
    UpdatedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),PluginSHA256=plugin,
    PassingControls=total,NativeControls=sum(records[name]['Controls'] for name in names[:2]),
    Evidence=records,ProductionSources=native['SourceSHA256'],
    Runners={p.name:digest(p) for p in (HERE/'Test-LegacyPlaylists.py',HERE/'Test-Playlists.py',HERE/'Test-PlaylistContract.py',HERE/'PlaylistAudit.cs',pathlib.Path(__file__))},
    Reports={p.name:digest(p) for p in (HERE/'LEGACY-REPORT.md',HERE/'REPORT.md',ROOT/'TODO.md')},
    OpenChapterAItems=len(re.findall(r'^- \[ \]',todo,re.M)),ProductionDeploymentPerformed=False,
    Remaining=['Legacy history absent before first classification','Availability during native metadata writes',
               'Other media and source/write paths','Patch-loss runtime proof','Native Windows runtime',
               'Remaining full chapter A requirements in TODO.md'])
(HERE/'LEGACY-SUMMARY.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')
print(json.dumps({k:summary[k] for k in ('VerifiedIncrementComplete','ChapterAComplete','PassingControls','NativeControls','OpenChapterAItems','PluginSHA256')}))
