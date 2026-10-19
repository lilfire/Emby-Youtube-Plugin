"""Compare explicit Views contracts without blessing the historic failed tests."""
import pathlib,json,hashlib,datetime,re
HERE=pathlib.Path(__file__).resolve().parent;ROOT=HERE.parents[3]
def read(p):return json.loads(p.read_text(encoding='utf-8-sig'))
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
names=('VIEWS-COUNT-EVIDENCE.json','VIEWS-COUNT-BASELINE-EVIDENCE.json')
cases={};records={}
for name in names:
    d=read(HERE/name)
    assert d['Completed'] and all(r['Pass'] for r in d['Observations'])
    assert all(d['Cleanup'].values()) and d['ArtifactReadback']['Matched']
    assert digest(HERE/'Test-ViewsCounts.py')==d['ViewsRunnerSHA256']
    assert digest(HERE/'PlaylistAudit.cs')==d['FixtureSourceSHA256']
    for phase in ('Before','InstalledAfter','BuildAfter'):
        assert d['ArtifactReadback'][phase]['Plugin']==d['PluginSHA256']
    cases[name]={r['Label']:(r['Result']['TotalRecordCount'],[(i['Name'],i['CollectionType']) for i in r['Result']['Items']])
                 for r in d['Observations'] if 'explicit Views roots and count' in r['Label']}
    assert len(cases[name])==12
    records[name]=dict(SHA256=digest(HERE/name),Controls=len(d['Observations']),PluginSHA256=d['PluginSHA256'])
assert cases[names[0]]==cases[names[1]]
candidate=read(HERE/names[0]);worktree=pathlib.Path(candidate['Worktree'])
for file,sha in candidate['SourceSHA256'].items():assert digest(ROOT/file)==sha and digest(worktree/file)==sha,file
assert digest(worktree/'bin/Release/net6.0/Emby.YouTubePlugin.dll')==candidate['PluginSHA256']
assert digest(HERE.parents[1]/'FinishFive/bin/candidate/Emby.YouTubePlugin.dll')==records[names[1]]['PluginSHA256']
audit=read(HERE/'VIEWS-NATIVE-AUDIT.json')
handler=next(r for r in audit if r.get('Method')=='System.Object Emby.Api.UserLibrary.UserViewsService::Get(Emby.Api.UserLibrary.GetUserViews)')
assert handler['Hash']=='723A62E93BC41436CC15F3F4B1443DDF40A0C822BDC31C42557E2593424572AC'
assert not any('::get_StartIndex(' in i or '::get_Limit(' in i for i in handler['Instructions'])
assert any('::set_TotalRecordCount(' in i for i in handler['Instructions'])
todo=(ROOT/'TODO.md').read_text(encoding='utf-8-sig').split('## A.',1)[1].split('\n## B.',1)[0]
summary=dict(ViewsCountingExpectationResolved=True,ChapterAComplete=False,
    UpdatedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),Evidence=records,
    SameNativeRootRolesAndCounts=True,Paging='Unsupported; ignored parameters verified over actual HTTP',
    CandidateSources=candidate['SourceSHA256'],
    Files={p.name:digest(p) for p in (HERE/'Test-ViewsCounts.py',HERE/'Test-Playlists.py',HERE/'VIEWS-NATIVE-AUDIT.json',HERE/'Audit/Program.cs',HERE/'VIEWS-COUNT-REPORT.md',ROOT/'TODO.md',pathlib.Path(__file__))},
    WindowsNativeAssemblySHA256={name:digest(ROOT/'verification/WatchState/bin/emby-isolated/server/system'/name) for name in ('Emby.Api.dll','Emby.Server.Implementations.dll','MediaBrowser.Controller.dll')},
    OpenChapterAItems=len(re.findall(r'^- \[ \]',todo,re.M)),ProductionDeploymentPerformed=False)
(HERE/'VIEWS-COUNT-SUMMARY.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')
print(json.dumps({k:summary[k] for k in ('ViewsCountingExpectationResolved','ChapterAComplete','SameNativeRootRolesAndCounts','OpenChapterAItems')}))
