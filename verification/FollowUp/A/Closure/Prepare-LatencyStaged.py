"""Prepare one staged two-owner trial. No production calls, no retries."""
import pathlib,ast,json,hashlib
HERE=pathlib.Path(__file__).resolve().parent
s=(HERE/'Lilflix-LatencyRecheck.py').read_text(encoding='utf-8').replace('latency-recheck','latency-staged')
s=s.replace("state=dict(Users={},Stage='Creating',", "state=dict(Users={},Channel=channel,Stage='Creating',")
before="  profile=call('YouTubePlugin/MyProfile',token,dict(ExpectedRevision=0,Channels=[channel],ApiKey=key))"
assert s.count(before)==1
s=s.replace(before,"  if actor=='b':\n   state['Users'][actor]['Revision']=0;save();continue\n"+before)
s=s.replace("if mode in ('begin','warm','verify'):","if mode in ('begin','start-b','warm','verify'):")
s=s.replace("if mode=='begin':",'''if mode=='start-b':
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
elif mode=='begin':''')
before="  rows.append(dict(Actor=actor,State=job['State'],CompletedVideos=job['CompletedVideos'],TotalVideos=job['TotalVideos'],ErrorCode=job.get('ErrorCode')))"
assert s.count(before)==1
s=s.replace(before,"  if actor=='a' and job['State']=='Ready' and not state.get('AReadyObservedAt'):state['AReadyObservedAt']=time.time();save()\n"+before)
ast.parse(s);(HERE/'Lilflix-LatencyStaged.py').write_text(s,encoding='utf-8')
r=(HERE/'Run-LatencyRecheck.py').read_text(encoding='utf-8').replace('LATENCY-RECHECK','LATENCY-STAGED').replace('LatencyRecheck.py','LatencyStaged.py')
r=r.replace("('quiet','begin','poll','warm','verify','cleanup')","('quiet','begin','start-b','poll','warm','verify','cleanup')").replace("('begin','warm','verify')","('begin','start-b','warm','verify')")
r=r.replace("'begin':'BEGIN','poll'", "'begin':'BEGIN','start-b':'START-B','poll'")
ast.parse(r);(HERE/'Run-LatencyStaged.py').write_text(r,encoding='utf-8')
e=dict(PreparedOnly=True,NetworkCalls=0,CandidateSHA256='F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A',Files={n:hashlib.sha256((HERE/n).read_bytes()).hexdigest().upper() for n in ('Lilflix-LatencyStaged.py','Run-LatencyStaged.py','Lilflix-LatencyQuiet.py')},MaximumWarmItemsCalls=6,SingleVerifyGuard=True,BFirstJobOnlyAfterAReadyAnd60Seconds=True,AutomaticJobRetries=False)
(HERE/'LATENCY-STAGED-PREPARATION.json').write_text(json.dumps(e,indent=2),encoding='utf-8');print(json.dumps(e))
