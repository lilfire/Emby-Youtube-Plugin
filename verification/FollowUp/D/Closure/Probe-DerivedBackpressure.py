"""Native finite transcode/universal/HLS bodies: actual decoding and TCP abort."""
import argparse, atexit, concurrent.futures, hashlib, http.client, json, os, pathlib, socket, struct, subprocess, time, urllib.error, urllib.parse, urllib.request, uuid
from docker_control import command as docker_command, host_path, control as docker_control
root=pathlib.Path(__file__).resolve().parents[4]
p=argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,required=True); p.add_argument('--asset',type=pathlib.Path,required=True)
p.add_argument('--transport',action='append',choices=['dynamic','universal','adaptive','live_hls'])
p.add_argument('--revoke-only',action='store_true')
p.add_argument('--container')
p.add_argument('--plateau-timeout',type=float)
a=p.parse_args(); fixture=a.fixture.resolve(strict=True); asset=a.asset.resolve(strict=True)
linux=bool(a.container); port=18182 if linux else 18180
plateau_timeout=a.plateau_timeout if a.plateau_timeout is not None else (60 if linux else 8)
assert 1<=plateau_timeout<=120
assert not a.revoke_only or a.transport and len(a.transport)==1
from FixturePaths import owned as owned_fixture
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-Preview').resolve()
if linux:
    assert (fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin')
        or owned_fixture(fixture,'d-closure-linux-derived-preview-')) and a.container.startswith('codex-emby-d-derived-')
    inspection=json.loads(subprocess.check_output(docker_command(['inspect',a.container]),text=True,timeout=20))[0]
    assert inspection['State']['Running'] and inspection['Config']['Image'] in ('emby/embyserver:4.10.1.0','codex-emby-d-verified:4.10.1.0')
    image_details=json.loads(subprocess.check_output(docker_command(['image','inspect',inspection['Image']]),text=True,timeout=20))[0]
    image_proof=None
    if inspection['Config']['Image']=='codex-emby-d-verified:4.10.1.0':
        image_proof=json.loads((storage/'d-linux-image-preview-01/fresh-unpack.json').read_text())
        assert image_proof['Completed'] and image_proof['RegistryIndex']=='sha256:997e8c1ea1fde7d303eb455143e7be77dc4f20cb06acb11ffdcbcfaa87186ec2'
        assert image_details['RootFS']['Layers']==image_proof['ExpectedDiffIDs']
    assert inspection['HostConfig']['PortBindings']['18180/tcp']==[{'HostIp':'127.0.0.1','HostPort':'18182'}]
    assert any(m['Destination']=='/config' and host_path(m['Source']).resolve()==fixture for m in inspection['Mounts'])
    assert '/config/data/youtube-personal' in inspection['HostConfig']['Tmpfs'] and asset.parent==fixture/'d-assets'
else:
    assert owned_fixture(fixture,'d-closure-derived-preview-') and fixture.name.removeprefix('d-closure-derived-preview-').isdigit()
    assert asset.parent.parent==storage and asset.parent.name.startswith('d-derived-assets-preview-')

def native(path): return '/config/'+path.resolve().relative_to(fixture).as_posix() if linux else str(path)
def local(path):
    if not linux: return pathlib.Path(path)
    relative=pathlib.PurePosixPath(path).relative_to('/config'); assert '..' not in relative.parts
    return fixture.joinpath(*relative.parts)
proof=json.loads(asset.with_name('asset.json').read_text()); assert proof['Completed'] and hashlib.sha256(asset.read_bytes()).hexdigest().upper()==proof['SHA256']
output=fixture/'derived-backpressure.json'; assert not output.exists()
state=json.loads((fixture/'client-state.json').read_text(encoding='utf-8-sig')); assert pathlib.Path(state['FixtureRoot']).resolve()==fixture
admin=json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']; base='http://127.0.0.1:'+str(port)+'/emby/'
paths=list((root/'src').rglob('*.cs'))+list(root.glob('*.csproj'))+list((root/'verification/FollowUp/D/Closure/Fixture').glob('*.cs'))+list((root/'verification/FollowUp/B/Fixture').glob('*.cs'))
paths+=[pathlib.Path(__file__).resolve(),root/'verification/FollowUp/D/Closure/Run-WindowsDerived.ps1']
paths+=[root/'verification/FollowUp/D/Closure'/name for name in ('FixturePaths.py','Locations.ps1')]
paths += [p for p in (root/'RuntimeAdapters').rglob('*') if p.suffix in ('.cs','.csproj') and not {'bin','obj'}.intersection(p.relative_to(root).parts)]
if linux:
    paths += [root/'verification/FollowUp/D/Closure'/name for name in ('Run-LinuxDerived.ps1','Prepare-Linux.py','Linux-Clients.py','docker_control.py')]
    if docker_control(): paths.append(root/'verification/FollowUp/D/Closure/bin/native-docker-control.json')
