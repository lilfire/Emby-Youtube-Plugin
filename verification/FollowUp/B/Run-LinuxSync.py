"""Real Linux Emby publication, FFmpeg, native Sync and HTTP controls."""
import argparse, json, pathlib, urllib.request, urllib.error, time, hashlib, subprocess

p=argparse.ArgumentParser()
p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
p.add_argument('--container',default='codex-emby-b-linux-001')
p.add_argument('--port',type=int,default=18172)
p.add_argument('--keep-on-failure',action='store_true')
a=p.parse_args()
fixture=a.fixture.resolve(strict=True)
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve()
assert fixture.is_relative_to(storage) and not a.output.exists() and a.container.startswith('codex-emby-b-linux-')
admin=json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
base=f'http://127.0.0.1:{a.port}/emby/'
rows=[]; users={}; jobs=[]; published={}; libraries=[]; completed=False; failure=None; cleanup={}

def request(path, token=admin, method='GET', body=None, headers=None):
 h={'X-Emby-Token':token} if token else {}
 if headers:h.update(headers)
 data=None
 if body is not None:data=json.dumps(body).encode();h['Content-Type']='application/json'
 req=urllib.request.Request(base+path,data=data,headers=h,method=method)
 try:response=urllib.request.urlopen(req,timeout=20)
 except urllib.error.HTTPError as error:response=error
 with response:
  data=response.read();code=response.status;result_headers=dict(response.headers)
 try:result=json.loads(data)
 except (ValueError,UnicodeDecodeError):result=None
 return code,data,result,result_headers

def call(path,token=admin,method='GET',body=None,headers=None):
 status,_,result,_=request(path,token,method,body,headers)
 if status not in (200,204):raise RuntimeError(f'Native control HTTP {status}: '+path.split('?')[0])
 return result

def check(label,passed,**details):
 rows.append(dict(Label=label,Pass=bool(passed),**details))
 if not passed:raise AssertionError(label)

def digest(data):return hashlib.sha256(data).hexdigest().upper()
def local(path):
 assert path.startswith('/config/')
 target=(fixture/path.removeprefix('/config/')).resolve()
 assert target.is_relative_to(fixture)
 return target

def wait_server():
 until=time.monotonic()+60
 while time.monotonic()<until:
  try:
   info=call('System/Info/Public')
   if info.get('Version')=='4.10.1.0' and info.get('ServerName')=='Isolated Watch State Test':
    service=call('PersonalChannelsFixture/ProductionServiceGate')
    gate=call('FollowUpB/Gate')
    if service.get('Installed') and gate.get('Installed'):return
  except Exception:pass
  time.sleep(.2)
 raise RuntimeError('Owned Linux native server not ready')

