"""Close A only against explicit approval and completed actual production proof."""
import pathlib,json,hashlib,datetime
HERE=pathlib.Path(__file__).resolve().parent
EXPECTED='F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A'
def read(name):return json.loads((HERE/name).read_text(encoding='utf-8-sig'))
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
local=read('LATENCY-RELEASE-MANIFEST.json');assert local['CandidateSHA256']==EXPECTED
for row in local['Evidence']+local['ComponentEvidence']+local['ReviewFiles']+local['Diagnostics']:
 assert digest(HERE/row['File'])==row['SHA256'],row['File']
for name,value in local['ProductionInputs'].items():assert digest(HERE.parents[3]/name)==value,name
names=('APPROVAL','TRANSFER','STAGE','INSTALL-START','INSTALL-STATUS','INSTALL-READBACK','PRIVATE-BEGIN','PRIVATE-POLL','PRIVATE-COLD','PRIVATE-EVIDENCE','PRIVATE-CLEANUP','FINAL-READBACK')
paths={name:'LILFLIX-LATENCY-'+name+'.json' for name in names}
for name in ('PRIVATE-BEGIN','PRIVATE-POLL','PRIVATE-COLD','PRIVATE-EVIDENCE','PRIVATE-CLEANUP'):
 paths[name]='LILFLIX-LATENCY-STAGED-'+name.removeprefix('PRIVATE-')+'.json'
paths['FINAL-READBACK']='LILFLIX-LATENCY-STAGED-FINAL-READBACK.json'
receipts={name:read(file) for name,file in paths.items()}
staged_approval=read('LILFLIX-LATENCY-STAGED-APPROVAL.json');assert staged_approval['Approved'] and staged_approval['CandidateSHA256']==EXPECTED and staged_approval['AutomaticJobRetries'] is False
started_b=read('LILFLIX-LATENCY-STAGED-START-B.json');assert started_b['BFirstJobStarted'] and started_b['ACompletedBeforeB'] and started_b['MinimumPauseSeconds']>=60 and started_b['NoJobRetry']
preparation=read('LATENCY-STAGED-PREPARATION.json')
for name,value in preparation['Files'].items():assert digest(HERE/name)==value,name
executed_source=hashlib.sha256((HERE/'Lilflix-LatencyStaged.py').read_text(encoding='utf-8').encode()).hexdigest().upper()
assert started_b['OperationSourceSHA256']==executed_source
assert all(receipts[name]['OperationSourceSHA256']==executed_source for name in ('PRIVATE-BEGIN','PRIVATE-POLL','PRIVATE-COLD','PRIVATE-EVIDENCE','PRIVATE-CLEANUP'))
extra=['LILFLIX-LATENCY-STAGED-APPROVAL.json','LILFLIX-LATENCY-STAGED-START-B.json','LILFLIX-LATENCY-STAGED-PLAN.md','LATENCY-STAGED-PREPARATION.json']
for suffix in ('BEFORE-BEGIN','BEFORE-B','BEFORE-COLD','BEFORE-WARM'):
 name='LILFLIX-LATENCY-STAGED-QUIET-'+suffix+'.json';assert read(name)['QuietPrecondition'];extra.append(name)
