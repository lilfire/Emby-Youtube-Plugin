"""Native raw-path route observation on fresh, Publisher-created private roots."""
import argparse, concurrent.futures, ctypes, hashlib, http.client, json, pathlib, subprocess, urllib.error, urllib.parse, urllib.request
from docker_control import command as docker_command, host_path

root=pathlib.Path(__file__).resolve().parents[4]
p=argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--container'); p.add_argument('--aliases',action='store_true'); p.add_argument('--loopback',action='store_true')
a=p.parse_args(); fixture=a.fixture.resolve(strict=True)
linux=bool(a.container); assert not linux or not a.aliases
assert not a.loopback or linux
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
from FixturePaths import owned as owned_fixture
assert owned_fixture(fixture,'d-closure-linux-derived-20261027-' if linux else 'd-closure-file-20261027-')
if linux:
    assert a.container.startswith('codex-emby-d-')
    inspection=json.loads(subprocess.check_output(docker_command(['inspect',a.container]),text=True,timeout=20))[0]
    assert inspection['State']['Running'] and inspection['HostConfig']['PortBindings']['18180/tcp']==[{'HostIp':'127.0.0.1','HostPort':'18182'}]
    assert any(m['Destination']=='/config' and host_path(m['Source']).resolve()==fixture for m in inspection['Mounts'])
    assert inspection['Config']['Image']=='codex-emby-d-verified:4.10.1.0' and '/config/data/youtube-personal' in inspection['HostConfig']['Tmpfs']
    image=json.loads(subprocess.check_output(docker_command(['image','inspect',inspection['Image']]),text=True,timeout=20))[0]
    repack=json.loads((storage/'d-linux-image-20261027-01/fresh-unpack.json').read_text())
    assert repack['Completed'] and image['RootFS']['Layers']==repack['ExpectedDiffIDs']
output=fixture/'file-route.json'; assert not output.exists()
state=json.loads((fixture/'client-state.json' if linux else root/'verification/PersonalChannels/bin/native-client-state.json').read_text(encoding='utf-8-sig'))
assert pathlib.Path(state['FixtureRoot']).resolve()==fixture
admin=json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
base='http://127.0.0.1:'+('18182' if linux else '18180')+'/emby/'; users={}; published={}; rows=[]; cleanup={}; completed=False
sidecar=None; public=None
diagnostics={}
devices={admin:'d-file-admin'}
sources=list((root/'src').rglob('*.cs'))+list(root.glob('*.csproj'))+[pathlib.Path(__file__).resolve()]
if linux:
    sources += [root/'verification/FollowUp/D/Closure'/name for name in ('docker_control.py','Run-LinuxFileRoute.ps1','Linux-Clients.py','Prepare-Linux.py')]
else: sources += [root/'verification/FollowUp/D/Closure'/name for name in ('Run-WindowsFileRoute.ps1','Stage-ShortNames.ps1')]
sources += [root/'verification/FollowUp/D/Closure/FixturePaths.py', root/'verification/FollowUp/D/Closure/Locations.ps1']
sources += list((root/'verification/FollowUp/D/Closure/Fixture').glob('*.cs'))+list((root/'verification/FollowUp/B/Fixture').glob('*.cs'))
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
sources += [root/k for k in build['SourceSHA256']]
plugins=fixture/('plugins' if linux else 'data/plugins')
def sha(path): return hashlib.sha256(path.read_bytes()).hexdigest().upper()
assert sha(plugins/'Emby.YouTubePlugin.dll')==build['PluginSHA256']
assert all(sha(root/k)==v for k,v in build['SourceSHA256'].items())
fixture_dll=sha(plugins/'FollowUpBFixture.dll')
before={str(q.relative_to(root)).replace('\\','/'):hashlib.sha256(q.read_bytes()).hexdigest().upper() for q in sources}

def owned(path):
    if linux:
        assert path.is_relative_to(pathlib.PurePosixPath('/config')) and '..' not in path.parts
    else: assert path.resolve().is_relative_to(fixture)

def read(path):
    owned(path)
    return subprocess.check_output(docker_command(['exec',a.container,'cat',str(path)]),timeout=20) if linux else path.read_bytes()

def exists(path):
    owned(path)
    if not linux: return path.exists()
    code=subprocess.run(docker_command(['exec',a.container,'test','-e',str(path)]),timeout=20).returncode
    assert code in (0,1); return code==0