if linux and image_proof: paths.append(root/'verification/FollowUp/D/Closure/Repack-NativeImage.py')
def hashes(): return {path.relative_to(root).as_posix():hashlib.sha256(path.read_bytes()).hexdigest().upper() for path in paths}
def digest(data): return hashlib.sha256(data).hexdigest().upper()
version=None
before=hashes(); rows=[]; users={}; published={}; sockets=[]; cleanup={}; diagnostics=None; completed=False
devices={admin:'d-derived-admin'}
def persist():
    plugin=fixture/('plugins' if linux else 'data/plugins')
    checkpoint=output.with_suffix('.json.tmp')
    checkpoint.write_text(json.dumps(dict(Completed=completed,DClosed=False,Platform='Linux' if linux else 'Windows',EmbyVersion=version,Asset=proof,SourceSHA256=before,SourcesUnchanged=hashes()==before,
        PluginSHA256=digest((plugin/'Emby.YouTubePlugin.dll').read_bytes()),FixtureSHA256=digest((plugin/'FollowUpBFixture.dll').read_bytes()),
        NativeImage=dict(ImageId=inspection['Image'],RequestedImage=inspection['Config']['Image'],RepackProof=image_proof) if linux else None,
        DockerControl=docker_control() if linux else None,PlateauObservationDeadlineSeconds=plateau_timeout,
        Transports=a.transport or ['dynamic','universal','adaptive','live_hls'],RevocationOnly=a.revoke_only,Observations=rows,Cleanup=cleanup,Diagnostics=diagnostics),indent=2)+'\n')
    checkpoint.replace(output)
atexit.register(persist)
def request(path,token=admin,method='GET',body=None,trace=None,device=None):
    device=device or devices[token]
    h={'X-Emby-Token':token,'Content-Type':'application/json','Authorization':'MediaBrowser Client="D derived IO",Device="Isolated",DeviceId="'+device+'",Version="1"'}
    if trace: h['X-D-Transfer-Trace']=trace
    data=json.dumps(body).encode() if body is not None else None
    try: response=urllib.request.urlopen(urllib.request.Request(base+path,data=data,headers=h,method=method),timeout=150)
    except urllib.error.HTTPError as error: response=error
    with response:
        try: payload=response.read()
        except http.client.IncompleteRead as error:
            check('Native derived response completes its declared length',False,ReceivedBytes=len(error.partial),MissingBytes=error.expected,Status=response.status)
            raise
        try: result=json.loads(payload)
        except (ValueError,UnicodeDecodeError): result=None
        return response.status,payload,result
def call(path,token=admin,method='GET',body=None):
    status,_,value=request(path,token,method,body); assert status in (200,204),'HTTP '+str(status)+' '+path.split('?')[0]
    return value
def check(name,passed,**detail):
    rows.append(dict(Check=name,Passed=bool(passed),**detail))
    # Preserve completed observations across host/process failure. A checkpoint
    # remains incomplete until the scenario and native cleanup are verified.
    persist()
    assert passed,name
def ledger():
    data=subprocess.check_output(docker_command(['exec',a.container,'cat','/config/data/youtube-personal/live-provenance/sync-provenance.json']),text=True,timeout=20) if linux else (fixture/'data/data/youtube-personal/live-provenance/sync-provenance.json').read_text()
    return json.loads(data)['Entries']
def progress(trace): return [row for row in call('FollowUpD/DerivedProgress')['Readers'] if row['Trace']==trace and row['Position'] is not None]
def decode(payload,label):
    folder=fixture/'received-derived'; folder.mkdir(exist_ok=True); path=folder/(label+'.bin'); path.write_bytes(payload)
    ffprobe=docker_command(['exec',a.container,'/bin/ffprobe']) if linux else [str(fixture/'server/system/ffprobe.exe')]
    ffmpeg=docker_command(['exec',a.container,'/bin/ffmpeg']) if linux else [str(fixture/'server/system/ffmpeg.exe')]
    probe=subprocess.run(ffprobe+['-v','error','-show_streams','-of','json',native(path)],capture_output=True,timeout=30)
    play=subprocess.run(ffmpeg+['-v','error','-xerror','-i',native(path),'-f','null','-'],capture_output=True,timeout=45)
    streams=json.loads(probe.stdout).get('streams',[]) if probe.returncode==0 else []
    result=dict(Artifact=path.relative_to(fixture).as_posix(),Bytes=len(payload),SHA256=digest(payload),ProbeExit=probe.returncode,DecodeExit=play.returncode,
        Streams=[dict(Type=s.get('codec_type'),Codec=s.get('codec_name')) for s in streams])
    check('Actual owner derived response decodes',bool(streams) and probe.returncode==play.returncode==0,Transport=label,Decoded=result)
