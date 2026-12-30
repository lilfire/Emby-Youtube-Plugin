"""Actual native TCP media backpressure, abort, revocation and bounded load.

Real native publication of synthetic buffered MP4; no reader/access replacement.
"""
import argparse, atexit, concurrent.futures, hashlib, json, os, pathlib, socket, struct, subprocess, threading, time, urllib.error, urllib.request
root=pathlib.Path(__file__).resolve().parents[4]
p=argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,required=True); p.add_argument('--container')
p.add_argument('--platform',choices=('Linux','Windows'),default='Linux')
p.add_argument('--load-seconds',type=int,default=300)
a=p.parse_args(); fixture=a.fixture.resolve(strict=True)
linux=a.platform=='Linux'
from FixturePaths import owned as owned_fixture
external=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve()
external_owned=owned_fixture(fixture,'d-closure-pressure-20261027-') and fixture.name.removeprefix('d-closure-pressure-20261027-').isdigit()
assert (fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin') or external_owned) and 0<=a.load_seconds<=600
if linux: assert a.container and a.container.startswith('codex-emby-d-source-')
output=fixture/'backpressure.json'; assert not output.exists()
admin=json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
state=json.loads((fixture/'client-state.json').read_text(encoding='utf-8-sig')); assert pathlib.Path(state['FixtureRoot']).resolve()==fixture
port=18182 if linux else 18180
base=f'http://127.0.0.1:{port}/emby/'; size=64*1024*1024
plugins=fixture/('plugins' if linux else 'data/plugins')
personal=fixture/'data/data/youtube-personal'
paths=list((root/'src').rglob('*.cs'))+list(root.glob('*.csproj'))+list((root/'verification/FollowUp/D/Closure/Fixture').glob('*.cs'))+list((root/'verification/FollowUp/B/Fixture').glob('*.cs'))
paths+=[pathlib.Path(__file__).resolve(),root/'verification/FollowUp/D/Closure/Run-LinuxBackpressure.ps1',root/'verification/FollowUp/D/Closure/Run-WindowsBackpressure.ps1']
def hashes(): return {path.relative_to(root).as_posix():hashlib.sha256(path.read_bytes()).hexdigest().upper() for path in paths}
paths+=[root/'verification/FollowUp/D/Closure'/name for name in ('FixturePaths.py','Locations.ps1')]
if linux: paths+=[root/'verification/FollowUp/D/Closure'/name for name in ('Prepare-Linux.py','Linux-Clients.py','docker_control.py')]
paths += [p for p in (root/'RuntimeAdapters').rglob('*') if p.suffix in ('.cs','.csproj') and not {'bin','obj'}.intersection(p.relative_to(root).parts)]
version=None
before=hashes(); rows=[]; users={}; published={}; sockets=[]; completed=False; cleanup={}; load={}; replacement_stats={}; lock=threading.Lock()
def digest(data): return hashlib.sha256(data).hexdigest().upper()
def persist():
    output.write_text(json.dumps(dict(Completed=completed,DClosed=False,Platform=a.platform,EmbyVersion=version,SourceBytes=size,RequestedLoadSeconds=a.load_seconds,
        RealTCP=True,ReaderObservationOnly=True,FixtureBufferedSource=True,SourceSHA256=before,SourcesUnchanged=before==hashes(),
        PluginSHA256=digest((plugins/'Emby.YouTubePlugin.dll').read_bytes()),FixtureSHA256=digest((plugins/'FollowUpBFixture.dll').read_bytes()),
        Published={owner:value['VideoId'] for owner,value in published.items()},Observations=rows,Load=load,Cleanup=cleanup,ReplacementStats=replacement_stats),indent=2)+'\n')
atexit.register(persist)
def request(path,token=admin,method='GET',body=None,headers=None):
    h={'X-Emby-Token':token,'Content-Type':'application/json','Authorization':'MediaBrowser Client="D pressure",Device="Isolated",DeviceId="d-pressure",Version="1"'}
    if headers: h.update(headers)
    data=json.dumps(body).encode() if body is not None else None
    try: response=urllib.request.urlopen(urllib.request.Request(base+path,data=data,headers=h,method=method),timeout=20)
    except urllib.error.HTTPError as error: response=error
    with response:
        payload=response.read()
        try: value=json.loads(payload)
        except (ValueError,UnicodeDecodeError): value=None
        return response.status,payload,value,dict(response.headers)
def call(path,token=admin,method='GET',body=None):
    status,_,value,_=request(path,token,method,body); assert status in (200,204),'HTTP '+str(status)+' '+path.split('?')[0]
    return value
def check(name,passed,**details):
    with lock: rows.append(dict(Check=name,Passed=bool(passed),**details))
    assert passed,name
from docker_control import command as docker_command
def docker(*args): return subprocess.check_output(docker_command(list(args)),stderr=subprocess.PIPE,timeout=30)
def windows_read_shared(path):
    # Observe a complete old/new file without denying the server's atomic
    # replacement, unlike the CRT's ordinary read sharing on Windows.
    import ctypes, msvcrt
    kernel=ctypes.WinDLL('kernel32',use_last_error=True)
    create=kernel.CreateFileW; create.argtypes=[ctypes.c_wchar_p,ctypes.c_uint32,ctypes.c_uint32,ctypes.c_void_p,ctypes.c_uint32,ctypes.c_uint32,ctypes.c_void_p]; create.restype=ctypes.c_void_p
    deadline=time.monotonic()+1
    while True:
        handle=create(str(path),0x80000000,7,None,3,0x80,None)
        if handle!=ctypes.c_void_p(-1).value:
            descriptor=msvcrt.open_osfhandle(handle,os.O_RDONLY|os.O_BINARY)
            with os.fdopen(descriptor,'rb') as stream: return stream.read()
        error=ctypes.get_last_error()
        if error not in (2,5,32,33) or time.monotonic()>=deadline: raise ctypes.WinError(error)
        time.sleep(.01)
def ledger():
    data=docker('exec',a.container,'cat','/config/data/youtube-personal/video-provenance/sync-provenance.json') if linux else windows_read_shared(personal/'video-provenance/sync-provenance.json')
    return json.loads(data)['Entries']
def progress(): return call('FollowUpD/TransferProgress')
def active(bindings):
    states={entry['Identity']['JobItemId']:entry['State'] for entry in ledger() if entry['Identity']['JobItemId'] in bindings}
    assert len(states)==len(bindings) and all(value=='Ready' for value in states.values()),'Native body already ended before client action'
    return states
def close(sock,reset=False):
    if reset: sock.setsockopt(socket.SOL_SOCKET,socket.SO_LINGER,struct.pack('HH' if os.name=='nt' else 'ii',1,0))
    else:
        try: sock.shutdown(socket.SHUT_RDWR)
        except OSError: pass
    sock.close()
def purged(bindings):
    deadline=time.monotonic()+10
    while time.monotonic()<deadline:
        entries={entry['Identity']['JobItemId']:entry for entry in ledger()}
        if all(binding in entries and entries[binding]['State']=='Purged' for binding in bindings): return True
        time.sleep(.05)
    return False
def open_prefix(kind):
    route=('Videos/'+published['a']['VideoId']+'/stream.mp4?Static=true' if kind=='video' else
        'Audio/'+published['a']['VideoId']+'/stream.mp4?Static=true' if kind=='audio' else 'Items/'+published['a']['VideoId']+'/Download')
    sock=socket.socket(); sock.setsockopt(socket.SOL_SOCKET,socket.SO_RCVBUF,4096); sock.settimeout(15); sock.connect(('127.0.0.1',port))
    with lock: sockets.append(sock)
    wire=('GET /emby/'+route+f' HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nX-Emby-Token: '+users['a']['Token']+'\r\nConnection: close\r\n\r\n').encode()
    sock.sendall(wire); header=bytearray()
    while not header.endswith(b'\r\n\r\n'):
        value=sock.recv(1); assert value,'Native closed before headers'; header.extend(value); assert len(header)<16384
    lines=header.decode('iso-8859-1').split('\r\n'); fields=dict(line.split(': ',1) for line in lines[1:] if ': ' in line)
    assert lines[0].split()[1]=='200' and int(fields['Content-Length'])==size,'Native owner response contract'
    prefix=bytearray()
    while len(prefix)<128:
        part=sock.recv(128-len(prefix)); assert part,'Native closed before original prefix'; prefix.extend(part)
    with large_source.open('rb') as expected: assert prefix==expected.read(128),'Native original prefix mismatch'
    return sock,prefix

def active_readers(known,count):
    deadline=time.monotonic()+8; previous=None; equal=0
    while time.monotonic()<deadline:
        snap=progress(); selected=[row for row in snap['Readers'] if row['BindingId'] not in known and row['Position'] is not None and row['Position']>=128]
        assert not snap['Held'] and snap['Waiting']==0,'Body retained owner gate'
        if len(selected)>=count:
            positions={row['BindingId']:row['Position'] for row in selected}
            assert len(positions)==count, 'Expected one binding per active native response'
            if positions==previous: equal+=1
            else: equal=0
            previous=positions
            if equal>=2:
                assert all(128<=value<size for value in positions.values()),'Native completed unread source'
                active(positions)
                return positions
        time.sleep(.3)
    raise AssertionError('Native backpressure plateau deadline')
def open_transfer(kind='video'):
    known={entry['Identity']['JobItemId'] for entry in ledger()} if (fixture/'pressure-ready.marker').exists() else set()
    sock,prefix=open_prefix(kind)
    positions=active_readers(known,1)
    (fixture/'pressure-ready.marker').touch()
    return sock,prefix,positions
def control(label):
    status,payload,_,_=request('Videos/'+published['b']['VideoId']+'/stream.mp4?Static=true',users['b']['Token'])
    check('Private B remains exact during native backpressure',status==200 and digest(payload)==b_hash,Stage=label,Status=status,Bytes=len(payload))
    status,payload,_,_=request('Videos/'+ordinary+'/stream.mp4?Static=true',users['b']['Token'])
    check('Ordinary native source remains exact during backpressure',status==200 and digest(payload)==public_hash,Stage=label)
    profile=call('YouTubePlugin/MyProfile',users['b']['Token']); started=time.monotonic()
    saved=call('YouTubePlugin/MyProfile',users['b']['Token'],'POST',{'ExpectedRevision':profile['Revision'],'Channels':profile['Channels']})
    check('B profile persists without waiting for unread A',saved['Revision']==profile['Revision']+1 and time.monotonic()-started<3,Stage=label,ElapsedSeconds=time.monotonic()-started)
def revoked(label,mutate):
    sock,prefix,positions=open_transfer(); check('Actual unread native body reaches backpressure',True,Stage=label,ReadPositions=positions,NativeStates=active(positions))
    control(label); active(positions); started=time.monotonic(); mutate(); elapsed=time.monotonic()-started
    check('Authority mutation completes while A client is unread',elapsed<3,Stage=label,ElapsedSeconds=elapsed)
    cutoff=progress(); limit=max(row['Position'] or 0 for row in cutoff['Readers'] if row['BindingId'] in positions)+65536
    received=bytearray(prefix); sock.settimeout(8)
    try:
        while True:
            try: part=sock.recv(65536)
            except ConnectionResetError: break
            if not part: break
            received.extend(part); assert len(received)<=size
    finally: close(sock)
    with large_source.open('rb') as expected: same=received==expected.read(len(received))
    check('Revoked native body ends at authorized buffered prefix',same and 128<=len(received)<=limit and len(received)<size,Stage=label,ReceivedBytes=len(received),ReadBound=limit,SHA256=digest(received))
    folder=fixture/'received-backpressure'; folder.mkdir(exist_ok=True); artifact=folder/(label+'.bin'); artifact.write_bytes(received)
    check('Revoked native writer releases frozen source',purged(positions),Stage=label,Artifact=artifact.relative_to(fixture).as_posix())
def fresh(label):
    status,payload,_,headers=request('Videos/'+published['a']['VideoId']+'/stream.mp4?Static=true',users['a']['Token'],headers={'Range':'bytes=0-1048575'})
    with large_source.open('rb') as expected: same=payload==expected.read(1048576)
    check('Restored owner receives exact native range',status==206 and same and len(payload)==1048576,Stage=label,
        Status=status,Bytes=len(payload),ContentRange=next((value for name,value in headers.items() if name.lower()=='content-range'),None))
try:
    version=call('System/Info/Public')['Version']; assert version=='4.10.1.0'
    call('PersonalChannelsFixture/ProductionServiceGate',method='POST',body={'DisableExperimentalGuard':True}); call('FollowUpB/SoftwareFixture',method='POST',body={})
    scratch=fixture/'d-pressure'; scratch.mkdir(); large_source=scratch/'PrivateNativeVideo_a_large.mp4'
    source_paths={owner:(fixture/('d-native-media/'+owner)/('PrivateNativeVideo_'+owner+'_client.mp4') if linux else
        pathlib.Path(next(value for value in state['Libraries'] if value['Owner']==owner)['Folder'])/('PrivateNativeVideo_'+owner+'_client.mp4')) for owner in ('a','b')}
    seed=source_paths['a']; large_source.write_bytes(seed.read_bytes())
    with large_source.open('r+b') as stream: stream.truncate(size)
    for owner in ('a','b'):
        user=next(value for value in state['Users'] if value['Owner']==owner)
        login=call('Users/AuthenticateByName',method='POST',body={'Username':user['Name'],'Pw':''}); users[owner]=dict(Id=user['UserId'],Token=login['AccessToken'],Name=user['Name'])
        policy=call('Users/'+user['UserId'])['Policy']; policy['EnableAllFolders']=True; policy['EnableContentDownloading']=True
        call('Users/'+user['UserId']+'/Policy',method='POST',body=policy)
        call('YouTubePlugin/MyProfile',users[owner]['Token'],'POST',{'ExpectedRevision':0,'Channels':['UC'+owner*22]})
        source=('/config/d-pressure/'+large_source.name if owner=='a' else '/config/d-native-media/b/PrivateNativeVideo_b_client.mp4') if linux else str(large_source if owner=='a' else source_paths['b'])
        published[owner]=call('FollowUpB/Publish',method='POST',body={'OwnerUserId':user['UserId'],'Source':source,'VideoId':'DPress'+owner.upper()+'0001'})
        assert published[owner]['ContentProofRecorded']
    b_hash=digest(source_paths['b'].read_bytes())
    ordinary=str(next(value for value in state['Libraries'] if value['Owner']=='a')['VideoId']); public_hash=digest(seed.read_bytes())
    call('FollowUpD/TransferProgress',method='POST',body={'ItemId':int(published['a']['VideoId'])})
    for kind,reset in [('video',False),('audio',True),('download',True)]:
        sock,prefix,positions=open_transfer(kind); check('Unread native transport demonstrably stalls before EOF',True,Transport=kind,ReadPositions=positions,NativeStates=active(positions))
        control(kind); active(positions); started=time.monotonic(); close(sock,reset)
        check('Actual native client abort releases every source binding',purged(positions),Transport=kind,Action='Reset' if reset else 'Shutdown',ElapsedSeconds=time.monotonic()-started)
    policy=call('Users/'+users['a']['Id'])['Policy']
    def disable():
        policy['IsDisabled']=True; call('Users/'+users['a']['Id']+'/Policy',method='POST',body=policy)
        assert call('Users/'+users['a']['Id'])['Policy']['IsDisabled']
    revoked('Disabled',disable)
    policy['IsDisabled']=False; call('Users/'+users['a']['Id']+'/Policy',method='POST',body=policy)
    login=call('Users/AuthenticateByName',method='POST',body={'Username':users['a']['Name'],'Pw':''}); users['a']['Token']=login['AccessToken']; fresh('Reenabled')
    revoked('Credential',lambda:call('FollowUpB/RevokeReceiverCredential',users['a']['Token'],'POST',{}))
    login=call('Users/AuthenticateByName',method='POST',body={'Username':users['a']['Name'],'Pw':''}); users['a']['Token']=login['AccessToken']; fresh('NewCredential')
    started=time.monotonic(); counts=[0,0]; checkpoints=[]
    # The owner semaphore belongs to A, not to a particular socket. Both
    # concurrent requests must have crossed admission before asserting that
    # no body holds it. Pin two distinct readers through three equal samples,
    # exact B/public transfers and a profile save before aborting either.
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
        while time.monotonic()-started<a.load_seconds:
            known={entry['Identity']['JobItemId'] for entry in ledger()}
            tasks=[pool.submit(open_prefix,'video') for _ in range(2)]
            pair=[t.result() for t in tasks]
            positions=active_readers(known,2)
            control('Load')
            states=active(positions)
            snap=progress()
            assert not snap['Held'] and snap['Waiting']==0,'Paired stalled writers retained owner gate'
            # The Docker TCP bridge can absorb another window of data after
            # a plateau, even when the clients never read past byte 128.
            # Observe a second plateau on the same live bindings and retain
            # all three positions. EOF, reversal and a lost reader all fail.
            during={x['BindingId']:x['Position'] for x in snap['Readers'] if x['BindingId'] in positions}
            after=active_readers(known,2)
            assert positions.keys()==during.keys()==after.keys()
            assert all(128<=positions[b]<=during[b]<=after[b]<size for b in positions)
            assert states==active(after)
            reset=counts[0]%2
            for index,(sock,_) in enumerate(pair): close(sock,index==reset)
            assert purged(positions),'Load source cleanup deadline'
            counts=[count+1 for count in counts]
            point=dict(ElapsedSeconds=time.monotonic()-started,Cycles=counts,ReadPositions=positions,
                NativeStates=states,Held=snap['Held'],Waiting=snap['Waiting'],ResetWorker=reset,Purged=True,
                DuringControl=during,EndPositions=after)
            checkpoints.append(point)
            (fixture/'backpressure-progress.json').write_text(json.dumps(point)+'\n')
    load=dict(ElapsedSeconds=time.monotonic()-started,Workers=2,Cycles=counts,Checkpoints=checkpoints)
    if a.load_seconds: check('Native parallel abort workload completes without source leaks',all(count>0 for count in counts),Load=load)
    def delete():
        profile=call('YouTubePlugin/MyProfile',users['a']['Token']); call('YouTubePlugin/MyProfile/Delete',users['a']['Token'],'POST',{'ExpectedRevision':profile['Revision']})
    revoked('Deleted',delete); control('AfterDelete')
    check('New request to deleted original is denied',request('Videos/'+published['a']['VideoId']+'/stream.mp4?Static=true',users['a']['Token'])[0] in (401,403,404))
    completed=True
finally:
    scenario=completed; completed=False
    for sock in sockets:
        try: close(sock,True)
        except OSError: pass
    if 'a' in users:
        policy=call('Users/'+users['a']['Id'])['Policy']
        if policy['IsDisabled']: policy['IsDisabled']=False; call('Users/'+users['a']['Id']+'/Policy',method='POST',body=policy)
    for owner in users:
        login=call('Users/AuthenticateByName',method='POST',body={'Username':users[owner]['Name'],'Pw':''}); users[owner]['Token']=login['AccessToken']
        profile=call('YouTubePlugin/MyProfile',users[owner]['Token'])
        if profile['State']!='Deleted': call('YouTubePlugin/MyProfile/Delete',users[owner]['Token'],'POST',{'ExpectedRevision':profile['Revision']})
        if owner in published:
            call('FollowUpB/Retire',method='POST',body={'OwnerUserId':users[owner]['Id']}); cleanup[owner+'Retired']=True
            absent=subprocess.run(docker_command(['exec',a.container,'test','-e',published[owner]['VideoPath']]),stdout=subprocess.DEVNULL,timeout=20).returncode if linux else int(not pathlib.Path(published[owner]['VideoPath']).exists())
            assert absent in (0,1); cleanup[owner+'PrivateSourceAbsentBeforeStop']=absent==1
    if published:
        entries=ledger(); cleanup['AllVideoBindingsPurged']=all(entry['State']=='Purged' for entry in entries)
        snapshot=progress(); replacement_stats={name:snapshot[name] for name in ('WindowsReplaceRetries','WindowsReplaceTimeouts')}
    if scenario: check('Production and harness remain stable',hashes()==before)
    completed=scenario and all(cleanup.values())
