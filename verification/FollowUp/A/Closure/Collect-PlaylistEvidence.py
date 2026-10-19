"""Bind this verified increment; never declare chapter A complete from it."""
import pathlib,json,hashlib,datetime,re
HERE=pathlib.Path(__file__).resolve().parent
ROOT=HERE.parents[3]
def read(p):return json.loads(p.read_text(encoding='utf-8-sig'))
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
native=read(HERE/'PLAYLIST-WRITER-EVIDENCE.json')
worktree=pathlib.Path(native['Worktree'])
plugin=native['PluginSHA256']
evidence={}
total=0
for name in ('PLAYLIST-WRITER-EVIDENCE.json','COMPONENT-EVIDENCE.json','SCOPE-EVIDENCE.json'):
    path=HERE/name;data=read(path)
    assert data['Completed'],name
    assert data.get('PluginSHA256',data.get('ProductionDLLSHA256'))==plugin,name+' plugin'
    rows=data['Observations'];assert rows and all(r['Pass'] for r in rows),name+' controls'
    evidence[name]=dict(SHA256=digest(path),Controls=len(rows));total+=len(rows)
assert native['ArtifactReadback']['Matched']
assert all(native['Cleanup'].values())
assert all(native['ArtifactReadback'][key]['Plugin']==plugin for key in ('Before','InstalledAfter','BuildAfter'))
assert digest(worktree/'bin/Release/net6.0/Emby.YouTubePlugin.dll')==plugin
for file,sha in native['SourceSHA256'].items():
    assert digest(ROOT/file)==sha and digest(worktree/file)==sha,'changed production source '+file
assert digest(HERE/'PlaylistAudit.cs')==native['FixtureSourceSHA256']
assert digest(HERE/'Test-PlaylistContract.py')==native['RunnerSHA256']
for name in ('E-CURRENT-STALE-HARNESS-DIAGNOSTIC.json','E-BASELINE-STALE-HARNESS-DIAGNOSTIC.json'):
    d=read(HERE/name);assert not d['Completed'] and d['TestDataGone']
    evidence[name]=dict(SHA256=digest(HERE/name),Passed=False)
todo=(ROOT/'TODO.md').read_text(encoding='utf-8-sig')
section=todo.split('## A.',1)[1].split('\n## B.',1)[0]
open_items=len(re.findall(r'^- \[ \]',section,re.M))
summary=dict(VerifiedIncrementComplete=True,ChapterAComplete=False,PlaylistTODOComplete=False,
    UpdatedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),PluginSHA256=plugin,
    Worktree=str(worktree),Fixture='emby-youtube-a-playlists-20261016',LoopbackPort=18127,
    PassingControls=total,Evidence=evidence,ProductionSources=native['SourceSHA256'],
    Runners={p.name:digest(p) for p in sorted(HERE.glob('*.py'))},
    Reports={p.name:digest(p) for p in (HERE/'PLAYLIST-REPORT.md',HERE/'REPORT.md',HERE/'PLAYLIST-ROUTES.csv',ROOT/'TODO.md')},
    BuildReplaySHA256=digest(HERE/'Prepare-Worktree.ps1'),OpenChapterAItems=open_items,
    Remaining=['Legacy playlists before fix','Other media/source/write paths','Patch-loss runtime proof',
               'Native Windows runtime','Remaining full chapter A requirements in TODO.md'],
    ProductionDeploymentPerformed=False)
(HERE/'PLAYLIST-SUMMARY.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')
print(json.dumps(dict(VerifiedIncrementComplete=True,ChapterAComplete=False,PassingControls=total,OpenChapterAItems=open_items,PluginSHA256=plugin)))
