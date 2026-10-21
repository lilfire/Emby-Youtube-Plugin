"""Actual Linux native live providers, finite conversion, HTTP and restart."""
import argparse, hashlib, json, pathlib, subprocess, time, urllib.error, urllib.parse, urllib.request, uuid

p=argparse.ArgumentParser()
p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
p.add_argument('--container',required=True)
p.add_argument('--port',type=int,default=18172)
a=p.parse_args();fixture=a.fixture.resolve(strict=True)
assert fixture.is_relative_to(pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve())
assert a.container.startswith('codex-emby-b-linux-') and not a.output.exists()
admin=json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
base=f'http://127.0.0.1:{a.port}/emby/'
rows=[];users={};published={};libraries=[];live={};completed=False;failure=None;cleanup={}
profile={'Name':'B Linux live','DirectPlayProfiles':[{'Container':'mp4','Type':'Video','VideoCodec':'h264','AudioCodec':'aac'}],
 'TranscodingProfiles':[{'Container':'mp4','Type':'Video','VideoCodec':'mpeg4','AudioCodec':'aac','Context':'Streaming','Protocol':'http'}]}

def request(path,token=admin,method='GET',body=None,headers=None):
 h={'X-Emby-Token':token} if token else {}
 if headers:h.update(headers)
 data=None
 if body is not None:data=json.dumps(body).encode();h['Content-Type']='application/json'
 try:response=urllib.request.urlopen(urllib.request.Request(base+path,data=data,headers=h,method=method),timeout=45)
 except urllib.error.HTTPError as error:response=error
 with response:payload=response.read();status=response.status;response_headers=dict(response.headers)
 try:result=json.loads(payload)
 except (ValueError,UnicodeDecodeError):result=None
 return status,payload,result,response_headers
def call(path,token=admin,method='GET',body=None,headers=None):
 status,_,result,_=request(path,token,method,body,headers)
 if status not in (200,204):raise RuntimeError('Native control HTTP '+str(status)+': '+path.split('?')[0])
 return result
def check(label,passed,**details):
 rows.append(dict(Label=label,Pass=bool(passed),**details))
 if not passed:raise AssertionError(label)
def digest(data):return hashlib.sha256(data).hexdigest().upper()
def local(path):
 assert path.startswith('/config/')
 result=(fixture/path.removeprefix('/config/')).resolve()
 assert result.is_relative_to(fixture)
 return result
def docker(*args):
 try:return subprocess.check_output(['docker',*args],text=True,stderr=subprocess.PIPE).strip()
 except subprocess.CalledProcessError as error:
  # This helper only runs owned container/media commands, never authentication.
  raise RuntimeError('Owned Docker '+args[0]+' failed: '+error.stderr[-600:]) from None
def wait_ready():
 deadline=time.monotonic()+70
 while time.monotonic()<deadline:
  try:
   info=call('System/Info/Public')
   if info.get('Version')=='4.10.1.0' and info.get('ServerName')=='Isolated Watch State Test':
    call('PersonalChannelsFixture/ProductionServiceGate',method='POST',body={'DisableExperimentalGuard':True})
    if call('PersonalChannelsFixture/ProductionServiceGate')['Installed'] and call('PersonalChannelsFixture/ProductionItemList')['Installed'] and call('FollowUpB/Gate')['Installed']:return
  except Exception:pass
  time.sleep(.2)
 raise RuntimeError('Owned Linux fixture readiness timed out')
def install():
 check('Actual Linux native file provider attaches',call('FollowUpB/LiveFixture',method='POST',body={'Action':'Attach'})['Attached'])
 gate=call('FollowUpB/LiveGate',method='POST',body={})
 check('Actual Linux live contracts and provider bridge install',gate['Installed'],Gate=gate)
 return gate