try:
 wait_server()
 call('PersonalChannelsFixture/ProductionServiceGate',method='POST',body={'DisableExperimentalGuard':True})
 gate=call('FollowUpB/Gate')
 check('Actual Linux native Sync hooks are installed',gate['Installed'],Gate=gate)
 for owner,color in [('a','red'),('b','blue')]:
  name='native-privacy-fixture-linux-'+owner
  user=call('Users/New',method='POST',body={'Name':name})
  users[owner]={'Id':user['Id'],'Name':name}
  policy=call('Users/'+user['Id'])['Policy'];policy['EnableAllFolders']=True
  call('Users/'+user['Id']+'/Policy',method='POST',body=policy)
  auth=f'MediaBrowser Client="B Linux Sync",Device="Isolated",DeviceId="b-linux-{owner}",Version="1"'
  login=call('Users/AuthenticateByName',method='POST',body={'Username':name,'Pw':''},headers={'Authorization':auth})
  token=login['AccessToken'];users[owner]['Token']=token
  call('Sessions/Capabilities/Full',token,'POST',{'Id':login['SessionInfo']['Id'],'SupportsSync':True,'PlayableMediaTypes':['Video'],
   'DeviceProfile':{'Name':'B Linux native MPEG4','DirectPlayProfiles':[],
    'TranscodingProfiles':[{'Container':'mp4','Type':'Video','VideoCodec':'mpeg4','AudioCodec':'aac','Context':'Static','Protocol':'http'}]}})
  directory=f'/config/b-fixture-media/{owner}'
  source=directory+f'/PrivateNativeVideo_{owner}_client.mp4'
  subprocess.run(['docker','exec',a.container,'mkdir','-p',directory],check=True,capture_output=True)
  subprocess.run(['docker','exec',a.container,'/bin/ffmpeg','-hide_banner','-loglevel','error','-f','lavfi','-i',f'color=c={color}:s=160x90:r=25:d=6',
   '-f','lavfi','-i','anullsrc=r=44100:cl=stereo','-t','6','-c:v','libx264','-pix_fmt','yuv420p','-c:a','aac','-y',source],check=True,capture_output=True)
  library_name='B Linux native source '+owner
  call('Library/VirtualFolders',method='POST',body={'Name':library_name,'CollectionType':'homevideos','Paths':[directory],
   'RefreshLibrary':True,'LibraryOptions':{'EnableRealtimeMonitor':False,'SaveLocalMetadata':False}})
  library=next(item for item in call('Library/VirtualFolders/Query')['Items'] if item['Name']==library_name)
  libraries.append({'Name':library_name,'Id':str(library['ItemId'])})
  call('Items/'+str(library['ItemId'])+'/Refresh?Recursive=true&MetadataRefreshMode=FullRefresh',method='POST')
  until=time.monotonic()+40
  while time.monotonic()<until:
   items=call(f'Items?ParentId={library["ItemId"]}&Recursive=true&IncludeItemTypes=Video')['Items']
   if items:break
   time.sleep(.2)
  check(owner+' Linux fixture video is actually indexed',bool(items))
  call('YouTubePlugin/MyProfile',token,'POST',{'ExpectedRevision':0,'Channels':['UC'+'a'*22]})
  published[owner]=call('FollowUpB/Publish',method='POST',body={'OwnerUserId':user['Id'],'Source':source,'VideoId':'LinuxSync'+owner.upper()+'1'})
  check(owner+' actual Linux publisher records trusted source',published[owner]['ContentProofRecorded'])
  for quality in ('Original','Custom'):
   created=call('Sync/Jobs',token,'POST',{'TargetId':'b-linux-'+owner,'ItemIds':[published[owner]['VideoId']],
    'UserId':user['Id'],'Quality':quality,'Profile':'General','Bitrate':100000,'Container':'mp4','VideoCodec':'mpeg4','AudioCodec':'aac'})
   job=created.get('Job',created)
   check(owner+' creates '+quality+' Linux native job',bool(job.get('Id')))
   jobs.append({'Owner':owner,'Quality':quality,'Id':job['Id']})
 task=next(task for task in call('ScheduledTasks') if task['Key']=='SyncPrepare')
 call('ScheduledTasks/Running/'+task['Id'],method='POST')
 until=time.monotonic()+90
 while time.monotonic()<until:
  native=call('FollowUpB/SyncJobs')
  if all(any(str(n['Id'])==str(job['Id']) and n['Items'] and all(i['Status']=='ReadyToTransfer' for i in n['Items']) for n in native) for job in jobs):break
  time.sleep(.2)
 for job in jobs:
  native_job=next(n for n in call('FollowUpB/SyncJobs') if str(n['Id'])==str(job['Id']))
  item=native_job['Items'][0] if native_job['Items'] else None
  check(f'{job["Owner"]} {job["Quality"]} Linux native Ready',item is not None and item['Status']=='ReadyToTransfer')
  job['ItemId']=item['Id'];job['OutputPath']=item['OutputPath'];job['Hash']=digest(local(item['OutputPath']).read_bytes())
  for actor in (job['Owner'],'b' if job['Owner']=='a' else 'a','serverkey','anonymous'):
   token=admin if actor=='serverkey' else None if actor=='anonymous' else users[actor]['Token']
   own=actor==job['Owner']
   for path in [f'Sync/Jobs/{job["Id"]}',f'Sync/JobItems?JobId={job["Id"]}',f'Sync/JobItems/{job["ItemId"]}/File']:
    status,data,_,_=request(path,token)
    is_file=path.endswith('/File');matches=is_file and digest(data)==job['Hash']
    check(f'{actor} Linux {job["Owner"]} {job["Quality"]} '+('bytes' if is_file else 'metadata'),
     status==200 and (not is_file or matches) if own else status in (401,403,404) and not matches,Status=status,MatchesOutput=bool(matches))
  status,data,_,_=request(f'Sync/JobItems/{job["ItemId"]}/File',users[job['Owner']]['Token'],headers={'Range':'bytes=4-23'})
  check(f'{job["Owner"]} Linux {job["Quality"]} exact native range',status==206 and data==local(job['OutputPath']).read_bytes()[4:24],Status=status)
 for owner in ('a','b'):
  other='b' if owner=='a' else 'a'
  status,_,_,_=request('Sync/Jobs',users[owner]['Token'],'POST',{'TargetId':'b-linux-'+owner,'UserId':users[other]['Id'],
   'ItemIds':[published[other]['VideoId']],'Quality':'Original'})
  check(owner+' Linux forged source/owner denied',status in (401,403,404),Status=status)
 p=call('YouTubePlugin/MyProfile',users['a']['Token'])
 call('YouTubePlugin/MyProfile/Delete',users['a']['Token'],'POST',{'ExpectedRevision':p['Revision']})
 call('FollowUpB/Retire',method='POST',body={'OwnerUserId':users['a']['Id']})
 call('FollowUpB/Sweep',method='POST')
 for job in [j for j in jobs if j['Owner']=='a']:
  status,data,_,_=request(f'Sync/JobItems/{job["ItemId"]}/File',users['a']['Token'])
  check('Retired Linux A '+job['Quality']+' file denied',status in (401,403,404) and digest(data)!=job['Hash'],Status=status)
 subprocess.run(['docker','restart','-t','10',a.container],check=True,capture_output=True)
 wait_server();call('PersonalChannelsFixture/ProductionServiceGate',method='POST',body={'DisableExperimentalGuard':True})
 check('Actual Linux restart restores native Sync hooks',call('FollowUpB/Gate')['Installed'])
 for job in jobs:
  status,data,_,_=request(f'Sync/JobItems/{job["ItemId"]}/File',users[job['Owner']]['Token'])
  match=digest(data)==job['Hash']
  check('Restarted Linux '+job['Owner']+' '+job['Quality']+' reference',status==200 and match if job['Owner']=='b' else status in (401,403,404) and not match,Status=status,MatchesOutput=match)
 # A native account deletion must revoke delivery and converted output even
 # if no profile-delete request or native job deletion was performed.
 call('Users/'+users['b']['Id'],method='DELETE')
 users['b']['Deleted']=True
 until=time.monotonic()+15
 while time.monotonic()<until:
  call('FollowUpB/Sweep',method='POST')
  converted=next(j for j in jobs if j['Owner']=='b' and j['Quality']=='Custom')
  if not local(converted['OutputPath']).exists():break
  time.sleep(.2)
 check('Native Linux account deletion purges converted Sync output',not local(converted['OutputPath']).exists())
 for job in [j for j in jobs if j['Owner']=='b']:
  status,data,_,_=request(f'Sync/JobItems/{job["ItemId"]}/File',users['b']['Token'])
  check('Deleted Linux account '+job['Quality']+' token/reference denied',status in (401,403,404) and digest(data)!=job['Hash'],Status=status)
 completed=True