def write(path,data):
    owned(path)
    if linux: subprocess.run(docker_command(['exec','-i',a.container,'tee',str(path)]),input=data,stdout=subprocess.DEVNULL,check=True,timeout=20)
    else: path.write_bytes(data)

def remove(path):
    owned(path)
    if linux: subprocess.run(docker_command(['exec',a.container,'rm','--',str(path)]),check=True,timeout=20)
    else: path.unlink()

def variants(path):
    values=[('Canonical',str(path))]
    if a.aliases:
        values += [('Extended','\\\\?\\'+str(path)),('DotSegment',str(path.parent)+'\\.\\'+path.name)]
        buffer=ctypes.create_unicode_buffer(32768)
        size=ctypes.windll.kernel32.GetShortPathNameW(str(path),buffer,len(buffer))
        assert 0<size<len(buffer), 'Native short-path lookup failed'
        if buffer.value.casefold()!=str(path).casefold(): values.append(('ShortName',buffer.value))
    return values

def request(path,token=admin,method='GET',body=None,device=None):
    device=device or devices.get(token,'d-file-anonymous')
    headers={'Content-Type':'application/json','Authorization':'MediaBrowser Client="D raw path",Device="Isolated",DeviceId="'+device+'",Version="1"'}
    if token: headers['X-Emby-Token']=token
    data=json.dumps(body).encode() if body is not None else None
    if a.loopback and path.startswith('Items/File?'):
        assert method=='GET' and data is None
        lines=['GET /emby/'+path+' HTTP/1.1','Host: 127.0.0.1:18180','Connection: close']+[key+': '+value for key,value in headers.items()]
        assert all('\r' not in line and '\n' not in line for line in lines)
        # Keep stdin open until the server closes its response. communicate()
        # closes it immediately, and BusyBox nc then aborts the native request.
        with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
            process=subprocess.Popen(docker_command(['exec','-i',a.container,'/bin/nc','-w','30','127.0.0.1','18180']),
                stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL)
            def receive():
                class ResponseSocket:
                    def makefile(self,*args): return process.stdout
                with http.client.HTTPResponse(ResponseSocket()) as response:
                    response.begin()
                    assert response.length is not None or response.chunked, 'Loopback response must frame its body'
                    return response.status,response.read(),dict(response.headers)
            try:
                receiving=pool.submit(receive)
                process.stdin.write(('\r\n'.join(lines)+'\r\n\r\n').encode()); process.stdin.flush()
                observed=receiving.result(timeout=35)
                process.stdin.close(); process.wait(timeout=5)
                assert process.returncode==0, 'Owned loopback TCP client failed'
                return observed
            finally:
                if process.poll() is None: process.kill(); process.wait(timeout=5)
                process.stdin.close(); process.stdout.close()
    try: response=urllib.request.urlopen(urllib.request.Request(base+path,data=data,headers=headers,method=method),timeout=30)
    except urllib.error.HTTPError as error: response=error
    with response: return response.status,response.read(),dict(response.headers)

def call(path,token=admin,method='GET',body=None,device=None):
    status,data,_=request(path,token,method,body,device); assert status in (200,204), 'Native setup HTTP '+str(status)
    return json.loads(data) if data else None

