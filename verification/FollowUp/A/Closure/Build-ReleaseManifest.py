"""Fail-closed isolated and approved deployment evidence for one frozen DLL."""
import pathlib,json,hashlib,datetime,subprocess
HERE=pathlib.Path(__file__).resolve().parent
WORKTREE=pathlib.Path('C:/git/.codex-worktrees/emby-A-closure-20261016')
ROOT=HERE.parents[3]
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
plugin=WORKTREE/'bin/Release/net6.0/Emby.YouTubePlugin.dll'
candidate=digest(plugin)
expected='353EDCC71ED3F5590354B496EC3D3AAFD1ED2EE9E043DFD9C151636869B8B984'
assert candidate==expected,'Candidate changed; evidence must be replayed'
files=[
 'RELEASE-NATIVE','RELEASE-PATCHES','RELEASE-RECOVERY','RELEASE-PENDING-RECOVERY',
 'RELEASE-PERSONMUTATION','RELEASE-OTHERBUILD','RELEASE-LARGE-ITEMS',
 'RELEASE-PERSONSCALE','RELEASE-LOAD','RELEASE-PLAYLIST-CONTRACT','RELEASE-LEGACY-PLAYLISTS',
 'RELEASE-REFRESH-SECURITY','RELEASE-USERDATA-SUBJECTS','RELEASE-EPOCH-SENTINELS',
 'RELEASE-VIEWS-COUNTS','RELEASE-FOLDER-DISCOVERY','AUDIO-CREATE-READBACK','AUDIO-COLD-CREATE-DIAGNOSTIC',
 'FINAL-18-WRITERS-LOGOUT','FINAL-18-WRITERS-DISABLED','FINAL-18-WRITERS-PROFILE',
 'UNSUPPORTED-REFERENCES-VALID-PUBLIC','HOME-SETTINGS-SUBJECTS','EXTENDED-CODEC-DISCOVERY',
 'RELEASE-DISCOVERY-FACETS','RELEASE-CORE-DISCOVERY','RELEASE-SIMILAR','RELEASE-ROUTE-SURFACE','RELEASE-PLAYLIST-HOOKS',
 'RELEASE-WINDOWS-PLAYLISTS',
]
files.extend('RELEASE-USERDATA-WRITER-'+a+'-'+r for a in ('FAVORITE','PLAYED','RATING') for r in ('PROFILE','LOGOUT','DISABLED'))
rows=[]
for stem in files:
    path=HERE/(stem+'.json');e=json.loads(path.read_text(encoding='utf-8-sig'))
    assert e.get('Completed') is True,stem+' incomplete'
    observations=e['Observations']
    assert observations and all(o.get('Pass') is True for o in observations),stem+' failed observations'
    readback=e['ArtifactReadback']
    assert readback['Matched'] is True,stem+' readback mismatch'
    assert all(readback[key]['Plugin']==candidate for key in ('Before','InstalledAfter','BuildAfter')),stem+' other DLL'
    if stem!='RELEASE-WINDOWS-PLAYLISTS':
        cleanup=e['Cleanup'];assert cleanup and all(v is True for v in cleanup.values()),stem+' cleanup failed'
    else:
        assert not e.get('StopErrorType'),stem+' Windows stop failed'
        assert e.get('OwnedWindowsServerStopped') is True,stem+' Windows server still running'
    if stem=='RELEASE-ROUTE-SURFACE':
        assert not e['ObservedForeignRows'],'Foreign route surface content remains'
        assert digest(HERE/'bin/RELEASE-ROUTE-SURFACE/runtime-audit.json')==e['RuntimeAuditSHA256'],'Runtime alias audit changed'
    rows.append(dict(File=path.name,SHA256=digest(path),Controls=len(observations),Platform=e.get('Platform'),ServerVersion=e.get('ServerVersion','4.10.1.0'),Scope=e.get('Scope'),ReadbackMatched=True,Cleanup=e.get('Cleanup',{'OwnedWindowsServerStopped':True}),FinishedUTC=e.get('FinishedUTC')))
# Ensure the shared review sources are exactly those built and tested. Never
# update the shared workspace's bin/obj to obtain this comparison.
sources={}
for path in sorted((WORKTREE/'src').rglob('*.cs')):
    assert (ROOT/path.relative_to(WORKTREE)).read_bytes()==path.read_bytes(),'Shared review source differs: '+path.name
    sources[path.relative_to(WORKTREE).as_posix()]=digest(path)
components=[]
for stem in ('RELEASE-COMPONENT','RELEASE-SCOPE'):
    path=HERE/(stem+'.json');e=json.loads(path.read_text(encoding='utf-8-sig'))
    assert e['Completed'] and all(o['Pass'] for o in e['Observations']),stem+' failed'
    assert e.get('ProductionDLLSHA256',e.get('PluginSHA256'))==candidate,stem+' other DLL'
    components.append(dict(File=path.name,SHA256=digest(path),Controls=len(e['Observations']),Scope=e['Scope']))