first_outcome=read('LILFLIX-LATENCY-FIRST-OUTCOME.json');assert first_outcome['ChapterAClosed'] is False and first_outcome['FirstF62RunAllSixWarmItemsUnderOneSecond'] is False
assert not (HERE/'LILFLIX-LATENCY-RECHECK-EVIDENCE.json').exists() and not (HERE/'LILFLIX-LATENCY-RECHECK-COLD.json').exists()
aborted=read('LILFLIX-LATENCY-RECHECK-POLL.json');assert next(j for j in aborted['Jobs'] if j['Actor']=='b')['State']=='Failed'
aborted_cleanup=read('LILFLIX-LATENCY-RECHECK-CLEANUP.json');assert aborted_cleanup['TestAccountsRemoved']==2 and aborted_cleanup['SensitiveRunStateRemoved']
extra+=['LILFLIX-LATENCY-FIRST-OUTCOME.json','LILFLIX-LATENCY-RECHECK-APPROVAL.json','LILFLIX-LATENCY-RECHECK-POLL.json','LILFLIX-LATENCY-RECHECK-CLEANUP.json','LILFLIX-LATENCY-RECHECK-FINAL-READBACK.json']
a=receipts['APPROVAL'];assert a['Approved'] and a['CandidateSHA256']==EXPECTED
t=receipts['TRANSFER'];assert t['Transferred'] and t['SHA256']==EXPECTED
s=receipts['STAGE'];assert s['CandidateSHA256']==EXPECTED and s['PreviousPluginSHA256']=='353EDCC71ED3F5590354B496EC3D3AAFD1ED2EE9E043DFD9C151636869B8B984'
i=receipts['INSTALL-STATUS'];assert i['Completed'] and i['BackupVerified'] and i['ConfigurationByteIdentical'] and i['PluginSHA256']==EXPECTED
r=receipts['INSTALL-READBACK'];assert r['InstalledSHA256']==EXPECTED and all(r[k] for k in ('PluginPermissionsMatchOriginal','SameContainer','ServerRunning','BackupRetained'))
p=receipts['PRIVATE-EVIDENCE'];assert p['PluginSHA256'].upper()==EXPECTED and p['AllPrivateControlsPassed'] and all(x['Pass'] for x in p['Checks'])
timings=[x for x in p['Checks'] if x['Route']=='Items?Limit=12']
assert len(timings)==6 and all(x['Status']==200 and x['Milliseconds']<1000 and x['UnderOneSecond'] for x in timings),'Actual six-call latency requirement remains open'
assert p['AllItemsUnderOneSecond']
jobs=receipts['PRIVATE-POLL']['Jobs'];assert len(jobs)==2 and all(j['State']=='Ready' and 1<=j['CompletedVideos']<=2 for j in jobs)
c=receipts['PRIVATE-CLEANUP'];assert c['TestAccountsRemoved']==2 and all(c[k] for k in ('TestLibrariesRemoved','PrivateMediaAndBufferFilesRemoved','RetiredPrivateReferencesDenied','SensitiveRunStateRemoved','AuthorityTombstonesRetained'))
f=receipts['FINAL-READBACK'];assert f['PluginSHA256']==EXPECTED and all(f[k] for k in ('ServerRunning','CreationInstalled','ReferencesInstalled','ListsInstalled','SourceBarrierInstalled','WorkerRunning'))
result=dict(ChapterAClosed=True,CandidateSHA256=EXPECTED,GeneratedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),LocalReviewManifest=dict(File='LATENCY-RELEASE-MANIFEST.json',SHA256=digest(HERE/'LATENCY-RELEASE-MANIFEST.json')),LocalNativeObservations=local['NativeControlTotal'],ComponentAndStorageObservations=sum(r['Controls'] for r in local['ComponentEvidence']),ActualWarmItemsMilliseconds=[r['Milliseconds'] for r in timings],ActualWarmHttpMilliseconds=[r['HttpMilliseconds'] for r in timings],FirstColdItemsMilliseconds=receipts['PRIVATE-COLD']['Milliseconds'],ActualGoogleVideosPerOwner=[j['CompletedVideos'] for j in jobs],AllPrivateControlsPassed=True,FullStoppedBackupVerified=True,ProductionCleanupVerified=True,Evidence=[dict(File='LILFLIX-LATENCY-'+name+'.json',SHA256=digest(HERE/('LILFLIX-LATENCY-'+name+'.json'))) for name in names],Scope='Chapter A supported contract and actual bounded production latency requirement only. Audio/Windows qualifications remain as documented; no broad alpha or other chapter approval.')
result['Evidence']=[dict(File=file,SHA256=digest(HERE/file)) for file in list(paths.values())+extra]
result['PreviousTrials']=dict(FirstF62RunFiveOfSixPassed=True,FirstFailureMilliseconds=1271.87,SeparateRecheckAbortedBeforeItems=True,FailuresPreserved=True,FinalTrialProtocol='A Ready, at least 60 seconds before B first job, no job retry, quiet host preconditions')
result['StorageIncident']=dict(ResolvedHardwareFault=False,NoStorageOrDockerSettingsChanged=True,Report='LILFLIX-LATENCY-STORAGE-INCIDENT.md',Evidence=[dict(File=name,SHA256=digest(HERE/name)) for name in ('LILFLIX-LATENCY-STORAGE-INCIDENT.md','LILFLIX-LATENCY-STARTUP-DIAGNOSTIC.json','LILFLIX-LATENCY-HOST-DIAGNOSTIC.json','LILFLIX-LATENCY-STORAGE-DIAGNOSTIC.json','LILFLIX-LATENCY-DISK-HEALTH.json','LILFLIX-LATENCY-DISK-PROGRESS.json')])
retry=read('LILFLIX-LATENCY-PRIVATE-B-RETRY.json');assert retry['SeparateRetryStarted'] and retry['FirstAttemptFailed'] and retry['FirstAttemptCompletedVideos']==0 and retry['SameAccounts'] and retry['SameChannel'] and retry['UnchangedMaxVideosPerOwner']==2 and retry['NoItemsTimingsYet']
first=read('LILFLIX-LATENCY-PRIVATE-FIRST-POLL-FAILURE.json');assert next(j for j in first['Jobs'] if j['Actor']=='b')['State']=='Failed'
result['HistoricalFirstRunPublicationRetry']=dict(FirstBJobFailed=True,CountedFirstFailureAsSuccess=False,SeparateRetrySameAccountAndChannel=True,TimingsOnlyAfterBothReady=True,Evidence=[dict(File=name,SHA256=digest(HERE/name)) for name in ('LILFLIX-LATENCY-PRIVATE-FIRST-POLL-FAILURE.json','LILFLIX-LATENCY-PRIVATE-FAILURE.json','LILFLIX-LATENCY-PRIVATE-B-RETRY.json','Lilflix-LatencyRetryB.py')])
(HERE/'A-CLOSURE-FINAL-MANIFEST.json').write_text(json.dumps(result,indent=2,ensure_ascii=False),encoding='utf-8')
print(json.dumps(result,ensure_ascii=False))
