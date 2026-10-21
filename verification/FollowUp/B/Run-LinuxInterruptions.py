"""Interrupt actual native FFmpeg jobs; inspect durable recovery and delivery."""
import argparse,hashlib,json,pathlib,re,subprocess,time,urllib.request,urllib.error

p=argparse.ArgumentParser()
p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--container',required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args()
fixture=a.fixture.resolve(strict=True)
assert fixture.is_relative_to(pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve())
assert a.container.startswith('codex-emby-b-linux-') and not a.output.exists()
admin=json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
base='http://127.0.0.1:18172/emby/'
rows=[];users=[];completed=False;failure=None;cleanup={}
def docker(*args):return subprocess.check_output(['docker',*args],text=True,stderr=subprocess.PIPE)
def request(path,token=admin,method='GET',body=None,headers=None):
 h={'X-Emby-Token':token} if token else {}
 if headers:h.update(headers)
 if body is not None:h['Content-Type']='application/json'
 req=urllib.request.Request(base+path,data=json.dumps(body).encode() if body is not None else None,headers=h,method=method)
 try:r=urllib.request.urlopen(req,timeout=25)
 except urllib.error.HTTPError as e:r=e
 with r:
  data=r.read();status=r.status
 try:result=json.loads(data)
 except (ValueError,UnicodeDecodeError):result=None
 return status,data,result
def call(path,token=admin,method='GET',body=None,headers=None):
 status,_,result=request(path,token,method,body,headers)
 if status not in (200,204):raise RuntimeError(f'Native HTTP {status}: '+path.split('?')[0])
 return result
def check(label,value,**details):
 rows.append(dict(Label=label,Pass=bool(value),**details))
 print(label,':',bool(value),flush=True)
 if not value:raise AssertionError(label)
def wait(label,action,seconds=60):
 until=time.monotonic()+seconds
 while time.monotonic()<until:
  result=action()
  if result:return result
  time.sleep(.15)
 raise RuntimeError('Timed out: '+label)
def ready():
 try:
  info=call('System/Info/Public')
  if info['Version']!='4.10.1.0' or info['ServerName']!='Isolated Watch State Test':return False
  call('PersonalChannelsFixture/ProductionServiceGate',method='POST',body={'DisableExperimentalGuard':True})
  return call('FollowUpB/Gate')['Installed']
 except Exception:return False
def ledger():return json.loads((fixture/'data/youtube-personal/sync-provenance.json').read_text())['Entries']
def entry(job):return next((e for e in ledger() if str(e['Identity']['JobId'])==str(job)),None)
def local(path):
 assert path.startswith('/config/')
 target=(fixture/path[8:]).resolve()
 assert target.is_relative_to(fixture)
 return target
def active_encoder(job):
 current=entry(job)
 if not current or current['State']!='Preparing':return False
 lines=docker('top',a.container,'-eo','pid,args').splitlines()
 commands=[line for line in lines if re.search(r'(?:^|\s)(?:[^\s]*/)?ffmpeg(?:\s|$)',line) and re.search(r'/proc/[0-9]+/fd/[0-9]+',line) and current['Directory']+'/' in line]
 if not commands:return False
 return current
def purged(job):
 call('FollowUpB/Sweep',method='POST')
 current=entry(job)
 return current if current and current['State']=='Purged' else False