windows_cleanup_path=HERE/'WINDOWS-RELEASE-CLEANUP.json'
windows_cleanup=json.loads(windows_cleanup_path.read_text(encoding='utf-8-sig'))
assert all(windows_cleanup.get(k) is True for k in ('Decommissioned','OwnedServerStopped','TargetsGone','AuthAndJournalCopiesGone','OriginalDatabaseByteIdentical')),'Windows cleanup incomplete'
production_names=('LILFLIX-CANDIDATE-APPROVAL','LILFLIX-CANDIDATE-TRANSFER','LILFLIX-CANDIDATE-STAGE','LILFLIX-CANDIDATE-INSTALL-START','LILFLIX-CANDIDATE-INSTALL-STATUS','LILFLIX-CANDIDATE-INSTALL-READBACK','LILFLIX-CANDIDATE-FINAL-READBACK','LILFLIX-CANDIDATE-PRIVATE-BEGIN','LILFLIX-CANDIDATE-PRIVATE-POLL','LILFLIX-CANDIDATE-PRIVATE-COLD','LILFLIX-CANDIDATE-PRIVATE-EVIDENCE','LILFLIX-CANDIDATE-PRIVATE-CLEANUP')
production={name:json.loads((HERE/(name+'.json')).read_text(encoding='utf-8-sig')) for name in production_names}
assert production['LILFLIX-CANDIDATE-APPROVAL']['Approved'] and production['LILFLIX-CANDIDATE-APPROVAL']['CandidateSHA256']==candidate
install=production['LILFLIX-CANDIDATE-INSTALL-STATUS']
assert install['Completed'] and install['BackupVerified'] and install['ConfigurationByteIdentical'] and install['PluginSHA256']==candidate
readback=production['LILFLIX-CANDIDATE-INSTALL-READBACK']
assert all(readback[k] for k in ('PluginPermissionsMatchOriginal','SameContainer','ServerRunning','BackupRetained')) and readback['InstalledSHA256']==candidate
final=production['LILFLIX-CANDIDATE-FINAL-READBACK']
assert final['PluginSHA256']==candidate and all(final[k] for k in ('ServerRunning','CreationInstalled','ReferencesInstalled','ListsInstalled','SourceBarrierInstalled','WorkerRunning'))
private=production['LILFLIX-CANDIDATE-PRIVATE-EVIDENCE']
assert private['PluginSHA256'].upper()==candidate and private['AllPrivateControlsPassed']
timings=[r for r in private['Checks'] if r['Route']=='Items?Limit=12']
assert len(timings)==6 and all(r['Pass'] and r['Status']==200 for r in timings)
latency_passed=all(r['Milliseconds']<1000 for r in timings)
assert private['AllItemsUnderOneSecond']==latency_passed,'Latency summary contradicts samples'
jobs=production['LILFLIX-CANDIDATE-PRIVATE-POLL']['Jobs']
assert len(jobs)==2 and all(j['State']=='Ready' and 1<=j['CompletedVideos']<=2 for j in jobs)
cleanup=production['LILFLIX-CANDIDATE-PRIVATE-CLEANUP']
assert cleanup['TestAccountsRemoved']==2 and all(cleanup[k] for k in ('TestLibrariesRemoved','PrivateMediaAndBufferFilesRemoved','RetiredPrivateReferencesDenied','SensitiveRunStateRemoved','AuthorityTombstonesRetained'))
manifest=dict(
    CandidateSHA256=candidate,FixtureSHA256=digest(WORKTREE/'verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll'),
    Worktree=str(WORKTREE),GitHead=subprocess.check_output(['git','-C',str(WORKTREE),'rev-parse','HEAD'],text=True).strip(),WorkingTreeDirty=bool(subprocess.check_output(['git','-C',str(WORKTREE),'status','--porcelain'],text=True).strip()),
    GeneratedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),
    Purpose='Frozen DLL: isolated controls and explicitly approved bounded Lilflix deployment/test. Latency failure remains open; not broad alpha approval.',
    ChapterAClosed=latency_passed,
    Sources=sources,Evidence=rows,NativeControlTotal=sum(r['Controls'] for r in rows),ComponentEvidence=components,
    RouteClosureSHA256=digest(HERE/'ROUTE-CLOSURE.csv'),SupportContractSHA256=digest(HERE/'SUPPORT-CONTRACT.md'),
    NativeRouteGraphEvidenceSHA256=digest(HERE/'ROUTE-GRAPH-EVIDENCE.json'),WindowsCleanup=dict(File=windows_cleanup_path.name,SHA256=digest(windows_cleanup_path),ReadbackVerified=True),
    Lilflix=dict(DeployedCandidate=True,Approved=True,BackupVerified=True,PrivateControlsPassed=True,AllSixWarmItemsUnderOneSecond=latency_passed,WarmItemsMilliseconds=[r['Milliseconds'] for r in timings],FirstItemsMilliseconds=production['LILFLIX-CANDIDATE-PRIVATE-COLD']['Milliseconds'],CleanupVerified=True,Required=None if latency_passed else 'Resolve actual warm Items latency and obtain six subsecond measurements in a separately agreed bounded production test.',Evidence=[dict(File=name+'.json',SHA256=digest(HERE/(name+'.json'))) for name in production_names]))
(HERE/'RELEASE-MANIFEST.json').write_text(json.dumps(manifest,indent=2,ensure_ascii=False),encoding='utf-8')
print(json.dumps(dict(Candidate=candidate,NativeControls=manifest['NativeControlTotal'],Suites=len(rows))))
