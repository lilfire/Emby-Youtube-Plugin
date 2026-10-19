"""Bounded approved deployment through stored HA SSH. No credential output."""
import pathlib,json,subprocess,hashlib,urllib.request,datetime,os,shutil
root=pathlib.Path(TASK_ROOT);base=TASK_BASE;mode=TASK_MODE
expected='8BB3D115A4CD629D41CDA251FDAE34954CF92F66B6B2B8720D2CB01D634C0103'
work=pathlib.Path('/tmp/emby-youtube-finish-five-hints-deploy-20261015')
purpose='emby-youtube-finish-five-hints-approved-deployment'
if work.exists():assert (work/'purpose').read_text()==purpose
else:work.mkdir(mode=0o700);(work/'purpose').write_text(purpose)
statefile=work/'state.json'
WORKER=r'''
import pathlib,json,subprocess,hashlib,datetime,time,sqlite3,os,shutil
root=pathlib.Path(ROOT);work=pathlib.Path(WORK);statefile=work/'state.json'
state=json.loads(statefile.read_text());installed=False;stopped=False;verified=False;backup=None
def save(stage,**values):
 state.update(Stage=stage,UpdatedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),**values)
 temporary=statefile.with_suffix('.tmp');temporary.write_text(json.dumps(state));temporary.chmod(0o600);temporary.replace(statefile)
def run(args):return subprocess.run(args,check=True,stdout=subprocess.PIPE,stderr=subprocess.PIPE,text=True).stdout.strip()
def digest(path):
 h=hashlib.sha256()
 with open(path,'rb') as f:
  for chunk in iter(lambda:f.read(1024*1024),b''):h.update(chunk)
 return h.hexdigest().upper()
def status():
 db=sqlite3.connect('file:'+str(root/'data/authentication.db')+'?mode=ro',uri=True)
 tokens=[r[0] for r in db.execute('select AccessToken from Tokens_2 where IsActive=1 order by DateLastActivityInt desc limit 50')];db.close()
 for token in tokens:
  r=subprocess.run(['docker','exec','emby_backup','curl','-sS','--max-time','2','-H','X-Emby-Token: '+token,'-w','\n%{http_code}',BASE+'YouTubePlugin/PersonalServerStatus'],capture_output=True,text=True,timeout=4)
  if '\n' not in r.stdout:continue
  body,code=r.stdout.rsplit('\n',1)
  if code=='200':return json.loads(body)
 return None
try:
 save('Preflight')
 identity=json.loads(run(['docker','inspect','emby_backup']))[0]
 assert identity['Id']==state['ContainerId'] and identity['State']['Running']
 assert any(m['Destination']=='/config' and pathlib.Path(m['Source']).resolve()==root.resolve() for m in identity['Mounts'])
 assert not any(m['Destination'].startswith('/config/') for m in identity['Mounts']),'Nested config mount requires coordinated snapshot'
 assert digest(root/'plugins/Emby.YouTubePlugin.dll')==state['PreviousPluginSHA256']
 assert digest(work/'candidate.dll')==EXPECTED
 for relative in ['data/library.db','data/users.db','data/authentication.db','data/youtube-personal']:
  assert (root/relative).resolve().is_relative_to(root.resolve()),'Authority outside coordinated snapshot'
 for entry in (root/'data/youtube-personal').rglob('*'):
  if entry.is_symlink():assert entry.resolve().is_relative_to(root.resolve()),'External private data requires coordinated snapshot'
 assert not (root/'plugins/Emby.YouTubePlugin.dll').is_symlink()
 size=int(run(['du','-sb',str(root)]).split()[0]);assert shutil.disk_usage(root).free>size*3
 stamp=datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%SZ')
 backup=root.parent/'youtube-finish-five-backups'/stamp;backup.mkdir(parents=True,mode=0o700,exist_ok=False)
 backup.parent.chmod(0o700)
 xml=root/'plugins/configurations/Emby.YouTubePlugin.xml';xmlhash=digest(xml)
 save('Stopping',BackupDirectory=str(backup),ConfigBytes=size)
 run(['docker','stop','--time','30','emby_backup']);stopped=True
 assert not json.loads(run(['docker','inspect','emby_backup']))[0]['State']['Running']
 save('BackingUp')
 archive=backup/'config.tar'
 run(['tar','--acls','--xattrs','--exclude=./youtube-alpha-backups','-cf',str(archive),'-C',str(root),'.']);archive.chmod(0o600)
 save('VerifyingBackup')
 run(['tar','--acls','--xattrs','-df',str(archive),'-C',str(root)])
 verified=True
 save('BackupVerified',BackupVerified=True,BackupBytes=archive.stat().st_size,PreviousPluginSHA256=digest(root/'plugins/Emby.YouTubePlugin.dll'))
 shutil.copy2(root/'plugins/Emby.YouTubePlugin.dll',backup/'previous-plugin.dll')
 (work/'candidate.dll').chmod((root/'plugins/Emby.YouTubePlugin.dll').stat().st_mode & 0o7777)
 installed=True
 shutil.copy2(work/'candidate.dll',root/'plugins/Emby.YouTubePlugin.dll')
 assert digest(root/'plugins/Emby.YouTubePlugin.dll')==EXPECTED
 save('Starting',PluginHashReadback=True)
 run(['docker','start','emby_backup']);stopped=False
 deadline=time.monotonic()+120;ready=None
 while time.monotonic()<deadline:
  try:
   ready=status()
   if ready and all(ready[k]['Installed'] for k in ['Creation','References','Lists']) and ready['Lists'].get('SourceBarrierInstalled') and ready.get('WorkerRunning'):break
  except (OSError,ValueError,subprocess.SubprocessError):pass
  time.sleep(1)
 else:raise RuntimeError('Native gate startup check failed')
 assert digest(xml)==xmlhash,'Plugin configuration changed'
 assert digest(root/'plugins/Emby.YouTubePlugin.dll')==EXPECTED
 save('Complete',Completed=True,PluginSHA256=EXPECTED,ConfigurationByteIdentical=True,CreationInstalled=ready['Creation']['Installed'],ReferencesInstalled=ready['References']['Installed'],Lists=ready['Lists'],WorkerRunning=ready['WorkerRunning'],MediaToolsAvailable=ready.get('MediaToolsAvailable'))
except BaseException as error:
 save('Failed',Completed=False,ErrorType=type(error).__name__,BackupVerified=verified)
 try:
  if installed:
   assert verified and backup
   run(['docker','stop','--time','30','emby_backup']);stopped=True
   failed=root.with_name('config.failed-finish-five-'+datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%SZ'))
   assert not failed.exists() and failed.parent.resolve()==root.parent.resolve()
   root.rename(failed);root.mkdir()
   run(['tar','--acls','--xattrs','--same-owner','--same-permissions','-xf',str(backup/'config.tar'),'-C',str(root)])
   run(['tar','--acls','--xattrs','-df',str(backup/'config.tar'),'-C',str(root)])
   save('RestoredSnapshot',RollbackVerified=True,FailedConfigRetained=str(failed))
  if stopped:run(['docker','start','emby_backup'])
  save('RolledBack' if installed else 'OriginalRestarted',RollbackVerified=bool(installed and verified),Completed=False,ErrorType=type(error).__name__)
 except BaseException as rollback:
  save('RollbackFailed',Completed=False,ErrorType=type(error).__name__,RollbackErrorType=type(rollback).__name__)
'''
if mode=='stage':
 identity=json.loads(subprocess.check_output(['docker','inspect','emby_backup']))[0]
 assert identity['State']['Running'] and any(m['Destination']=='/config' and pathlib.Path(m['Source']).resolve()==root.resolve() for m in identity['Mounts'])
 if (work/'candidate.dll').exists():assert hashlib.sha256((work/'candidate.dll').read_bytes()).hexdigest().upper()==expected
 else:
  data=urllib.request.urlopen('http://10.0.10.17:18098/Emby.YouTubePlugin.dll',timeout=15).read();assert hashlib.sha256(data).hexdigest().upper()==expected
  (work/'candidate.dll').write_bytes(data);(work/'candidate.dll').chmod(0o600)
 native_expected={'Emby.Api.dll': '25FB76DF491F1E26B4B8BC70FF9DB947A890747854B6E3D4CE3DE9FAADC81685', 'Emby.Server.Implementations.dll': '00C8DE4D8DE23C6518ADF92C03D11CC43352310EE90EBF712A414908D9F2FB1D', 'MediaBrowser.Controller.dll': '30ADF1939F6EB07DE419FCC7C26A810131E1E55850A4C8CD6ABD54C04B959B07'}
 native_actual={f:subprocess.check_output(['docker','exec','emby_backup','sha256sum','/app/emby/system/'+f],text=True).split()[0].upper() for f in native_expected}
 assert native_actual==native_expected,'Native assemblies differ from tested server'
 state=dict(NativeHashes=native_actual,Stage='Staged',ContainerId=identity['Id'],PreviousPluginSHA256=hashlib.sha256((root/'plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper(),CandidateSHA256=expected)
 assert not statefile.exists(),'Existing deployment must be inspected, never overwritten'
 statefile.write_text(json.dumps(state));statefile.chmod(0o600)
 print(json.dumps(dict(Stage='Staged',CandidateSHA256=expected,PreviousPluginSHA256=state['PreviousPluginSHA256'])))
elif mode=='install':
 state=json.loads(statefile.read_text());assert state['Stage']=='Staged' and state['CandidateSHA256']==expected
 state['Stage']='StartingWorker';statefile.write_text(json.dumps(state))
 script='ROOT='+repr(str(root))+'\nBASE='+repr(base)+'\nWORK='+repr(str(work))+'\nEXPECTED='+repr(expected)+'\n'+WORKER
 worker=work/'worker.py';worker.write_text(script);worker.chmod(0o700)
 with (work/'worker.log').open('wb') as log:
  os.chmod(work/'worker.log',0o600)
  proc=subprocess.Popen(['python3',str(worker)],stdin=subprocess.DEVNULL,stdout=log,stderr=subprocess.STDOUT,start_new_session=True,close_fds=True)
 print(json.dumps(dict(Started=True,WorkerPID=proc.pid,CandidateSHA256=expected)))
elif mode=='readback':
 state=json.loads(statefile.read_text());assert state['Completed'] and state['BackupVerified']
 previous=pathlib.Path(state['BackupDirectory'])/'previous-plugin.dll';dll=root/'plugins/Emby.YouTubePlugin.dll'
 identity=json.loads(subprocess.check_output(['docker','inspect','emby_backup']))[0]
 print(json.dumps(dict(ExecutedWorkerSHA256=hashlib.sha256((work/'worker.py').read_bytes()).hexdigest().upper(),PluginPermissionsMatchOriginal=(dll.stat().st_mode & 0o7777)==(previous.stat().st_mode & 0o7777),SameContainer=identity['Id']==state['ContainerId'],ServerRunning=identity['State']['Running'],BackupRetained=(pathlib.Path(state['BackupDirectory'])/'config.tar').exists(),InstalledSHA256=hashlib.sha256(dll.read_bytes()).hexdigest().upper())))
elif mode=='status':print(statefile.read_text())
else:raise RuntimeError('Unknown operation')
