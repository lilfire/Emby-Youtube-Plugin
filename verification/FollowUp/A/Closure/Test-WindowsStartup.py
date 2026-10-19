"""Observe only the purpose-marked Windows server under explicit heap limits."""
import argparse,pathlib,json,subprocess,os,time,urllib.request,hashlib,datetime
p=argparse.ArgumentParser();p.add_argument('--worktree',type=pathlib.Path,required=True);p.add_argument('--heap',choices=('512','1024','default'),required=True);p.add_argument('--output',type=pathlib.Path,required=True);a=p.parse_args()
root=a.worktree.resolve();native=root/'verification/WatchState/bin/emby-isolated'
assert (native/'.A-closure-owner').read_text(encoding='utf-8-sig').strip()=='Private native Windows A closure fixture 2026-10-16'
control=root/'verification/EmbyFixture/Start-IsolatedServer.ps1'
subprocess.run(['powershell','-NoProfile','-File',str(control),'-Stop'],check=True,capture_output=True)
target=native/'server/system/EmbyServer.exe'
env=os.environ.copy();env.pop('DOTNET_GCHeapHardLimit',None)
if a.heap!='default':env['DOTNET_GCHeapHardLimit']=hex(int(a.heap)*1024*1024)
logs=native/('startup-'+a.heap);logs.mkdir(exist_ok=True)
def digest(f):return hashlib.sha256(f.read_bytes()).hexdigest().upper()
record=dict(HeapMiB=a.heap,StartedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),PluginSHA256=digest(native/'data/plugins/Emby.YouTubePlugin.dll'),FixtureSHA256=digest(native/'data/plugins/PersonalChannelsFixture.dll'),RunnerSHA256=digest(pathlib.Path(__file__)),Ready=False,Survived=False)
process=None
try:
 with (logs/'stdout.log').open('w') as stdout,(logs/'stderr.log').open('w') as stderr:
  process=subprocess.Popen([str(target),'-programdata',str(native/'data'),'-noautorunwebapp','-nosplash','-service'],cwd=target.parent,env=env,stdout=stdout,stderr=stderr,creationflags=subprocess.CREATE_NO_WINDOW)
  (native/'server.pid').write_text(str(process.pid))
  start=time.monotonic();ready_at=None
  while time.monotonic()-start<90:
   if process.poll() is not None:break
   try:
    with urllib.request.urlopen('http://127.0.0.1:18096/emby/System/Info/Public',timeout=2) as response:
     info=json.load(response)
     if info.get('Version')=='4.10.1.0' and ready_at is None:ready_at=time.monotonic();record.update(Ready=True,ReadySeconds=round(ready_at-start,2))
   except Exception:pass
   if ready_at and time.monotonic()-ready_at>=25:record['Survived']=True;break
   time.sleep(.5)
  record['ExitCode']=process.poll();record['ElapsedSeconds']=round(time.monotonic()-start,2)
finally:
 if process and process.poll() is None:
  try:subprocess.run(['powershell','-NoProfile','-File',str(control),'-Stop'],capture_output=True,timeout=30,check=True)
  except Exception:process.terminate();process.wait(timeout=15)
 record['OwnedProcessStopped']=process is None or process.poll() is not None
 error=(logs/'stderr.log').read_text(errors='replace')
 record['FatalCLR']='0x80131506' in error;record['OutOfMemory']='OutOfMemory' in error or 'Out of memory' in error
 record['FinishedUTC']=datetime.datetime.now(datetime.timezone.utc).isoformat()
 a.output.write_text(json.dumps(record,indent=2),encoding='utf-8')
 print(json.dumps(record))