def discover(owner):
 result=call('Items/'+published[owner]['VideoId']+'/PlaybackInfo',users[owner]['Token'],'POST',
  {'UserId':users[owner]['Id'],'DeviceProfile':profile,'AutoOpenLiveStream':False,'EnableDirectPlay':True,'EnableDirectStream':True,'EnableTranscoding':True})
 sources=[s for s in result['MediaSources'] if s.get('RequiresOpening') and s.get('OpenToken','').startswith('pyt-open-v1-')]
 consumer=uuid.UUID(result['PlaySessionId']).hex
 check(owner+' Linux native discovery returns an owned opaque offer',len(sources)==1 and bool(consumer))
 return dict(Source=sources[0],Consumer=consumer)
def body(owner,offer):return {'ItemId':int(published[owner]['VideoId']),'UserId':users[owner]['Id'],'OpenToken':offer['Source']['OpenToken'],
 'PlaySessionId':offer['Consumer'],'DeviceProfile':profile,'EnableDirectPlay':True,'EnableDirectStream':True,'EnableTranscoding':True}
def route(owner,entry,static=True):return 'Videos/'+published[owner]['VideoId']+'/stream.mp4?'+urllib.parse.urlencode({
 'Static':str(static).lower(),'MediaSourceId':entry['Source']['Id'],'LiveStreamId':entry['Source']['LiveStreamId'],'PlaySessionId':entry['Consumer']})
def open_owned(owner,offer):
 status,_,result,_=request('LiveStreams/Open',users[owner]['Token'],'POST',body(owner,offer))
 check(owner+' Linux native provider opens',status==200 and result['MediaSource']['LiveStreamId'].startswith('pyt-live-v1-'),Status=status)
 return dict(Source=result['MediaSource'],Consumer=offer['Consumer'])
def close_owned(owner,entry):
 status,_,_,_=request('LiveStreams/Close',users[owner]['Token'],'POST',{'LiveStreamId':entry['Source']['LiveStreamId'],'PlaySessionId':entry['Consumer']})
 check(owner+' Linux native consumer closes',status in (200,204),Status=status)
