"""Read back exact candidate evidence; failures remain failures in the summary."""
import collections,hashlib,json,pathlib,subprocess
HERE=pathlib.Path(__file__).resolve().parent
REPO=HERE.parents[2]
def read(name):return json.loads((HERE/name).read_text(encoding='utf-8-sig'))
def sha(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
dll=sha(REPO/'bin/Release/net6.0/Emby.YouTubePlugin.dll')
baseline=read('BASELINE-EVIDENCE.json');windows=read('WINDOWS-EVIDENCE.json');components=read('COMPONENT-EVIDENCE.json')
runtime=[read(x) for x in ('KNOWN-RUNTIME.json','OTHER-BUILD-RUNTIME.json')]
assert baseline['Completed'] and all(row['Pass'] for row in baseline['Observations'])
assert windows['Result']['Completed'] and windows['ServerStopped'] and windows['ProfilesRemoved'] and windows['FixtureRemoved']
assert all(windows['NativeCleanup'][x] for x in ('MediaGone','UsersGone','LibrariesGone','FixtureGone'))
assert components['Completed'] and components['TestDataGone'] and all(row['Pass'] for row in components['Observations'])
assert all(x['Completed'] and all(r['Pass'] for r in x['Observations']) for x in runtime)
assert dll==baseline['PluginSHA256']==windows['PluginHash']==windows['NativePluginHash']==components['ProductionDLLSHA256']
assert all(x['PluginSHA256']==dll for x in runtime)
for name in ('BASELINE-EVIDENCE.json','SUSTAINED-EVIDENCE.json','OTHER-BUILD-NATIVE-EVIDENCE.json'):
    artifact=read(name)
    assert artifact['Completed'] and artifact['PluginSHA256']==dll
    assert all(sha(REPO/key)==value for key,value in artifact.get('SourceSHA256',{}).items())

exports={}
for path in sorted(HERE.glob('*EVIDENCE.json')):
    item=read(path.name)
    assert item.get('Cleanup',baseline['Cleanup']) and all(item.get('Cleanup',baseline['Cleanup']).values())
    exports[path.name]=dict(SHA256=sha(path),Completed=item.get('Completed',item.get('Result',{}).get('Completed')),Observations=len(item.get('Observations',item.get('Result',{}).get('Observations',[]))))
names=subprocess.check_output(['docker','ps','-a','--format','{{.Names}}'],text=True).splitlines()
assert not any(x.startswith(('emby-youtube-next-five','emby-youtube-nextfive-')) for x in names)
assert not (HERE/'bin/native/coordinated-config.tar').exists()
source=[REPO/'src/Emby/Discovery/PersonalYouTubeItemListGate.cs',REPO/'src/Emby/Native/PersonalYouTubeNativeSourceBarrier.cs',*sorted(HERE.glob('*.py')),*sorted(HERE.glob('*.ps1')),REPO/'verification/PersonalChannels/NextFiveSeed.cs',REPO/'verification/PersonalChannels/NextFiveSeedSwap.cs',*sorted((HERE/'Audit').glob('*.*')),*sorted((HERE/'Runtime').glob('*.*'))]
summary=dict(PluginSHA256=dll,GitHead=subprocess.check_output(['git','rev-parse','HEAD'],cwd=REPO,text=True).strip(),CleanRelease=False,CandidateApproved=False,
    TodoResults={'1':'Partial: contract conflicts/restore tested; recovery and sustained publication still open','2':'Measurements extended; 404 and publication timeout are unresolved','3':'Awaiting separately agreed Lilflix test; production untouched','4':'Complete within stated scope: full service stop, with downtime','5':'Fixed/tested for native Movie seeds through seven aliases; music artist/album seeds unsupported'},
    Baseline=dict(Observations=len(baseline['Observations']),AvailabilityFailures=baseline['AvailabilityFailures']),WindowsNativeObservations=len(windows['Result']['Observations']),ComponentChecks=len(components['Observations']),RuntimeChecks=sum(len(x['Observations']) for x in runtime),
    RuntimeEvidence={name:dict(SHA256=sha(HERE/name),NativeVersion=read(name)['NativeVersion']) for name in ('KNOWN-RUNTIME.json','OTHER-BUILD-RUNTIME.json')},
    Evidence=exports,FinalSourceSHA256={str(p.relative_to(REPO)):sha(p) for p in source if p.is_file()},
    HarnessBinding='Baseline artifacts precede extended load/diagnostic harness revisions in this session; final harness hash does not retroactively attest those revisions. Production DLL and recorded production source hashes match.',
    Cleanup=dict(TaskContainersGone=True,SensitiveBackupGone=True,WindowsServerStopped=windows['ServerStopped']))
(HERE/'SUMMARY.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')
print(json.dumps(dict(PluginSHA256=dll,WindowsChecks=summary['WindowsNativeObservations'],ComponentChecks=summary['ComponentChecks'],RuntimeChecks=summary['RuntimeChecks'],Cleanup=summary['Cleanup'])))
