"""Read existing server/container/DLL/gate state; no install or restart."""
import pathlib,json,subprocess,sqlite3,hashlib,datetime,shutil
root=pathlib.Path(TASK_ROOT);base=TASK_BASE
identity=json.loads(subprocess.check_output(['docker','inspect','emby_backup']))[0]
assert identity['State']['Running'] and any(m['Destination']=='/config' and pathlib.Path(m['Source']).resolve()==root.resolve() for m in identity['Mounts'])
db=sqlite3.connect('file:'+str(root/'data/authentication.db')+'?mode=ro',uri=True)
tokens=[x[0] for x in db.execute('select AccessToken from Tokens_2 where IsActive=1 order by DateLastActivityInt desc limit 50')];db.close()
status=None
for token in tokens:
    result=subprocess.run(['docker','exec','emby_backup','curl','-sS','--max-time','3','-H','X-Emby-Token: '+token,'-w','\n%{http_code}',base+'YouTubePlugin/PersonalServerStatus'],capture_output=True,text=True,timeout=5)
    if '\n' not in result.stdout:continue
    raw,code=result.stdout.rsplit('\n',1)
    if code=='200':status=json.loads(raw);break
assert status is not None
native={f:subprocess.check_output(['docker','exec','emby_backup','sha256sum','/app/emby/system/'+f],text=True).split()[0].upper() for f in ['Emby.Api.dll','Emby.Server.Implementations.dll','MediaBrowser.Controller.dll']}
config_bytes=int(subprocess.check_output(['du','-sb',str(root)],text=True).split()[0]);free_bytes=shutil.disk_usage(root).free
print(json.dumps(dict(ReadOnly=True,ConfigBytes=config_bytes,FreeBytes=free_bytes,SpaceForThreeConfigCopies=free_bytes>3*config_bytes,Server='Lilflix',ServerRunning=True,PluginSHA256=hashlib.sha256((root/'plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper(),NativeSHA256=native,CreationInstalled=status['Creation']['Installed'],ReferencesInstalled=status['References']['Installed'],ListsInstalled=status['Lists']['Installed'],SourceBarrierInstalled=status['Lists'].get('SourceBarrierInstalled'),WorkerRunning=status.get('WorkerRunning'),ReadUTC=datetime.datetime.now(datetime.timezone.utc).isoformat())))
