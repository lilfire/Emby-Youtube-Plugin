"""Bind the F62 candidate to explicit native evidence; no build or deployment."""
import pathlib,json,hashlib,datetime,subprocess
HERE=pathlib.Path(__file__).resolve().parent
WORK=pathlib.Path('C:/git/.codex-worktrees/emby-A-latency-20261019')
EXPECTED='F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A'
FIXTURE='CB1DBD87BEBE3FC2A40267AF108767B851850C497117FFBC9D1E3D7DCF61C29A'
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
def read(name):return json.loads((HERE/name).read_text(encoding='utf-8-sig'))
assert digest(WORK/'bin/Release/net6.0/Emby.YouTubePlugin.dll')==EXPECTED
assert digest(WORK/'verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll')==FIXTURE
sources=read('LATENCY-SOURCE-INPUTS.json')
assert sources['CandidateSHA256']==EXPECTED and not sources['SharedWorkspaceDifferences']
for name,value in sources['ProductionInputs'].items():
 assert digest(HERE.parents[3]/name)==digest(WORK/name)==value,name
names='CORE-DISCOVERY DISCOVERY-FACETS FOLDER-DISCOVERY VIEWS-COUNTS EPOCH-SENTINELS SIMILAR NATIVE PATCHES RECOVERY PENDING-RECOVERY PERSONMUTATION OTHERBUILD LARGE-ITEMS PLAYLIST-CONTRACT LEGACY-PLAYLISTS REFRESH-SECURITY USERDATA-SUBJECTS UNSUPPORTED-REFERENCES HOME-SETTINGS CODEC-DISCOVERY ROUTE-SURFACE PLAYLIST-HOOKS AUDIO-INITIALIZED PERSONSCALE LOAD WINDOWS-PLAYLISTS'.split()
names+=['18-WRITERS-'+r for r in ('LOGOUT','DISABLED','PROFILE')]
names+=['USERDATA-WRITER-'+a+'-'+r for a in ('FAVORITE','PLAYED','RATING') for r in ('PROFILE','LOGOUT','DISABLED')]
rows=[]
for name in names:
 file='LATENCY-'+name+'.json';e=read(file)
 assert e['Completed'] and e['Observations'] and all(o['Pass'] for o in e['Observations']),name
 rb=e['ArtifactReadback'];assert rb['Matched']
 assert all(rb[k]['Plugin']==EXPECTED and rb[k]['Fixture']==FIXTURE for k in ('Before','InstalledAfter','BuildAfter')),name
 if name=='WINDOWS-PLAYLISTS':assert e['OwnedWindowsServerStopped'] and not e.get('StopErrorType')
 else:assert e['Cleanup'] and all(v is True for v in e['Cleanup'].values()),name
 if name=='ROUTE-SURFACE':
  assert not e['ObservedForeignRows']
  assert digest(HERE/'bin/LATENCY-ROUTE-SURFACE/runtime-audit.json')==e['RuntimeAuditSHA256']
 rows.append(dict(File=file,SHA256=digest(HERE/file),Controls=len(e['Observations']),Scope=e.get('Scope'),Platform=e.get('Platform'),ReadbackMatched=True,CleanupVerified=True))
meta=read('METADATA-SCALE-LATENCY-CANDIDATE.json')
assert meta['Completed'] and all(o['Pass'] for o in meta['Observations']) and meta['ArtifactReadback']['Matched'] and all(meta['Cleanup'].values())
assert all(meta['ArtifactReadback'][k]['Plugin']==EXPECTED for k in ('Before','InstalledAfter','BuildAfter'))
rows.append(dict(File='METADATA-SCALE-LATENCY-CANDIDATE.json',SHA256=digest(HERE/'METADATA-SCALE-LATENCY-CANDIDATE.json'),Controls=len(meta['Observations']),Scope=meta.get('Scope'),ReadbackMatched=True,CleanupVerified=True))
components=[]
for name in ('LATENCY-COMPONENT.json','LATENCY-SCOPE.json'):
 e=read(name);assert e['Completed'] and all(o['Pass'] for o in e['Observations'])
 assert e.get('ProductionDLLSHA256',e.get('PluginSHA256'))==EXPECTED
 components.append(dict(File=name,SHA256=digest(HERE/name),Controls=len(e['Observations']),Scope=e['Scope']))