def media(item,token): return request('Videos/'+item+'/stream.mp4?Static=true',token)
def controls(label):
    status,payload,_=media(published['b']['VideoId'],users['b']['Token']); check('B retains exact private bytes during derived IO',status==200 and digest(payload)==b_hash,Transport=label,Status=status,Bytes=len(payload),SHA256=digest(payload),ExpectedSHA256=b_hash)
    status,payload,_=media(ordinary,users['b']['Token']); check('Ordinary source retains exact bytes during derived IO',status==200 and digest(payload)==public_hash,Transport=label,Status=status,Bytes=len(payload),SHA256=digest(payload),ExpectedSHA256=public_hash)
    bp=call('YouTubePlugin/MyProfile',users['b']['Token']); started=time.monotonic()
    saved=call('YouTubePlugin/MyProfile',users['b']['Token'],'POST',{'ExpectedRevision':bp['Revision'],'Channels':bp['Channels']})
    check('B profile saves during unread derived body',saved['Revision']==bp['Revision']+1 and time.monotonic()-started<3,Transport=label,ElapsedSeconds=time.monotonic()-started)
def hls_segment(path,depth=0):
    assert depth<4
    status,payload,_=request(path,users['a']['Token']); assert status==200 and payload.startswith(b'#EXTM3U'),'Owner HLS manifest unavailable'
    values=[line for line in payload.decode().splitlines() if line and not line.startswith('#')]; assert values
    target=urllib.parse.urljoin(base+path,values[0]); assert target.startswith(base) and 'PersonalHlsReference=' in target
    target=target[len(base):]
    return hls_segment(target,depth+1) if urllib.parse.urlsplit(base+target).path.endswith('.m3u8') else target
def close(sock):
    sock.setsockopt(socket.SOL_SOCKET,socket.SO_LINGER,struct.pack('HH' if os.name=='nt' else 'ii',1,0)); sock.close()
def open_unread(path,label):
    trace=uuid.uuid4().hex; sock=socket.create_connection(('127.0.0.1',port),timeout=150); sock.setsockopt(socket.SOL_SOCKET,socket.SO_RCVBUF,4096); sockets.append(sock)
    header=('GET /emby/'+path+' HTTP/1.1\r\nHost: 127.0.0.1:'+str(port)+'\r\nX-Emby-Token: '+users['a']['Token']+'\r\nAuthorization: MediaBrowser Client="D derived IO",Device="Isolated",DeviceId="'+devices[users['a']['Token']]+'",Version="1"\r\nX-D-Transfer-Trace: '+trace+'\r\nConnection: close\r\n\r\n').encode()
    sock.sendall(header); header=bytearray()
    while not header.endswith(b'\r\n\r\n'):
        data=sock.recv(1); assert data,'Native closed before headers'; header.extend(data); assert len(header)<16384
    lines=header.decode('iso-8859-1').split('\r\n'); fields={name.lower():value for name,value in (line.split(': ',1) for line in lines[1:] if ': ' in line)}
    status=int(lines[0].split()[1]); length=int(fields.get('content-length','0'))
    # Size alone is insufficient: require the exact reader to plateau before
    # EOF below. Native universal audio caps this fixture to stereo/48 kHz.
    check('Derived native body is large enough for TCP backpressure',status==200 and length>1024*1024,Transport=label,Status=status,Length=length)
    prefix=bytearray()
    while len(prefix)<128:
        data=sock.recv(128-len(prefix)); assert data,'Native body prefix missing'; prefix.extend(data)
    started=time.monotonic(); deadline=started+plateau_timeout; old=None; equal=0; samples=[]
    while time.monotonic()<deadline:
        observed=progress(trace)
        if observed:
            row=observed[-1]; position=row['Position']
            samples.append(dict(ElapsedSeconds=time.monotonic()-started,Position=position,Length=row['Length'])); samples=samples[-32:]
            equal=equal+1 if position==old else 0; old=position
            if equal>=2:
                entries={entry['Identity']['JobItemId']:entry for entry in ledger()}
                assert entries[row['BindingId']]['State']=='Ready' and 128<=position<length
                encoded=local(row['Output']); assert encoded.is_relative_to(fixture/('private-live' if linux else 'data/private-live')) and encoded.exists()
                with encoded.open('rb') as stream: assert prefix==stream.read(128)
                check('Actual derived reader stalls with Ready output before EOF',True,Transport=label,Position=position,Length=length,Mode=row['Mode'],Samples=samples)
                return sock,row,bytes(prefix)
        time.sleep(.3)
    check('Actual derived reader stalls within observation deadline',False,Transport=label,DeadlineSeconds=plateau_timeout,Samples=samples)
