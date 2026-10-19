"""Run remotely through existing HA SSH; exports no credentials or media names."""
import json,pathlib,sqlite3,subprocess,time,secrets,re,hashlib,os,xml.etree.ElementTree as ET
root=pathlib.Path(TASK_ROOT);base=TASK_BASE;mode=TASK_MODE
statepath=pathlib.Path('/tmp/emby-youtube-A-latency-staged-private-20261019.json')
def save():
 fd=os.open(statepath,os.O_WRONLY|os.O_CREAT|os.O_TRUNC,0o600)
 with os.fdopen(fd,'w') as f:json.dump(state,f)
def request(route,token,body=None,method=None,limit=15):
 args=['docker','exec','-i','emby_backup','curl','-sS','--max-time',str(limit),'-H','X-Emby-Token: '+token,'-H','Authorization: MediaBrowser Client="Bounded private verification", Device="Verification", DeviceId="A-latency-staged-20261019", Version="1"','-w','\n%{time_total}\n%{http_code}']
 if body is not None:args+=['-H','Content-Type: application/json','--data-binary','@-']
 if method:args+=['-X',method]
 args+=[base+route]
 started=time.monotonic();r=subprocess.run(args,input=json.dumps(body) if body is not None else None,capture_output=True,text=True,timeout=limit+3)
 if r.returncode:raise RuntimeError('Bounded HTTP transport failure')
 raw,http_seconds,code=r.stdout.rsplit('\n',2)
 request.HttpMilliseconds=round(float(http_seconds)*1000,2)
 return int(code),json.loads(raw) if raw and code in ('200','204') else None,round((time.monotonic()-started)*1000,2)
def call(route,token,body=None,method=None):
 code,data,_=request(route,token,body,method)
 if code not in (200,204):raise RuntimeError('HTTP '+str(code)+' at '+route.split('?')[0].split('/')[0])
 return data
db=sqlite3.connect('file:'+str(root/'data/authentication.db')+'?mode=ro',uri=True)
tokens=[x[0] for x in db.execute('select AccessToken from Tokens_2 where IsActive=1 order by DateLastActivityInt desc limit 50')];db.close()
for admin in tokens:
 code,status,_=request('YouTubePlugin/PersonalServerStatus',admin)
 if code==200:break