def persist():
    result=dict(Completed=completed,DClosed=False,Scope='Actual native Items/File GET raw path; isolated synthetic subtitle sidecar in Publisher private root and public controls',
        SourceSHA256=before,SourcesUnchanged=all(hashlib.sha256((root/k).read_bytes()).hexdigest().upper()==v for k,v in before.items()),
        Platform='Linux' if linux else 'Windows',EmbyVersion=version,Aliases=a.aliases,
        RawRequestOrigin='container loopback via actual TCP' if a.loopback else 'host published port',
        NativeImage=dict(ImageId=inspection['Image'],RepackProof=repack) if linux else None,
        Diagnostics=diagnostics,
        CandidateBuild=build,TestFixtureDLLSHA256=fixture_dll,FixtureStable=fixture_dll==sha(plugins/'FollowUpBFixture.dll'),
        PluginSHA256=hashlib.sha256((fixture/('plugins' if linux else 'data/plugins')/'Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper(),
        Observations=rows,Cleanup=cleanup,IsolationPassed=bool(rows) and all(row['Passed'] for row in rows))
    temporary=output.with_suffix('.json.tmp'); temporary.write_text(json.dumps(result,indent=2)+'\n'); temporary.replace(output)

version=None
try:
    version=call('System/Info/Public')['Version']; assert version=='4.10.1.0'
    call('PersonalChannelsFixture/ProductionServiceGate',method='POST',body={'DisableExperimentalGuard':True})
    diagnostics['ServiceGate']=call('PersonalChannelsFixture/ProductionServiceGate')
    diagnostics['LiveGate']=call('FollowUpB/LiveGate')
    assert diagnostics['ServiceGate']['Installed'] and diagnostics['LiveGate']['Installed'], 'Native production gates must install'
    for owner in ('a','b'):
        user=next(x for x in state['Users'] if x['Owner']==owner)
        login=call('Users/AuthenticateByName',method='POST',body={'Username':user['Name'],'Pw':''},device='d-file-'+owner)
        devices[login['AccessToken']]='d-file-'+owner
        users[owner]=dict(Id=user['UserId'],Token=login['AccessToken'])
        policy=call('Users/'+user['UserId'])['Policy']; policy['EnableAllFolders']=True
        call('Users/'+user['UserId']+'/Policy',method='POST',body=policy)
        call('YouTubePlugin/MyProfile',login['AccessToken'],'POST',{'ExpectedRevision':0,'Channels':['UC'+owner*22]})
        library=next(x for x in state['Libraries'] if x['Owner']==owner)
        published[owner]=call('FollowUpB/Publish',method='POST',body={'OwnerUserId':user['UserId'],
            'Source':str((pathlib.PurePosixPath(library['Folder']) if linux else pathlib.Path(library['Folder']))/('PrivateNativeVideo_'+owner+'_client.mp4')),'VideoId':'DFile'+owner.upper()+'00001'})
        assert published[owner]['ContentProofRecorded']
    private=pathlib.PurePosixPath(published['a']['VideoPath']) if linux else pathlib.Path(published['a']['VideoPath']).resolve(strict=True); owned(private)
    sidecar=private.with_suffix('.srt'); assert not exists(sidecar)
    private_bytes=b'1\n00:00:00,000 --> 00:00:04,000\nPrivateRawPathFixture_A\n'
    library=next(x for x in state['Libraries'] if x['Owner']=='a')
    public=(pathlib.PurePosixPath(library['Folder']) if linux else pathlib.Path(library['Folder']))/'d-public-raw-path.srt'; assert not exists(public)
    public_bytes=b'1\n00:00:00,000 --> 00:00:04,000\nPublicRawPathFixture\n'; write(public,public_bytes)
    for kind,path,expected in [('PrivateOriginal',private,read(private)),('PrivateSidecar',sidecar,private_bytes),('PublicSidecar',public,public_bytes)]:
        if kind=='PrivateSidecar': write(sidecar,private_bytes)
        for variant,target in variants(path):
          for actor,token in [('a',users['a']['Token']),('b',users['b']['Token']),('serverkey',admin),('anonymous',None)]:
            status,data,headers=request('Items/File?'+urllib.parse.urlencode({'Id':target}),token)
            entity=[k for k in headers if k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges','location','content-location')]
            matches=data==expected
            must_deny=kind=='PrivateSidecar' or kind=='PrivateOriginal' and actor!='a'
            passed=(status in (401,403,404) and not matches and not entity) if must_deny else status==200 and matches
            rows.append(dict(PathKind=kind,PathVariant=variant,Actor=actor,Status=status,Bytes=len(data),
                SHA256=hashlib.sha256(data).hexdigest().upper(),ExpectedSHA256=hashlib.sha256(expected).hexdigest().upper(),
                MatchesExpected=matches,EntityHeaders=entity,Passed=passed))
            persist()
    remove(sidecar); remove(public); completed=True
finally:
    try:
        # Remove only exact sidecars created by this probe before retirement;
        # extra unregistered files correctly prevent normal publisher cleanup.
        for path,expected in [(sidecar,locals().get('private_bytes')),(public,locals().get('public_bytes'))]:
            if path is not None and exists(path):
                assert read(path)==expected
                remove(path)
        for owner,user in users.items():
            profile=call('YouTubePlugin/MyProfile',user['Token'])
            if profile['State']!='Deleted': call('YouTubePlugin/MyProfile/Delete',user['Token'],'POST',{'ExpectedRevision':profile['Revision']})
            if owner in published: call('FollowUpB/Retire',method='POST',body={'OwnerUserId':user['Id']}); cleanup[owner+'Retired']=True
    finally: persist()
print(json.dumps(dict(Completed=completed,Observations=len(rows),IsolationPassed=all(x['Passed'] for x in rows))))
raise SystemExit(0 if completed and rows and all(x['Passed'] for x in rows) else 1)
