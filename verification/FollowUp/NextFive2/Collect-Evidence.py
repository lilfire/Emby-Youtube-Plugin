"""Bind final candidate, source files, explicit verification scope and cleanup."""
import pathlib,json,hashlib,subprocess,datetime
HERE=pathlib.Path(__file__).resolve().parent;REPO=HERE.parents[2]
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
plugin=REPO/'bin/Release/net6.0/Emby.YouTubePlugin.dll';expected=digest(plugin)
files=['NATIVE-EVIDENCE.json','RECOVERY-EVIDENCE.json','LOAD-180-EVIDENCE.json','WINDOWS-EVIDENCE.json','COMPONENT-EVIDENCE.json','SCOPE-EVIDENCE.json','METADATA-EVIDENCE.json','KNOWN-RUNTIME.json','OTHER-BUILD-RUNTIME.json']
rows=[]
for name in files:
 data=json.loads((HERE/name).read_text(encoding='utf-8-sig'));result=data.get('Result',data)
 assert result['Completed'],name
 actual=data.get('PluginSHA256',data.get('PluginHash',data.get('ProductionDLLSHA256')))
 assert actual==expected,(name,'DLL mismatch')
 observations=result.get('Observations',[])
 assert all(row.get('Pass',row.get('Verified',row.get('IsolationPass',True))) for row in observations),name
 if 'Cleanup' in data:assert all(data['Cleanup'].values()),name
 if name=='WINDOWS-EVIDENCE.json':
  assert all(data[k] for k in ['ServerStopped','FixtureRemoved','ProfilesRemoved'])
  assert all(data['NativeCleanup'][k] for k in ['UsersGone','LibrariesGone','MediaGone'])
 for path,value in data.get('SourceSHA256',{}).items():assert digest(REPO/path)==value,(name,path)
 for path,value in data.get('TestSourceSHA256',{}).items():assert digest(REPO/path)==value,(name,path)
 for path,value in data.get('FollowUpHarnessSHA256',{}).items():
  if path=='Test-Native.py' and name=='LOAD-180-EVIDENCE.json':source=HERE.parent/'NextFive'/path
  else:source=HERE/path
  # The load runner has a different name from its referenced original harness.
  assert digest(source)==value,(name,path)
 rows.append(dict(File=name,SHA256=digest(HERE/name),Observations=len(observations),Completed=True,SameFinalDLL=True))
owned=['emby-youtube-next-five-2','emby-youtube-next-five-2-http','emby-youtube-larger-load-2','emby-youtube-larger-load-2-http','emby-youtube-publisher-recovery-2','emby-youtube-publisher-recovery-2-http','emby-youtube-nextfive2-runtime','emby-youtube-recovery-load-2','emby-youtube-recovery-load-2-http']
containers=subprocess.check_output(['docker','ps','-a','--format','{{.Names}}'],text=True).splitlines()
assert not set(owned)&set(containers)
assert not list((HERE/'bin').glob('**/coordinated-config.tar'))
source_files=[*(REPO/'src').rglob('PersonalYouTube*.cs'),REPO/'TODO.md',REPO/'verification/PersonalChannels/DiscoverySeed.cs',REPO/'verification/PersonalChannels/DiscoveryMove.cs',REPO/'verification/PersonalChannels/RecoveryPublish.cs',REPO/'verification/PersonalChannels/NativeListWriteGate.cs',REPO/'verification/FollowUp/PrivateInventory/Program.cs']
source_files += [p for p in HERE.rglob('*') if p.is_file() and p.suffix in ('.cs','.csproj','.py','.ps1','.md') and not {'bin','obj','__pycache__'}&set(p.relative_to(HERE).parts)]
summary=dict(Completed=True,DateUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),SourceCommit=subprocess.check_output(['git','rev-parse','HEAD'],cwd=REPO,text=True).strip(),DirtyWorkingCopy=True,PluginSHA256=expected,EmbyVersion='4.10.1.0',Platforms=['Windows x64','Linux x64'],Evidence=rows,FinalSourceSHA256={str(p.relative_to(REPO)):digest(p) for p in source_files},OwnedContainersGone=True,SensitiveArchivesGone=True,Deployment='Not installed on Lilflix',Limitations=['Availability failures remain; no general sub-second guarantee','Other builds not granted native support','Lilflix private test not separately agreed','Remaining metadata/Credits and recommendation/cache families unverified'])
(HERE/'SUMMARY.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')
print('Verified',len(rows),'final evidence files; source and DLL hashes agree; owned containers and backup archives absent.')