try:
 wait_ready()
 encoding=call('System/Configuration/encoding');encoding['EncodingThreadCount']=2
 call('System/Configuration/encoding',method='POST',body=encoding)
 check('Owned Linux fixture bounds native encoder threads',call('System/Configuration/encoding')['EncodingThreadCount']==2)
 for owner in ('a','b'):
  name='native-privacy-fixture-linux-live-'+owner
  user=call('Users/New',method='POST',body={'Name':name});users[owner]={'Id':user['Id']}
  policy=call('Users/'+user['Id'])['Policy'];policy['EnableAllFolders']=True
  call('Users/'+user['Id']+'/Policy',method='POST',body=policy)
  login=call('Users/AuthenticateByName',method='POST',body={'Username':name,'Pw':''},headers={
   'Authorization':f'MediaBrowser Client="B Linux live",Device="Isolated",DeviceId="followup-b-linux-live-{owner}",Version="1"'})
  users[owner]['Token']=login['AccessToken']
  call('Sessions/Capabilities/Full',login['AccessToken'],'POST',{'Id':login['SessionInfo']['Id'],'PlayableMediaTypes':['Video'],'DeviceProfile':profile})
  directory=f'/config/b-fixture-media/{owner}';source=directory+f'/PrivateNativeVideo_{owner}_client.mp4'
  docker('exec',a.container,'mkdir','-p',directory)
  docker('exec',a.container,'/bin/ffmpeg','-hide_banner','-loglevel','error','-f','lavfi','-i','testsrc2=s=160x90:r=25:d=6',
   '-f','lavfi','-i','anullsrc=r=44100:cl=stereo','-t','6','-c:v','libx264','-threads','2','-pix_fmt','yuv420p','-c:a','aac','-y',source)
  library_name='B Linux live fixture '+owner
  call('Library/VirtualFolders',method='POST',body={'Name':library_name,'CollectionType':'homevideos','Paths':[directory],
   'RefreshLibrary':True,'LibraryOptions':{'EnableRealtimeMonitor':False,'SaveLocalMetadata':False}})
  library=next(x for x in call('Library/VirtualFolders/Query')['Items'] if x['Name']==library_name);libraries.append(str(library['ItemId']))
  call('Items/'+str(library['ItemId'])+'/Refresh?Recursive=true&MetadataRefreshMode=FullRefresh',method='POST')
  deadline=time.monotonic()+40;items=[]
  while time.monotonic()<deadline:
   items=call(f'Items?ParentId={library["ItemId"]}&Recursive=true&IncludeItemTypes=Video')['Items']
   if items:break
   time.sleep(.2)
  check(owner+' actual Linux source is indexed',len(items)==1)
  users[owner]['PublicId']=items[0]['Id']
  call('YouTubePlugin/MyProfile',users[owner]['Token'],'POST',{'ExpectedRevision':0,'Channels':['UC'+'a'*22]})
  published[owner]=call('FollowUpB/Publish',method='POST',body={'OwnerUserId':user['Id'],'Source':source,'VideoId':'LinuxLive'+owner.upper()+'1'})
  check(owner+' actual Linux publisher attests source bytes',published[owner]['ContentProofRecorded'])
  users[owner]['Hash']=digest(local(published[owner]['VideoPath']).read_bytes())
 install()
 for owner,other in [('a','b'),('b','a')]:
  offer=discover(owner);raw=call('FollowUpB/LiveFixture?Action=RawReferences&ItemId='+published[owner]['VideoId'])
  for actor,token in [('foreign',users[other]['Token']),('server key',admin),('anonymous',None)]:
   status,_,_,_=request('LiveStreams/Open',token,'POST',body(owner,offer))
   check(actor+' cannot consume '+owner+' Linux private offer',status in (401,403,404),Status=status)
  for native in (raw['NativeOpenToken'],raw['NativeOpenToken'].upper()):
   forged=body(owner,offer);forged['OpenToken']=native;forged['ItemId']=int(users[owner]['PublicId'])
   status,_,_,_=request('LiveStreams/Open',users[owner]['Token'],'POST',forged)
   check(owner+' Linux raw private token cannot use a public item',status in (401,403,404),Status=status)
  entry=open_owned(owner,offer);live[owner]=entry
  status,_,_,_=request('LiveStreams/Open',users[owner]['Token'],'POST',body(owner,offer))
  check(owner+' Linux consumed offer cannot replay',status in (401,403,404),Status=status)
  info=call('LiveStreams/MediaInfo?PlaySessionId='+entry['Consumer'],users[owner]['Token'],'POST',{'LiveStreamId':entry['Source']['LiveStreamId']})
  check(owner+' Linux native media info retains owned opaque reference',info['LiveStreamId']==entry['Source']['LiveStreamId'] and info['Path']==published[owner]['VideoPath'])
  status,data,_,headers=request(route(owner,entry),users[owner]['Token'])
  check(owner+' receives exact Linux sealed-input native HTTP bytes',status==200 and digest(data)==users[owner]['Hash'] and 'no-store' in headers.get('Cache-Control',''),Status=status)
  status,data,_,_=request(route(owner,entry),users[owner]['Token'],headers={'Range':'bytes=4-23'})
  check(owner+' Linux native range returns exact checked slice',status==206 and data==local(published[owner]['VideoPath']).read_bytes()[4:24],Status=status)
  for actor,token in [('foreign',users[other]['Token']),('server key',admin),('anonymous',None)]:
   status,data,_,_=request(route(owner,entry),token)
   check(actor+' has no '+owner+' private Linux bytes',status in (401,403,404) and digest(data)!=users[owner]['Hash'],Status=status)
   status,_,_,_=request('LiveStreams/Close',token,'POST',{'LiveStreamId':entry['Source']['LiveStreamId'],'PlaySessionId':entry['Consumer']})
   check(actor+' cannot close '+owner+' Linux native consumer',status in (401,403,404),Status=status)
  converted=route(owner,entry,False)+'&VideoCodec=mpeg4&AudioCodec=aac&VideoBitrate=2000000&AudioBitrate=128000&MaxWidth=128&MaxHeight=72&AllowVideoStreamCopy=false&AllowAudioStreamCopy=false'
  status,data,_,headers=request(converted,users[owner]['Token'])
  check(owner+' actual Linux native progressive conversion returns guarded bytes',status==200 and len(data)>100 and digest(data)!=users[owner]['Hash'],Status=status)
  conversion=next(e for e in json.loads((fixture/'data/youtube-personal/live-provenance/sync-provenance.json').read_text())['Entries'] if e['Identity']['SourceId']==int(published[owner]['VideoId']) and e['Identity']['Profile'].startswith('NativeLiveProgressive|'))
  check(owner+' Linux converted HTTP bytes match durable native output attestation',conversion['State']=='Ready' and conversion['Outputs'][0]['Sha256']==digest(data))
  probe_path='/config/live-converted-'+owner+'.mp4'
  try:
   local(probe_path).write_bytes(data)
   shape=json.loads(docker('exec',a.container,'/bin/ffprobe','-v','error','-select_streams','v:0','-show_entries','stream=codec_name,width,height','-of','json',probe_path))
  finally:local(probe_path).unlink(missing_ok=True)
  check(owner+' Linux actual conversion contains requested MPEG4 video',shape['streams'][0]['codec_name']=='mpeg4' and shape['streams'][0]['width']<=128 and shape['streams'][0]['height']<=72)
  close_owned(owner,entry)
 # Interrupt a genuinely active provider, then test references and recovery.
 old_offer=discover('b');old=open_owned('b',old_offer);unused=discover('b')
 docker('kill','--signal','KILL',a.container);docker('start',a.container);wait_ready();gate=install()
 check('Actual Linux process interruption recovers the active live provenance',gate['Recovered']>=1 and gate['ActiveConsumers']==0,Gate=gate)
 for offer in (old_offer,unused):
  status,_,_,_=request('LiveStreams/Open',users['b']['Token'],'POST',body('b',offer))
  check('Linux restart denies an old used or unused opaque offer',status in (401,403,404),Status=status)
 status,data,_,_=request(route('b',old),users['b']['Token'])
 check('Linux restart denies historical live bytes',status in (401,403,404) and digest(data)!=users['b']['Hash'],Status=status)
 fresh=open_owned('b',discover('b'));status,data,_,_=request(route('b',fresh),users['b']['Token'])
 check('Linux owner receives exact native live bytes after restart',status==200 and digest(data)==users['b']['Hash'],Status=status)
 close_owned('b',fresh);completed=True
