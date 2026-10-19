"""One separately recorded retry of failed B download; same two users and budget."""
import pathlib,json,subprocess,sqlite3,hashlib,time,secrets,re,xml.etree.ElementTree as ET
root=pathlib.Path(TASK_ROOT);base=TASK_BASE
statepath=pathlib.Path('/tmp/emby-youtube-A-latency-private-20261019.json')
assert hashlib.sha256((root/'plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper()=='F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A'
state=json.loads(statepath.read_text());assert not state.get('RetriedB')
def call(route,token,body=None):
 args=['docker','exec','-i','emby_backup','curl','-sS','--max-time','8','-H','X-Emby-Token: '+token,'-H','Content-Type: application/json','-w','\n%{http_code}']
 if body is not None:args+=['-X','POST','--data-binary','@-']
 args+=[base+route]
 p=subprocess.run(args,input=json.dumps(body) if body is not None else None,capture_output=True,text=True,timeout=11)
 assert p.returncode==0
 raw,code=p.stdout.rsplit('\n',1);assert code=='200'
 return json.loads(raw)
a=state['Users']['a'];b=state['Users']['b']
ja=call('YouTubePlugin/MyJob',a['Token']);jb=call('YouTubePlugin/MyJob',b['Token'])
assert ja['State']=='Ready' and ja['CompletedVideos']==2
assert jb['State']=='Failed' and jb['CompletedVideos']==0 and jb['ErrorCode']=='RefreshFailed'
profile=call('YouTubePlugin/MyProfile',b['Token'])
assert profile['State']!='Deleted' and len(profile['Channels'])==1
# The first attempt remains failed. A profile save starts one new job under
# the existing unchanged server budget, with precisely the existing channel.
state['RetriedB']=True;state['FirstBAttempt']=dict(State=jb['State'],CompletedVideos=jb['CompletedVideos'],ErrorCode=jb['ErrorCode']);statepath.write_text(json.dumps(state));statepath.chmod(0o600)
updated=call('YouTubePlugin/MyProfile',b['Token'],dict(ExpectedRevision=profile['Revision'],Channels=profile['Channels']))
state['Users']['b']['Revision']=updated['Revision'];statepath.write_text(json.dumps(state));statepath.chmod(0o600)
print(json.dumps(dict(SeparateRetryStarted=True,Actor='b',FirstAttemptFailed=True,FirstAttemptCompletedVideos=0,SameAccounts=True,SameChannel=True,UnchangedMaxVideosPerOwner=2,NoItemsTimingsYet=True)))
