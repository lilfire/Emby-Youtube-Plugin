"""Run only the purpose-marked portable Windows fixture; protect setup logs."""
import pathlib,subprocess,sys,os,json,socket,hashlib,datetime
HERE=pathlib.Path(__file__).resolve().parent;WORK=pathlib.Path('C:/git/.codex-worktrees/emby-A-latency-20261019')
native=WORK/'verification/WatchState/bin/emby-isolated'
assert (native/'.A-latency-owner').read_text(encoding='utf-8-sig').strip()=='Private native Windows A latency fixture 2026-10-19'
assert hashlib.sha256((WORK/'bin/Release/net6.0/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper()=='F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A'
with socket.socket() as s:
 s.settimeout(1);assert s.connect_ex(('127.0.0.1',18096))!=0,'Fixture port already in use'
env=os.environ.copy();env.update(DOTNET_TieredPGO='0',DOTNET_TieredCompilation='0')
record=dict(StartedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),Completed=False,ProcessOnlySettings=True,TieredPGO=0,TieredCompilation=0,ManagedHeapMiB=256)
try:
 with (native/'latency-setup.log').open('wb') as log:
  result=subprocess.run(['powershell','-NoProfile','-File',str(WORK/'verification/PersonalChannels/Start-NativeClientFixture.ps1')],env=env,stdin=subprocess.DEVNULL,stdout=log,stderr=subprocess.STDOUT,timeout=150)
 if result.returncode:raise RuntimeError('Owned Windows setup failed; inspect protected setup log')
 record['SetupReady']=True;print('Windows setup ready',flush=True)
 result=subprocess.run([sys.executable,str(HERE/'Test-WindowsPlaylists.py'),'--worktree',str(WORK),'--output',str(HERE/'LATENCY-WINDOWS-PLAYLISTS.json')],env=env)
 if result.returncode:raise RuntimeError('Owned Windows contract failed')
 e=json.loads((HERE/'LATENCY-WINDOWS-PLAYLISTS.json').read_text())
 assert e['Completed'] and all(o['Pass'] for o in e['Observations'])
 record.update(Completed=True,Controls=len(e['Observations']))
except Exception as error:record.update(ErrorType=type(error).__name__)
finally:
 if (native/'server.pid').exists():
  try:
   r=subprocess.run(['powershell','-NoProfile','-File',str(WORK/'verification/EmbyFixture/Start-IsolatedServer.ps1'),'-Stop'],env=env,stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=45)
   record['StopCommandSucceeded']=r.returncode==0
  except Exception as error:record['StopErrorType']=type(error).__name__
 record['OwnedPidFileRemoved']=not (native/'server.pid').exists()
 record['FinishedUTC']=datetime.datetime.now(datetime.timezone.utc).isoformat()
 (HERE/'LATENCY-WINDOWS-RUN.json').write_text(json.dumps(record,indent=2),encoding='utf-8')
 print(json.dumps(record))
if not record['Completed']:raise SystemExit(1)