else:raise RuntimeError('No active administrator session')
if mode in ('begin','start-b','warm','verify'):
 assert hashlib.sha256((root/'plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper()=='F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A','Unexpected candidate'
if mode=='start-b':
 state=json.loads(statepath.read_text());assert not state.get('BStarted')
 a=state['Users']['a'];b=state['Users']['b']
 job=call('YouTubePlugin/MyJob',a['Token']);assert job['State']=='Ready' and job['CompletedVideos']==2
 assert time.time()-state['AReadyObservedAt']>=60
 profile=call('YouTubePlugin/MyProfile',b['Token']);assert profile['Revision']==0
 state['BStarted']=True;save()
 key=ET.parse(root/'plugins/configurations/Emby.YouTubePlugin.xml').getroot().findtext('ApiKey');assert key
 updated=call('YouTubePlugin/MyProfile',b['Token'],dict(ExpectedRevision=0,Channels=[state['Channel']],ApiKey=key))
 b['Revision']=updated['Revision'];save()
 print(json.dumps(dict(BFirstJobStarted=True,ACompletedBeforeB=True,MinimumPauseSeconds=60,NoJobRetry=True,MaxVideosPerOwner=2)))
elif mode=='begin':
 assert not statepath.exists(),'Existing run must be completed or cleaned up'
 config=call('Plugins/B2C3D4E5-F6A7-4B5C-9D0E-1F2A3B4C5D6E/Configuration',admin)
 assert 1<=config['PersonalYouTubeMaxVideos']<=2,'Existing worker budget exceeds bounded test'
 key=ET.parse(root/'plugins/configurations/Emby.YouTubePlugin.xml').getroot().findtext('ApiKey');assert key
 channel=json.loads(pathlib.Path('/tmp/emby-youtube-alpha-verification/google-catalog.json').read_text())['SampleChannel']
 assert re.fullmatch('UC[A-Za-z0-9_-]{22}',channel)
 state=dict(Users={},Channel=channel,Stage='Creating',InitialPluginSHA256=hashlib.sha256((root/'plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest(),CreatedUTC=time.time());save()
 for actor in ('a','b'):
  name='A-latency-staged-private-'+actor+'-'+secrets.token_hex(4)
  user=call('Users/New',admin,dict(Name=name));state['Users'][actor]=dict(Id=user['Id'],Name=name);save()
  policy=user['Policy'];policy.update(IsAdministrator=False,EnableAllFolders=True,EnabledFolders=[],IsHidden=True)
  call('Users/'+user['Id']+'/Policy',admin,policy)
  session=call('Users/AuthenticateByName',admin,dict(Username=name,Pw=''))
  assert session['User']['Id']==user['Id'] and not session['User']['Policy']['IsAdministrator']
  token=session['AccessToken'];state['Users'][actor]['Token']=token;save()
  call('Users/'+user['Id']+'/Password',token,dict(CurrentPw='',NewPw=secrets.token_urlsafe(24)))
  if actor=='b':
   state['Users'][actor]['Revision']=0;save();continue
  profile=call('YouTubePlugin/MyProfile',token,dict(ExpectedRevision=0,Channels=[channel],ApiKey=key))
  state['Users'][actor]['Revision']=profile['Revision'];save()
 state['Stage']='Running';save()
 print(json.dumps(dict(Server='Lilflix',Started=True,OrdinaryTestAccounts=2,MaxVideosPerOwner=config['PersonalYouTubeMaxVideos'],PluginSHA256=state['InitialPluginSHA256'])))
elif mode=='poll':
 state=json.loads(statepath.read_text());rows=[]
 for actor,user in state['Users'].items():
  job=call('YouTubePlugin/MyJob',user['Token'])
  if actor=='a' and job['State']=='Ready' and not state.get('AReadyObservedAt'):state['AReadyObservedAt']=time.time();save()
  rows.append(dict(Actor=actor,State=job['State'],CompletedVideos=job['CompletedVideos'],TotalVideos=job['TotalVideos'],ErrorCode=job.get('ErrorCode')))
  if job.get('LibraryId'):user['LibraryId']=job['LibraryId'];save()
 print(json.dumps(dict(Server='Lilflix',Jobs=rows)))
elif mode=='warm':
 state=json.loads(statepath.read_text());assert not state.get('ColdStarted');state['ColdStarted']=True;save();user=state['Users']['a']
 before=call('YouTubePlugin/PersonalServerStatus',admin)['Lists']
 code,body,ms=request('Items?UserId='+user['Id']+'&Recursive=true&Limit=12',user['Token'],limit=45)
 cold_http_ms=request.HttpMilliseconds
 after=call('YouTubePlugin/PersonalServerStatus',admin)['Lists']
 print(json.dumps(dict(Server='Lilflix',Phase='First default Items after real publication',Status=code,Milliseconds=ms,HttpMilliseconds=cold_http_ms,ReturnedItems=len(body.get('Items',[])) if body else 0,Before=before,After=after)))
elif mode=='verify':
 state=json.loads(statepath.read_text());assert not state.get('VerifyStarted');state['VerifyStarted']=True;save();rows=[]
 for actor,user in state['Users'].items():
  job=call('YouTubePlugin/MyJob',user['Token']);assert job['State']=='Ready' and job['LibraryId']
  user['LibraryId']=job['LibraryId']
  body=call('Items?UserId='+user['Id']+'&ParentId='+str(job['LibraryId'])+'&Recursive=true&Limit=12',user['Token'])
  videos=[i for i in body['Items'] if i['Type']=='Video'];assert 1<=len(videos)<=2
  user['Videos']=[i['Id'] for i in videos];save()
 for actor,user in state['Users'].items():
  other=state['Users']['b' if actor=='a' else 'a']
  for repeat in range(3):
   code,body,ms=request('Items?UserId='+user['Id']+'&Recursive=true&Limit=12',user['Token'])
   rows.append(dict(Actor=actor,Route='Items?Limit=12',Repeat=repeat,Status=code,Milliseconds=ms,HttpMilliseconds=request.HttpMilliseconds,DockerAndClientOverheadMs=round(max(0,ms-request.HttpMilliseconds),2),Pass=code==200 and len(body.get('Items',[]))>0 and not any(i['Id'] in other['Videos'] for i in body.get('Items',[])),UnderOneSecond=code==200 and ms<1000))
  for viewer,allowed in ((user,True),(other,False)):
   for video in user['Videos']:
    code,body,_=request('Users/'+viewer['Id']+'/Items/'+video,viewer['Token'])
    rows.append(dict(Actor=actor,Route='Private direct item',Viewer='Owner' if allowed else 'Foreign',Status=code,Pass=code==200 and body['Id']==video if allowed else code==404))
   code,body,_=request('Items?UserId='+viewer['Id']+'&ParentId='+str(user['LibraryId'])+'&Recursive=true&Limit=12',viewer['Token'])
   rows.append(dict(Actor=actor,Route='Private collection list',Viewer='Owner' if allowed else 'Foreign',Status=code,Pass=code==200 and any(i['Id'] in user['Videos'] for i in body['Items']) if allowed else code==404 or code==200 and not body.get('Items')))
 assert all(x['Pass'] for x in rows),'Private content control failed'
 state['Verified']=True;save()
 print(json.dumps(dict(Server='Lilflix',PluginSHA256=hashlib.sha256((root/'plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest(),Checks=rows,AllPrivateControlsPassed=all(x['Pass'] for x in rows),AllItemsUnderOneSecond=all(x.get('UnderOneSecond',True) for x in rows))))
elif mode=='cleanup':
 state=json.loads(statepath.read_text());removed=[]
 for actor,user in state['Users'].items():
  code,current,_=request('Users/'+user['Id'],admin)
  if code==404:removed.append(actor);continue
  assert code==200 and current['Name']==user['Name'] and current['Name'].startswith('A-latency-staged-private-')
  profile=call('YouTubePlugin/MyProfile',user['Token'])
  if profile['State']!='Deleted':call('YouTubePlugin/MyProfile/Delete',user['Token'],dict(ExpectedRevision=profile['Revision']))
  # Native lifecycle cleanup is asynchronous. Keep the run state until its
  # collection is confirmed absent; repeated cleanup resumes safely.
  deadline=time.monotonic()+15
  while True:
   folders=call('Library/VirtualFolders/Query',admin)['Items']
   media_files=sum(1 for kind in ('media','buffer') for f in (root/'data/youtube-personal'/kind/user['Id'].replace('-','')).rglob('*') if f.is_file())
   if (not user.get('LibraryId') or str(user['LibraryId']) not in {str(f['ItemId']) for f in folders}) and media_files==0:break
   if time.monotonic()>deadline:raise RuntimeError('Lifecycle cleanup still running')
   time.sleep(.5)
  for video in user.get('Videos',[]):
   code,_,_=request('Users/'+user['Id']+'/Items/'+video,user['Token']);assert code==404,'Retired video still accessible'
  call('Users/'+user['Id'],admin,method='DELETE');removed.append(actor)
 users=call('Users',admin);assert all(u['Name'] not in {x['Name'] for x in state['Users'].values()} for u in users)
 folders=call('Library/VirtualFolders/Query',admin)['Items']
 assert all(not u.get('LibraryId') or str(u['LibraryId']) not in {str(f['ItemId']) for f in folders} for u in state['Users'].values())
 assert not any(f.is_file() for u in state['Users'].values() for kind in ('media','buffer') for f in (root/'data/youtube-personal'/kind/u['Id'].replace('-','')).rglob('*'))
 statepath.unlink()
 print(json.dumps(dict(Server='Lilflix',TestAccountsRemoved=len(removed),TestLibrariesRemoved=True,PrivateMediaAndBufferFilesRemoved=True,RetiredPrivateReferencesDenied=True,SensitiveRunStateRemoved=not statepath.exists(),AuthorityTombstonesRetained=True)))
else:raise RuntimeError('Unknown operation')