try:
 wait('native startup',ready)
 # High-resolution content keeps the real encoder active long enough
 # to observe it before each interruption, with no test delay in production.
 directory='/config/b-interrupt-media'
 source=directory+'/PrivateNativeVideo_interrupt.mp4'
 docker('exec',a.container,'mkdir','-p',directory)
 docker('exec',a.container,'/bin/ffmpeg','-hide_banner','-loglevel','error','-f','lavfi','-i','color=c=red:s=1920x1080:r=30:d=180',
  '-c:v','libx264','-preset','ultrafast','-crf','32','-pix_fmt','yuv420p','-y',source)
 source_hash=hashlib.sha256(local(source).read_bytes()).hexdigest()
 for index,scenario in enumerate(('Cancel','Kill','EncoderKill','ProfileDelete','AccountDelete')):
  name='native-privacy-fixture-interruption-'+scenario.lower()
  user=call('Users/New',method='POST',body={'Name':name});users.append(dict(Id=user['Id'],Deleted=False))
  policy=call('Users/'+user['Id'])['Policy'];policy['EnableAllFolders']=True
  call('Users/'+user['Id']+'/Policy',method='POST',body=policy)
  device='b-interrupt-'+scenario.lower()
  auth=f'MediaBrowser Client="B interruptions",Device="Isolated",DeviceId="{device}",Version="1"'
  login=call('Users/AuthenticateByName',method='POST',body={'Username':name,'Pw':''},headers={'Authorization':auth})
  token=login['AccessToken'];users[-1]['Token']=token
  call('Sessions/Capabilities/Full',token,'POST',{'Id':login['SessionInfo']['Id'],'SupportsSync':True,'PlayableMediaTypes':['Video'],
   'DeviceProfile':{'Name':'B native interrupt MPEG4','DirectPlayProfiles':[],'TranscodingProfiles':[
    {'Container':'mp4','Type':'Video','VideoCodec':'mpeg4','AudioCodec':'aac','Context':'Static','Protocol':'http'}]}})
  call('YouTubePlugin/MyProfile',token,'POST',{'ExpectedRevision':0,'Channels':['UC'+'a'*22]})
  publication=call('FollowUpB/Publish',method='POST',body={'OwnerUserId':user['Id'],'Source':source,'VideoId':f'Interrupt0{index}'})
  check(scenario+' source is actually published and attested',publication['ContentProofRecorded'])
  wait('previous prepare task exits',lambda:next(t for t in call('ScheduledTasks') if t['Key']=='SyncPrepare')['State']!='Running')
  created=call('Sync/Jobs',token,'POST',{'TargetId':device,'ItemIds':[publication['VideoId']],'UserId':user['Id'],
   'Quality':'Custom','Profile':'General','Bitrate':2000000,'Container':'mp4','VideoCodec':'mpeg4','AudioCodec':'aac'})
  job=created.get('Job',created)['Id']
  task=next(t for t in call('ScheduledTasks') if t['Key']=='SyncPrepare')
  # CreateJob may already enqueue SyncPrepare. Observe that run rather than
  # waiting for the very conversion we intend to interrupt to finish first.
  if task['State']!='Running':call('ScheduledTasks/Running/'+task['Id'],method='POST')
  current=wait('actual native FFmpeg '+scenario,lambda:active_encoder(job),seconds=240)
  item=current['Identity']['JobItemId'];owned=local(current['Directory'])
  check(scenario+' interruption observes a real encoder with sealed input',current['State']=='Preparing' and owned.exists())
  if scenario=='Cancel':call('Sync/Jobs/'+str(job),token,'DELETE')
  elif scenario=='Kill':
   docker('kill','--signal','KILL',a.container)
   check('SIGKILL leaves durable Preparing intent',entry(job)['State']=='Preparing')
   docker('start',a.container);wait('native crash recovery',ready)
   check('Restart recognizes interrupted native work',call('FollowUpB/Gate')['RecoveredInterrupted']>=1)
  elif scenario=='EncoderKill':
   # /proc PIDs belong to this isolated container. Verify the exact frozen
   # input and job output before signalling the single native encoder.
   candidates=docker('exec',a.container,'/bin/sh','-c',
    'for entry in /proc/[0-9]*/comm; do read name < "$entry"; if [ "$name" = ffmpeg ]; then printf "%s\\n" "${entry%/comm}"; fi; done').splitlines()
   verified=[]
   for candidate in candidates:
    if not re.fullmatch(r'/proc/[0-9]+',candidate):raise RuntimeError('Invalid container PID')
    command=docker('exec',a.container,'/bin/sh','-c','tr "\\000" " " < "$1/cmdline"','owned-encoder',candidate)
    if re.search(r'/proc/[0-9]+/fd/[0-9]+',command) and current['Directory']+'/' in command:verified.append(candidate)
   check('Exactly one frozen native encoder is selected for SIGKILL',len(verified)==1)
   docker('exec',a.container,'/bin/sh','-c','kill -KILL "$1"','owned-encoder',verified[0].split('/')[-1])
  elif scenario=='ProfileDelete':
   profile=call('YouTubePlugin/MyProfile',token)
   call('YouTubePlugin/MyProfile/Delete',token,'POST',{'ExpectedRevision':profile['Revision']})
  else:
   call('Users/'+user['Id'],method='DELETE');users[-1]['Deleted']=True
  recovered=wait(scenario+' output purge',lambda:purged(job))
  check(scenario+' removes owned partial native output',not owned.exists() and recovered['State']=='Purged')
  status,data,_=request(f'Sync/JobItems/{item}/File',token)
  check(scenario+' retained file reference cannot deliver video',status in (401,403,404) and not (len(data)>=8 and data[4:8]==b'ftyp'),Status=status)
  check(scenario+' Sync cleanup preserves original input',hashlib.sha256(local(source).read_bytes()).hexdigest()==source_hash)
  if scenario not in ('ProfileDelete','AccountDelete'):
   check(scenario+' keeps the published source intact',local(publication['VideoPath']).exists())
  # Recheck the reference after a fresh native process, even for cancellation.
  docker('restart','-t','10',a.container);wait('post-interruption restart',ready)
  status,data,_=request(f'Sync/JobItems/{item}/File',token)
  check(scenario+' restart retains denial',status in (401,403,404) and not (len(data)>=8 and data[4:8]==b'ftyp'),Status=status)
 completed=True
except Exception as error:
 failure=type(error).__name__
 print('Interruption control failed:',failure,str(error) if isinstance(error,(RuntimeError,AssertionError)) else '')
finally:
 try:
  for user in users:
   if not user['Deleted']:
    try:
     profile=call('YouTubePlugin/MyProfile',user['Token'])
     if profile['State']!='Deleted':call('YouTubePlugin/MyProfile/Delete',user['Token'],'POST',{'ExpectedRevision':profile['Revision']})
     call('FollowUpB/Retire',method='POST',body={'OwnerUserId':user['Id']})
     call('Users/'+user['Id'],method='DELETE')
    except Exception:cleanup['UserCleanupFailed']=True
  try:call('FollowUpB/Sweep',method='POST')
  except Exception:cleanup['SweepFailed']=True
 finally:
  docker('stop','-t','10',a.container)
  cleanup['ContainerStopped']=docker('inspect',a.container,'--format','{{.State.Running}}').strip()=='false'
 result=dict(Completed=completed,ErrorType=failure,Observations=rows,Cleanup=cleanup,
  InstalledPluginSHA256=hashlib.sha256((fixture/'plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper(),
  Scope='Actual Linux native FFmpeg cancellation, SIGKILL/restart, profile/account deletion, partial-output recovery and retained HTTP references')
 a.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
 print('Native interruption controls:',len(rows),'completed:',completed)
raise SystemExit(0 if completed else 1)