cleanup=read('LATENCY-WINDOWS-CLEANUP.json')
assert all(cleanup[k] is True for k in ('Decommissioned','OwnedServerStopped','TargetsGone','AuthAndJournalCopiesGone','OriginalDatabaseByteIdentical'))
diagnostics=[]
for name in ('LATENCY-AUDIO-PLAYLISTS.json','LATENCY-AUDIO-COLD.json','LATENCY-AUDIO-SQLITE-DIAGNOSTIC.json','LATENCY-AUDIO-SQLITE-EARLY-DIAGNOSTIC.json','LATENCY-AUDIO-FK-DIAGNOSTIC.json','LATENCY-AUDIO-SQL-DIAGNOSTIC.json','LATENCY-AUDIO-SQL-ARRAY-DIAGNOSTIC.json','LATENCY-PLAYLIST-CONTRACT-FIRST-FAILURE.json','LATENCY-WINDOWS-PLAYLISTS-FIRST-FAILURE.json'):
 e=read(name);assert all(e.get('Cleanup',{'retainedWindowsFailureDecommissioned':cleanup['Decommissioned']}).values())
 diagnostics.append(dict(File=name,SHA256=digest(HERE/name),Completed=e.get('Completed'),CountedAsPassingRegression=False))
manifest=dict(CandidateSHA256=EXPECTED,FixtureSHA256=FIXTURE,GeneratedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),Worktree=str(WORK),GitHead=subprocess.check_output(['git','-C',str(WORK),'rev-parse','HEAD'],text=True).strip(),WorkingTreeDirty=True,ChapterAClosed=False,Status='review-ready-local-candidate-production-approval-pending',ProductionInputs=sources['ProductionInputs'],Evidence=rows,NativeControlTotal=sum(r['Controls'] for r in rows),ComponentEvidence=components,Diagnostics=diagnostics,WindowsCleanup=dict(File='LATENCY-WINDOWS-CLEANUP.json',SHA256=digest(HERE/'LATENCY-WINDOWS-CLEANUP.json')),Limitations=['Native Audio controls require initialized native playlist infrastructure; fresh cold Audio create failures are preserved, not counted as successes. No YouTube Audio publication claim.','Windows controls use process-only .NET 8.0.31, disabled tiered compilation/PGO and 256MiB heap. Default Windows stability is not established.','Large metadata timings are isolated observations; actual Lilflix six subsecond Items measurements remain required.'],Lilflix=dict(InstalledCandidateSHA256='353EDCC71ED3F5590354B496EC3D3AAFD1ED2EE9E043DFD9C151636869B8B984',ThisCandidateApproved=False,ThisCandidateDeployed=False,AllSixWarmItemsUnderOneSecond=False))
auxiliary=('LATENCY-SOURCE-INPUTS.json','LATENCY-REPORT.md','LATENCY-ROUTE-CLOSURE.csv','LATENCY-WINDOWS-CLEANUP.json','METADATA-SCALE-COMPARISON.json','LILFLIX-LATENCY-PLAN.md','LILFLIX-LATENCY-PREFLIGHT.json','LATENCY-DEPLOYMENT-PREPARATION.json','Lilflix-LatencyInstall.py','Lilflix-LatencyPrivate.py','Transfer-LatencyCandidate.py','Run-LatencyTransfer.py','Run-Lilflix.py','Lilflix-LatencyReadback.py','Lilflix-LatencyProgress.py','SUPPORT-CONTRACT.md','ROUTE-GRAPH-EVIDENCE.json')
manifest['ReviewFiles']=[dict(File=name,SHA256=digest(HERE/name)) for name in auxiliary]
(HERE/'LATENCY-RELEASE-MANIFEST.json').write_text(json.dumps(manifest,indent=2,ensure_ascii=False),encoding='utf-8')
print(json.dumps(dict(Candidate=EXPECTED,NativeControls=manifest['NativeControlTotal'],Suites=len(rows),ComponentControls=sum(r['Controls'] for r in components))))