try:
    version=call('System/Info/Public')['Version']; assert version=='4.10.1.0'
    call('PersonalChannelsFixture/ProductionServiceGate',method='POST',body={'DisableExperimentalGuard':True}); call('FollowUpB/SoftwareFixture',method='POST',body={})
    for owner in ('a','b'):
        user=next(value for value in state['Users'] if value['Owner']==owner)
        status,_,login=request('Users/AuthenticateByName',method='POST',body={'Username':user['Name'],'Pw':''},device='d-derived-'+owner)
        assert status==200
        users[owner]=dict(Id=user['UserId'],Token=login['AccessToken']); devices[login['AccessToken']]='d-derived-'+owner
        policy=call('Users/'+user['UserId'])['Policy']; policy['EnableAllFolders']=True
        call('Users/'+user['UserId']+'/Policy',method='POST',body=policy)
        call('YouTubePlugin/MyProfile',users[owner]['Token'],'POST',{'ExpectedRevision':0,'Channels':['UC'+owner*22]})
        library=next(value for value in state['Libraries'] if value['Owner']==owner)
        source=asset if owner=='a' else local(library['Folder'])/'PrivateNativeVideo_b_client.mp4'
        published[owner]=call('FollowUpB/Publish',method='POST',body={'OwnerUserId':user['UserId'],'Source':native(source),'VideoId':'DDeriv'+owner.upper()+'0001'})
        assert published[owner]['ContentProofRecorded']
    b_source=local(next(value for value in state['Libraries'] if value['Owner']=='b')['Folder'])/'PrivateNativeVideo_b_client.mp4'; b_hash=digest(b_source.read_bytes())
    source_a=next(value for value in state['Libraries'] if value['Owner']=='a'); ordinary=str(source_a['VideoId']); public_hash=digest((local(source_a['Folder'])/'PrivateNativeVideo_a_client.mp4').read_bytes())
    call('FollowUpD/DerivedProgress',method='POST',body={'ItemId':int(published['a']['VideoId'])})
    source=published['a']['VideoId']; options='VideoCodec=h264&AudioCodec=aac&VideoBitrate=50000000&AudioBitrate=128000&SegmentContainer=ts&SegmentLength=4'
    cases=[('dynamic','Videos/'+source+'/stream.mp4?Static=false&VideoCodec=mpeg4&AudioCodec=aac&VideoBitrate=50000000&AudioBitrate=128000'),
        ('universal','Audio/'+source+'/universal?Container=wav&AudioCodec=pcm_s16le&AudioChannels=8&AudioSampleRate=192000'),
        ('adaptive','Videos/'+source+'/master.m3u8?'+options),('live_hls','Videos/'+source+'/live.m3u8?'+options)]
    for label,path in cases:
        if a.transport and label not in a.transport: continue
        if label in ('adaptive','live_hls'): path=hls_segment(path)
        if a.revoke_only:
            sock,row,prefix=open_unread(path,label); controls(label)
            expected=local(row['Output']).read_bytes()
            position=progress(row['Trace'])[-1]['Position']
            limit=position+65536
            assert row['Position']<=position<len(expected)==row['Length']
            profile=call('YouTubePlugin/MyProfile',users['a']['Token']); started=time.monotonic()
            deleted=call('YouTubePlugin/MyProfile/Delete',users['a']['Token'],'POST',{'ExpectedRevision':profile['Revision']})
            check('Profile deletion completes during unread derived body',deleted['State']=='Deleted' and time.monotonic()-started<3,
                Transport=label,ElapsedSeconds=time.monotonic()-started)
            received=bytearray(prefix); sock.setsockopt(socket.SOL_SOCKET,socket.SO_RCVBUF,1024*1024); sock.settimeout(10)
            try:
                while True:
                    try: part=sock.recv(65536)
                    except ConnectionResetError: break
                    if not part: break
                    received.extend(part); assert len(received)<=len(expected)
            finally: close(sock)
            folder=fixture/'revoked-derived'; folder.mkdir(exist_ok=True); artifact=folder/(label+'.bin'); artifact.write_bytes(received)
            # Retain the controlled synthetic reference separately from the
            # TCP prefix for a later independent byte-for-byte comparison.
            reference=folder/(label+'-expected.bin'); reference.write_bytes(expected)
            check('Revoked derived body ends at exact authorized buffered prefix',received==expected[:len(received)] and 128<=len(received)<=limit and len(received)<len(expected),
                Transport=label,Bytes=len(received),AuthorizedPosition=position,ReadBound=limit,FullLength=len(expected),
                Reference=reference.relative_to(fixture).as_posix(),FullSHA256=digest(expected),ExpectedSHA256=digest(expected[:len(received)]),SHA256=digest(received),Artifact=artifact.relative_to(fixture).as_posix())
            denied,body,_=request(path,users['a']['Token'])
            check('Deleted owner cannot restart derived transport',denied in (401,403,404) and len(body)<1024,Transport=label,Status=denied,Bytes=len(body))
            controls(label+'-after-delete')
            continue
        trace=uuid.uuid4().hex
        if label=='dynamic':
            with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
                receiving=pool.submit(request,path,users['a']['Token'],trace=trace)
                deadline=time.monotonic()+150; changed=False
                while time.monotonic()<deadline and not receiving.done():
                    observed=progress(trace)
                    if any(0<row['Position']<row['Length'] for row in observed):
                        touched=call('FollowUpB/TouchItems',method='POST',body={'ItemIds':[int(ordinary)]})
                        check('Unrelated native metadata changes during the active derived body',touched['Touched']==1)
                        changed=True; break
                    time.sleep(.05)
                status,payload,_=receiving.result()
                check('Large owner body remains valid after unrelated native mutation',changed and status==200,
                    MutationObserved=changed,Status=status,Bytes=len(payload),Gate=call('FollowUpB/LiveGate'))
        else: status,payload,_=request(path,users['a']['Token'],trace=trace)
        check('Owner receives complete native derived output',status==200,Transport=label,Status=status,Bytes=len(payload),SHA256=digest(payload)); decode(payload,label)
        for actor,token in [('foreign',users['b']['Token']),('serverkey',admin)]:
            status,payload,_=request(path,token); check('Derived output denies another actor',status in (401,403,404) and len(payload)<1024,Transport=label,Actor=actor,Status=status,Bytes=len(payload))
        sock,row,_=open_unread(path,label); controls(label); started=time.monotonic(); close(sock)
        if label in ('dynamic','universal'):
            deadline=time.monotonic()+10
            while time.monotonic()<deadline:
                states={entry['Identity']['JobItemId']:entry['State'] for entry in ledger()}
                if states.get(row['BindingId'])=='Purged' and states.get(row['LeaseId'])=='Purged': break
                time.sleep(.05)
            check('Aborted finite derived writer releases conversion and source',states.get(row['BindingId'])==states.get(row['LeaseId'])=='Purged',Transport=label,ElapsedSeconds=time.monotonic()-started)
        else:
            status,payload,_=request(path,users['a']['Token'],trace=uuid.uuid4().hex); check('Owner can retry HLS reference after client abort',status==200,Transport=label,Bytes=len(payload)); decode(payload,label+'-retry')
    completed=True
finally:
    scenario=completed; completed=False
    if published: diagnostics=call('FollowUpD/DerivedProgress')
    for sock in sockets:
        try: close(sock)
        except OSError: pass
    for owner in users:
        profile=call('YouTubePlugin/MyProfile',users[owner]['Token'])
        if profile['State']!='Deleted': call('YouTubePlugin/MyProfile/Delete',users[owner]['Token'],'POST',{'ExpectedRevision':profile['Revision']})
        if owner in published: call('FollowUpB/Retire',method='POST',body={'OwnerUserId':users[owner]['Id']}); cleanup[owner+'Retired']=True
    if published:
        deadline=time.monotonic()+12
        while time.monotonic()<deadline:
            entries=ledger()
            if all(entry['State']=='Purged' for entry in entries): break
            time.sleep(.1)
        cleanup['AllLiveBindingsPurged']=all(entry['State']=='Purged' for entry in entries)
    if scenario: check('Production and fixture sources remain stable',before==hashes())
    completed=scenario and all(cleanup.values())
