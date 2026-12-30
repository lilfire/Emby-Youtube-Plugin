"""Real HTTP profile wait timeout and TCP reset while queued; fixture-held gate.

This does not replace the separate native writer/backpressure/load requirement.
"""
import argparse, atexit, hashlib, json, os, pathlib, socket, struct, time, urllib.error, urllib.request

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--platform',choices=('Windows','Linux'),default='Linux')
a=p.parse_args(); fixture=a.fixture.resolve(strict=True)
assert fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin')
linux=a.platform=='Linux'; port=18182 if linux else 18180
output=fixture/'owner-wait.json'; assert not output.exists()
admin=json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
state=json.loads((fixture/'client-state.json' if linux else root/'verification/PersonalChannels/bin/native-client-state.json').read_text(encoding='utf-8-sig'))
assert pathlib.Path(state['FixtureRoot']).resolve()==fixture
base=f'http://127.0.0.1:{port}/emby/'
plugins=fixture/('plugins' if linux else 'data/plugins')
paths=list((root/'src').rglob('*.cs'))+list(root.glob('*.csproj'))+list((root/'verification/FollowUp/D/Closure/Fixture').glob('*.cs'))+list((root/'verification/FollowUp/B/Fixture').glob('*.cs'))
paths+=[pathlib.Path(__file__).resolve(),root/'verification/FollowUp/D/Closure/Run-LinuxWait.ps1']
def hashes(): return {path.relative_to(root).as_posix():hashlib.sha256(path.read_bytes()).hexdigest().upper() for path in paths}
paths += [root/'verification/FollowUp/D/Closure'/name for name in ('FixturePaths.py','Locations.ps1','Run-OwnerWait.ps1')]
if linux: paths += [root/'verification/FollowUp/D/Closure'/name for name in ('docker_control.py','Linux-Clients.py','Prepare-Linux.py')]
paths += [p for p in (root/'RuntimeAdapters').rglob('*') if p.suffix in ('.cs','.csproj') and not {'bin','obj'}.intersection(p.relative_to(root).parts)]
version=None
before=hashes(); rows=[]; users={}; published={}; completed=False
def persist():
    output.write_text(json.dumps(dict(Completed=completed,DClosed=False,Platform=a.platform,EmbyVersion=version,FixtureHeldOwnerGate=True,
        SourceSHA256=before,SourcesUnchanged=before==hashes(),
        PluginSHA256=hashlib.sha256((plugins/'Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper(),
        FixtureSHA256=hashlib.sha256((plugins/'FollowUpBFixture.dll').read_bytes()).hexdigest().upper(),Observations=rows),indent=2)+'\n')
atexit.register(persist)
def request(path,token=admin,method='GET',body=None):
    data=json.dumps(body).encode() if body is not None else None
    headers={'X-Emby-Token':token,'Content-Type':'application/json','Authorization':'MediaBrowser Client="D owner wait",Device="Isolated",DeviceId="d-owner-wait",Version="1"'}
    try: response=urllib.request.urlopen(urllib.request.Request(base+path,data=data,headers=headers,method=method),timeout=40)
    except urllib.error.HTTPError as error: response=error
    with response:
        payload=response.read()
        try: result=json.loads(payload)
        except (ValueError,UnicodeDecodeError): result=None
        return response.status,payload,result
def call(path,token=admin,method='GET',body=None):
    status,_,result=request(path,token,method,body)
    assert status in (200,204),'HTTP '+str(status)+' '+path.split('?')[0]
    return result
def check(name,passed,**details):
    rows.append(dict(Check=name,Passed=bool(passed),**details)); assert passed,name
def waiters(target,seconds=5):
    deadline=time.monotonic()+seconds
    while time.monotonic()<deadline:
        value=call('FollowUpD/OwnerWait')
        if value['Waiting']==target: return value
        time.sleep(.025)
    raise AssertionError('Owner waiter observation deadline')
def media(item,token): return request('Videos/'+item+'/stream.mp4?Static=true',token)
try:
    version=call('System/Info/Public')['Version']; assert version=='4.10.1.0'
    call('PersonalChannelsFixture/ProductionServiceGate',method='POST',body={'DisableExperimentalGuard':True})
    call('FollowUpB/SoftwareFixture',method='POST',body={})
    for owner in ('a','b'):
        user=next(value for value in state['Users'] if value['Owner']==owner)
        login=call('Users/AuthenticateByName',method='POST',body={'Username':user['Name'],'Pw':''})
        users[owner]=dict(Id=user['UserId'],Token=login['AccessToken'])
        policy=call('Users/'+user['UserId'])['Policy']; policy['EnableAllFolders']=True
        call('Users/'+user['UserId']+'/Policy',method='POST',body=policy)
        call('YouTubePlugin/MyProfile',users[owner]['Token'],'POST',{'ExpectedRevision':0,'Channels':['UC'+owner*22]})
        library=next(value for value in state['Libraries'] if value['Owner']==owner)
        source=library['Folder'].rstrip('/')+'/PrivateNativeVideo_'+owner+'_client.mp4' if linux else str(pathlib.Path(library['Folder'])/('PrivateNativeVideo_'+owner+'_client.mp4'))
        published[owner]=call('FollowUpB/Publish',method='POST',body={'OwnerUserId':user['UserId'],'Source':source,'VideoId':'DWait'+owner.upper()+'00001'})
        check('Actual private owner source is playable',media(published[owner]['VideoId'],users[owner]['Token'])[0]==200,Owner=owner)
    ordinary=str(next(value for value in state['Libraries'] if value['Owner']=='a')['VideoId'])
    status,public_bytes,_=media(ordinary,users['b']['Token']); assert status==200
    before_profile=call('YouTubePlugin/MyProfile',users['a']['Token'])
    holder=call('FollowUpD/OwnerWait',method='POST',body={'OwnerUserId':users['a']['Id']})
    check('Fixture holds actual A gate with production 30-second maximum',holder['Held'] and holder['Waiting']==0 and holder['MaximumWaitSeconds']==30)
    body=json.dumps({'ExpectedRevision':before_profile['Revision']}).encode()
    sock=socket.create_connection(('127.0.0.1',port),timeout=5)
    try:
        header=(f'POST /emby/YouTubePlugin/MyProfile/Delete HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nX-Emby-Token: '+users['a']['Token']+
            '\r\nContent-Type: application/json\r\nContent-Length: '+str(len(body))+'\r\nConnection: close\r\n\r\n').encode()
        sock.sendall(header+body)
        queued=waiters(1); check('Real TCP delete reaches contended production waiter',queued['Held'])
        sock.setsockopt(socket.SOL_SOCKET,socket.SO_LINGER,struct.pack('HH' if os.name=='nt' else 'ii',1,0)); aborted=time.monotonic()
    finally: sock.close()
    cancelled=waiters(0)
    check('TCP reset cancels queued mutation while original holder remains',cancelled['Held'] and time.monotonic()-aborted<5,ElapsedSeconds=time.monotonic()-aborted)
    check('Cancelled HTTP mutation leaves profile unchanged',call('YouTubePlugin/MyProfile',users['a']['Token'])==before_profile)
    status,_,_=media(published['b']['VideoId'],users['b']['Token'])
    check('Private B remains playable with A gate held',status==200)
    check('Ordinary source remains exact with A gate held',media(ordinary,users['b']['Token'])[1]==public_bytes)
    bp=call('YouTubePlugin/MyProfile',users['b']['Token'])
    updated=call('YouTubePlugin/MyProfile',users['b']['Token'],'POST',{'ExpectedRevision':bp['Revision'],'Channels':bp['Channels']})
    check('B profile persists independently of A contention',updated['Revision']==bp['Revision']+1)
    started=time.monotonic()
    status,_,result=request('YouTubePlugin/MyProfile/Delete',users['a']['Token'],'POST',{'ExpectedRevision':before_profile['Revision']})
    elapsed=time.monotonic()-started
    check('Actual HTTP mutation returns ProfileBusy at production timeout',status==503 and result['ErrorCode']=='ProfileBusy' and 29<=elapsed<35,Status=status,ElapsedSeconds=elapsed)
    check('Timed-out HTTP mutation leaves profile unchanged',call('YouTubePlugin/MyProfile',users['a']['Token'])==before_profile)
    terminal=waiters(0)
    check('Timed-out waiter never releases original gate',terminal['Held'])
    call('FollowUpD/OwnerWait',method='POST',body={'Release':True})
    deleted=call('YouTubePlugin/MyProfile/Delete',users['a']['Token'],'POST',{'ExpectedRevision':before_profile['Revision']})
    check('Retry with same expected revision succeeds after holder release',deleted['State']=='Deleted')
    check('Private A reference is denied after successful retry',media(published['a']['VideoId'],users['a']['Token'])[0] in (401,403,404))
    check('Private B remains playable after A deletion',media(published['b']['VideoId'],users['b']['Token'])[0]==200)
    completed=True
finally:
    scenario_done=completed; completed=False
    call('FollowUpD/OwnerWait',method='POST',body={'Release':True})
    for owner in users:
        profile=call('YouTubePlugin/MyProfile',users[owner]['Token'])
        if profile['Revision'] and profile['State']!='Deleted':
            call('YouTubePlugin/MyProfile/Delete',users[owner]['Token'],'POST',{'ExpectedRevision':profile['Revision']})
        if owner in published: call('FollowUpB/Retire',method='POST',body={'OwnerUserId':users[owner]['Id']})
    if scenario_done: check('Production and test sources remained stable',hashes()==before)
    completed=scenario_done