except Exception as error:
 failure=type(error).__name__
 print('Linux native control failed:',failure,str(error) if isinstance(error,(AssertionError,RuntimeError)) else '')
finally:
 if not completed and a.keep_on_failure:
  cleanup={'RetainedForDiagnosis':True,'ContainerStopped':False}
 else:
  for owner,user in users.items():
   try:
    if not user.get('Deleted'):
     view=call('YouTubePlugin/MyProfile',user['Token'])
     if view['State']!='Deleted':call('YouTubePlugin/MyProfile/Delete',user['Token'],'POST',{'ExpectedRevision':view['Revision']})
     call('FollowUpB/Retire',method='POST',body={'OwnerUserId':user['Id']})
     call('Users/'+user['Id'],method='DELETE')
   except Exception:cleanup['UserCleanupFailed']=True
  for library in libraries:
   try:call('Library/VirtualFolders/Delete',method='POST',body={'Id':library['Id']})
   except Exception:cleanup['LibraryCleanupFailed']=True
  try:call('FollowUpB/Sweep',method='POST')
  except Exception:cleanup['SweepFailed']=True
  subprocess.run(['docker','stop','-t','10',a.container],check=True,capture_output=True)
  cleanup['ContainerStopped']=subprocess.check_output(['docker','inspect',a.container,'--format','{{.State.Running}}'],text=True).strip()=='false'
 result=dict(Completed=completed,ErrorType=failure,Observations=rows,Cleanup=cleanup,
  Scope='Actual Linux Emby native publisher, Sync Original/Custom FFmpeg, HTTP, revocation, restart and account deletion',
  InstalledPluginSHA256=digest((fixture/'plugins/Emby.YouTubePlugin.dll').read_bytes()),BClosed=False)
 a.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
 print(f'Linux native controls={len(rows)}; completed={completed}; error={failure}')
raise SystemExit(0 if completed else 1)