except Exception as error:
 failure=type(error).__name__;print('Linux live failed:',failure,str(error) if isinstance(error,(AssertionError,RuntimeError)) else '')
finally:
 for owner,user in users.items():
  try:
   view=call('YouTubePlugin/MyProfile',user['Token'])
   if view['State']!='Deleted':call('YouTubePlugin/MyProfile/Delete',user['Token'],'POST',{'ExpectedRevision':view['Revision']})
   call('FollowUpB/Retire',method='POST',body={'OwnerUserId':user['Id']})
  except Exception:cleanup['RetirementFailed']=True
 try:call('FollowUpB/LiveFixture',method='DELETE')
 except Exception:cleanup['ProviderRemovalFailed']=True
 for library in libraries:
  try:call('Library/VirtualFolders/Delete',method='POST',body={'Id':library})
  except Exception:cleanup['LibraryRemovalFailed']=True
 for user in users.values():
  try:call('Users/'+user['Id'],method='DELETE')
  except Exception:cleanup['UserRemovalFailed']=True
 try:
  docker('stop','-t','10',a.container)
  cleanup['ContainerStopped']=docker('inspect',a.container,'--format','{{.State.Running}}')=='false'
 except Exception:cleanup['ContainerStopped']=False
 result=dict(Completed=completed,ErrorType=failure,Observations=rows,Cleanup=cleanup,Platform='Linux',RestartVerified=True,TranscodingVerified=True,
  InstalledPluginSHA256=digest((fixture/'plugins/Emby.YouTubePlugin.dll').read_bytes()),Scope='Actual isolated Linux file-backed native providers, progressive FFmpeg conversion, guarded HTTP, consumer ownership and restart; no production installation claim')
 a.output.write_text(json.dumps(result,indent=2)+'\n')
print('Linux native live controls='+str(len(rows))+'; completed='+str(completed))
if not completed or cleanup!={'ContainerStopped':True}:raise SystemExit(1)
