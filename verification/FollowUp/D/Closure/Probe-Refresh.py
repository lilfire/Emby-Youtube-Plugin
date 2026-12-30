"""Actual JobRuntime/VideoBuffer publication; controlled catalog and generated local input."""
import uuid, argparse, atexit, hashlib, json, pathlib, re, subprocess, time, urllib.error, urllib.parse, urllib.request
from docker_control import command as docker_command, host_path

root = pathlib.Path(__file__).resolve().parents[4]
shared_root = pathlib.Path(subprocess.check_output(['git', '-C', str(root), 'rev-parse', '--path-format=absolute', '--git-common-dir'], text=True).strip()).parent
p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--platform', choices=('Windows','Linux'), default='Windows')
p.add_argument('--container')
p.add_argument('--derived', action='store_true')
a = p.parse_args()
fixture = a.fixture.resolve(strict=True)
from FixturePaths import owned as owned_fixture
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-Preview').resolve(strict=True)
assert fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin') or owned_fixture(fixture,'d-closure-refresh-preview-','d-closure-linux-derived-preview-')
output = fixture/'refresh-runtime.json'
assert not output.exists()
linux = a.platform == 'Linux'
if linux:
    assert a.container and a.container.startswith('codex-emby-d-source-')
    inspection=json.loads(subprocess.check_output(docker_command(['inspect',a.container]),text=True,timeout=20))[0]
    assert inspection['State']['Running'] and inspection['Config']['Image']=='codex-emby-d-verified:4.10.1.0'
    assert any(m['Destination']=='/config' and host_path(m['Source']).resolve()==fixture for m in inspection['Mounts'])
    image=json.loads(subprocess.check_output(docker_command(['image','inspect',inspection['Image']]),text=True,timeout=20))[0]
    image_proof=json.loads((storage/'d-linux-image-preview-01/fresh-unpack.json').read_text())
    assert image_proof['Completed'] and image['RootFS']['Layers']==image_proof['ExpectedDiffIDs']
state_path = fixture/'client-state.json' if linux else root/'verification/PersonalChannels/bin/native-client-state.json'
state = json.loads(state_path.read_text(encoding='utf-8-sig'))
assert pathlib.Path(state['FixtureRoot']).resolve() == fixture
admin = json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
devices={admin:'d-runtime-admin'}
base = 'http://127.0.0.1:'+('18182' if linux else '18180')+'/emby/'
plugin_dir = fixture/('plugins' if linux else 'data/plugins')
private_root = '/config/data/youtube-personal' if linux else str(fixture/'data/data/youtube-personal')
users = {}; rows = []; started = False; finished = False; scenario_done = False; snapshot = None
source_paths = list((root/'src').rglob('*.cs')) + list(root.glob('*.csproj'))
source_paths += list((root/'verification/FollowUp/D/Closure/Fixture').glob('*.cs'))
source_paths += list((root/'verification/FollowUp/B/Fixture').glob('*.cs'))
source_paths += [path for path in (root/'RuntimeAdapters').rglob('*') if path.suffix in ('.cs','.csproj') and not {'bin','obj'}.intersection(path.relative_to(root).parts)]
source_paths += [pathlib.Path(__file__).resolve(), root/'verification/FollowUp/D/Closure/Run-Refresh.ps1', root/'verification/FollowUp/D/Closure/Run-LinuxRefresh.ps1']
source_paths += [root/'verification/FollowUp/D/Closure/Locations.ps1']
if linux: source_paths += [root/'verification/FollowUp/D/Closure'/name for name in ('docker_control.py','Linux-Clients.py','Prepare-Linux.py')]
def hashes(): return {str(path.relative_to(root)).replace('\\','/'):hashlib.sha256(path.read_bytes()).hexdigest().upper() for path in source_paths}
before = hashes()
# Exactly one video keyframe, so direct remux cannot make each advertised
# adaptive boundary without the native video encoder placing new keyframes.
generated=fixture/('data' if linux else 'data/data')/'D5Fixture01.mp4'
assert not generated.exists()
subprocess.run(['ffmpeg','-hide_banner','-loglevel','error','-f','lavfi','-i','testsrc2=size=320x180:rate=25:duration=8',
    '-f','lavfi','-i','anullsrc=r=44100:cl=stereo','-t','8','-c:v','libx264','-threads','2','-g','250','-sc_threshold','0',
    '-pix_fmt','yuv420p','-c:a','aac','-movflags','+faststart',str(generated)],check=True,timeout=30)
generated_hash=hashlib.sha256(generated.read_bytes()).hexdigest().upper()
downloader = shared_root/'verification/FollowUp/J/bin/tools/yt-dlp' if linux else shared_root/'verification/PersonalChannels/bin/media-tools/yt-dlp.exe'
download_sha = hashlib.sha256(downloader.read_bytes()).hexdigest().upper()
version=None
def persist():
    temporary=output.with_suffix('.json.tmp')
    temporary.write_text(json.dumps(dict(Completed=finished,DClosed=False,CatalogHTTPControlled=True,ActualDownloader=True,
        SourceSHA256=before,SourcesUnchanged=before == hashes(),
        Platform=a.platform,Derived=a.derived,EmbyVersion=version,GeneratedSHA256=generated_hash,
        GeneratedBytes=generated.stat().st_size,DownloaderSHA256=download_sha,
        NativeImage=dict(ImageId=inspection['Image'],RepackProof=image_proof) if linux else None,
        PluginSHA256=hashlib.sha256((plugin_dir/'Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper(),
        FixtureSHA256=hashlib.sha256((plugin_dir/'FollowUpBFixture.dll').read_bytes()).hexdigest().upper(),
        Observations=rows, Runtime=snapshot),indent=2)+'\n')
    temporary.replace(output)
atexit.register(persist)

def request(path, token=admin, method='GET', body=None,device=None):
    status, payload, result, _ = request_full(path, token, method, body,device)
    return status, payload, result

def request_full(path, token=admin, method='GET', body=None,device=None):
    device=device or devices[token]
    headers = {'X-Emby-Token': token, 'Authorization': 'MediaBrowser Client="D runtime",Device="Isolated",DeviceId="'+device+'",Version="1"'}
    data = json.dumps(body).encode() if body is not None else None
    if data is not None: headers['Content-Type'] = 'application/json'
    try: response = urllib.request.urlopen(urllib.request.Request(base+path, data=data, headers=headers, method=method), timeout=15)
    except urllib.error.HTTPError as error: response = error
    with response:
        payload = response.read()
        try: result = json.loads(payload)
        except (ValueError, UnicodeDecodeError): result = None
        return response.status, payload, result, dict(response.headers)

def call(path, token=admin, method='GET', body=None,device=None):
    status, _, result = request(path, token, method, body,device)
    assert status in (200,204), 'HTTP '+str(status)+' '+path.split('?')[0]
    return result

def check(name, passed, **details):
    rows.append(dict(Check=name, Passed=bool(passed), **details))
    persist()
    assert passed, name

def runtime(action, **args): return call('FollowUpD/RefreshRuntime', method='POST', body=dict(Action=action, **args))

def wait_job(owner, target='Ready'):
    deadline = time.monotonic()+240
    while time.monotonic() < deadline:
        view = call('YouTubePlugin/MyJob', users[owner]['Token'])
        if view['State'] == target: return view
        assert view['State'] not in ('Failed','Cancelled'), 'Production job '+view['State']+' '+str(view.get('ErrorCode'))
        time.sleep(.2)
    raise AssertionError('Production job deadline')

def boundary():
    deadline = time.monotonic()+240
    while time.monotonic() < deadline:
        value = call('FollowUpD/RefreshRuntime')
        if value['Active'] and value['Reached']:
            assert not value['TimedOut']
            return value
        assert not value['TimedOut'], 'Publisher timing boundary expired'
        time.sleep(.15)
    raise AssertionError('Publisher boundary deadline')

def save(owner, channel, key=None):
    profile = call('YouTubePlugin/MyProfile', users[owner]['Token'])
    body = dict(ExpectedRevision=profile['Revision'], Channels=['UC'+channel*22])
    if key is not None: body['ApiKey'] = key
    return call('YouTubePlugin/MyProfile', users[owner]['Token'], 'POST', body)

def item(owner, job):
    items = call('Users/'+users[owner]['Id']+'/Items?ParentId='+str(job['LibraryId'])+'&Recursive=true&IncludeItemTypes=Video', users[owner]['Token'])['Items']
    assert len(items) == 1
    return str(items[0]['Id'])

def media(owner, source): return request('Videos/'+source+'/stream.mp4?Static=true', users[owner]['Token'])

def docker(*args): return subprocess.check_output(docker_command(args), stderr=subprocess.PIPE,timeout=60)

def private_json(name):
    if linux: return json.loads(docker('exec',a.container,'cat',private_root+'/'+name))
    return json.loads((pathlib.Path(private_root)/name).read_text())

def private_media_absent():
    if linux:
        return not docker('exec',a.container,'find',private_root+'/media',private_root+'/buffer','-type','f','-name','*.mp4').strip()
    return not any((pathlib.Path(private_root)/'media').rglob('*.mp4')) and not any((pathlib.Path(private_root)/'buffer').rglob('*.mp4'))

def decode(payload, label, transport_stream=False):
    folder = fixture/'received-refresh'; folder.mkdir(exist_ok=True)
    path = folder/(label+'.bin'); path.write_bytes(payload)
    if linux:
        native = '/config/received-refresh/'+path.name
        probe = docker_command(['exec',a.container,'/bin/ffprobe']); decoder = docker_command(['exec',a.container,'/bin/ffmpeg'])
    else:
        native = str(path); probe = [str(fixture/'server/system/ffprobe.exe')]; decoder = [str(fixture/'server/system/ffmpeg.exe')]
    # A final AAC-in-TS tail can be too short for the demuxer to guess
    # correctly. Verify every TS sync byte and use the advertised container.
    if transport_stream: assert payload and len(payload)%188==0 and all(x==0x47 for x in payload[::188])
    container=['-f','mpegts'] if transport_stream else []
    metadata = subprocess.run(probe+['-v','error','-show_streams','-of','json',*container,native],capture_output=True,timeout=20)
    played = subprocess.run(decoder+['-v','error','-xerror',*container,'-i',native,'-f','null','-'],capture_output=True,timeout=20)
    streams = json.loads(metadata.stdout).get('streams',[]) if metadata.returncode == 0 else []
    result = dict(Artifact=path.relative_to(fixture).as_posix(),SHA256=hashlib.sha256(payload).hexdigest().upper(),Bytes=len(payload),
        TransportStream=transport_stream,ProbeExit=metadata.returncode,DecodeExit=played.returncode,Streams=[dict(Type=s.get('codec_type'),Codec=s.get('codec_name')) for s in streams])
    check('Actual received derived media decodes', bool(streams) and played.returncode == metadata.returncode == 0, Label=label,Decoded=result)

def collect_hls(path, label, references, depth=0):
    assert depth < 4
    status,payload,_ = request(path,users['a']['Token'])
    check('Actual runtime owner receives HLS manifest',status == 200 and payload.startswith(b'#EXTM3U'),Label=label,Depth=depth)
    found = []
    for line in payload.decode().splitlines():
        if line and not line.startswith('#'): found.append(line)
        found += re.findall(r'URI="([^"]+)"',line)
    check('Actual runtime HLS manifest binds its references',bool(found) and all('PersonalHlsReference=' in value for value in found),Label=label,Depth=depth)
    assert len(found)<=12
    for index,value in enumerate(found):
        url = urllib.parse.urljoin(base+path,value); assert url.startswith(base)
        target = url[len(base):]; references.append(target)
        if urllib.parse.urlsplit(url).path.endswith('.m3u8'):
            collect_hls(target,label+'-'+str(index),references,depth+1)
        else:
            status,payload,_ = request(target,users['a']['Token'])
            check('Actual runtime owner receives issued HLS segment',status == 200,Label=label,Depth=depth,Index=index,Status=status,Bytes=len(payload))
            assert urllib.parse.urlsplit(url).path.endswith('.ts')
            decode(payload,label+'-'+str(depth)+'-'+str(index), True)

def retired(references, stage):
    for index,path in enumerate(references):
        status,payload,_,headers = request_full(path,users['a']['Token'])
        check('Full refresh retires issued derived reference',status in (401,403,404) and not payload.startswith(b'#EXTM3U')
            and not any(name.lower() in ('etag','last-modified','content-range','content-disposition') for name in headers),
            Stage=stage,Index=index,Status=status,ReferenceSHA256=hashlib.sha256(path.encode()).hexdigest().upper())

def derived(source,label,references):
    for route,kind in [('Videos/'+source+'/stream.mp4?Static=false&VideoCodec=mpeg4&AudioCodec=aac&VideoBitrate=2000000&AudioBitrate=128000','dynamic'),
        ('Audio/'+source+'/universal?Container=mp3&AudioCodec=mp3','universal')]:
        status,payload,_ = request(route,users['a']['Token']); references.append(route)
        check('Actual runtime owner receives derived file',status == 200,Label=label+'-'+kind)
        decode(payload,label+'-'+kind)
    for route,kind in [('Videos/'+source+'/master.m3u8?VideoCodec=h264&AudioCodec=aac','master'),
        ('Videos/'+source+'/live.m3u8?VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts','live'),
        ('Audio/'+source+'/master.m3u8?AudioCodec=aac','audio')]:
        references.append(route); collect_hls(route,label+'-'+kind,references)

try:
    version=call('System/Info/Public')['Version']; assert version=='4.10.1.0'
    call('PersonalChannelsFixture/ProductionServiceGate', method='POST', body={'DisableExperimentalGuard': True})
    call('FollowUpB/SoftwareFixture', method='POST', body={})
    for owner in ('a','b'):
        user = next(value for value in state['Users'] if value['Owner'] == owner)
        login = call('Users/AuthenticateByName', method='POST', body={'Username':user['Name'], 'Pw':''},device='d-runtime-'+owner)
        devices[login['AccessToken']]='d-runtime-'+owner
        users[owner] = dict(Id=user['UserId'], Token=login['AccessToken'])
        policy = call('Users/'+user['UserId'])['Policy']; policy['EnableAllFolders'] = True; policy['EnableContentDownloading'] = True
        call('Users/'+user['UserId']+'/Policy', method='POST', body=policy)
    runtime('Start', Downloader='/config/personal-tools/yt-dlp' if linux else str(shared_root/'verification/PersonalChannels/bin/media-tools/yt-dlp.exe'),
        Ffmpeg='/config/personal-tools/ffmpeg' if linux else str(fixture/'server/system/ffmpeg.exe'),
        Node='/config/personal-tools/node' if linux else 'C:/Program Files/nodejs/node.exe')
    started = True
    save('a','a','d-runtime-synthetic-key-one'); initial_a = item('a',wait_job('a'))
    save('b','b','d-runtime-synthetic-key-b'); initial_b = item('b',wait_job('b'))
    status, content, _ = media('a',initial_a); hash_a = hashlib.sha256(content).hexdigest().upper()
    check('Actual runtime publishes owner A playable original', status == 200 and len(content)>1024 and hash_a==generated_hash, Bytes=len(content), SHA256=hash_a)
    status, content_b, _ = media('b',initial_b)
    check('Actual runtime publishes independent owner B', status == 200 and len(content_b)>1024 and hashlib.sha256(content_b).hexdigest().upper()==generated_hash)
    ordinary = str(next(value for value in state['Libraries'] if value['Owner'] == 'a')['VideoId'])
    status, ordinary_bytes, _ = media('b',ordinary)
    check('Ordinary native source plays before publication churn', status == 200 and len(ordinary_bytes)>1024)
    proof = runtime('Inspect', ItemId=int(initial_a))
    check('Actual published original matches VideoBuffer digest and publisher attestation', proof['SHA256'] == proof['ActualSHA256'] == hash_a)
    old_references = []
    if a.derived: derived(initial_a,'initial',old_references)
    runtime('Arm', OwnerUserId=users['a']['Id'])
    second = save('a','a'); paused = boundary()
    check('Actual publisher receives downloaded buffers and native preparing root', len(paused['Publications']) == 3
        and all(buffer['SHA256'] == buffer['ActualSHA256'] for publication in paused['Publications'] for buffer in publication['Buffers']))
    third = save('a','c')
    check('Channel change rotates generation during actual publication and retains key', third['GenerationId'] != second['GenerationId']
        and third['KeyRevision'] == second['KeyRevision'] and third['HasApiKey'])
    check('Retired original denies owner immediately during channel change', media('a',initial_a)[0] in (401,403,404))
    check('B remains playable while A publication is paused', media('b',initial_b)[1] == content_b)
    check('Ordinary source remains playable while A publication is paused', media('b',ordinary)[1] == ordinary_bytes)
    if a.derived: retired(old_references,'ChannelChanged')
    runtime('Release', Rearm=True); paused = boundary()
    fourth = save('a','c','d-runtime-synthetic-key-three')
    check('Key change rotates generation during actual publication', fourth['GenerationId'] != third['GenerationId']
        and fourth['KeyRevision'] > third['KeyRevision'])
    if a.derived: retired(old_references,'KeyChanged')
    runtime('Release'); final_a = item('a',wait_job('a'))
    status, content, _ = media('a',final_a)
    check('Latest generation remains playable after both interrupted publications', status == 200 and len(content)>1024)
    check('Old original remains denied after final publication', media('a',initial_a)[0] in (401,403,404))
    check('B remains playable after A publication churn', media('b',initial_b)[1] == content_b)
    check('Ordinary source remains playable after A publication churn', media('b',ordinary)[1] == ordinary_bytes)
    check('Foreign B cannot read latest A original', media('b',final_a)[0] in (401,403,404))
    if a.derived:
        retired(old_references,'FinalReady')
        derived(final_a,'final',[])
    snapshot = call('FollowUpD/RefreshRuntime')
    check('Five genuine buffer-to-publisher invocations observed', len(snapshot['Publications']) == 5
        and all(buffer['SHA256'] == buffer['ActualSHA256'] for publication in snapshot['Publications'] for buffer in publication['Buffers']))
    check('Actual first buffer digest equals published original', snapshot['Publications'][0]['Buffers'][0]['SHA256'] == proof['SHA256'])
    scenario_done = True
finally:
    if started:
        runtime('Release')
        if snapshot is None: snapshot = call('FollowUpD/RefreshRuntime')
        for owner in users:
            profile = call('YouTubePlugin/MyProfile', users[owner]['Token'])
            if profile['Revision']:
                call('YouTubePlugin/MyProfile/Delete', users[owner]['Token'], 'POST', {'ExpectedRevision':profile['Revision']})
                wait_job(owner,'Deleted')
        runtime('Stop')
        if scenario_done:
            assert snapshot['LocalCalls']==len(snapshot['Publications'])==5 and all(
                value['SHA256']==value['ActualSHA256']==generated_hash for pub in snapshot['Publications'] for value in pub['Buffers'])
            assert hashlib.sha256(downloader.read_bytes()).hexdigest().upper()==download_sha
            entries = [entry for user in users.values()
                       for entry in private_json('publication-owners/'+uuid.UUID(user['Id']).hex+'.json')['Journal']['Entries']]
            check('Actual lifecycle preserves all five publication tombstones after deletion', len(entries) == 5
                and sum(entry['State'] == 'Preparing' for entry in entries) == 2)
            check('Actual lifecycle removes private media and buffer files', private_media_absent())
            native = call('Library/VirtualFolders/Query')['Items']
            roots = {str(publication['RootId']) for publication in snapshot['Publications']}
            check('Actual lifecycle removes all five native preparing or active roots', not roots.intersection(str(folder['ItemId']) for folder in native))
    after = hashes()
    if scenario_done: check('Production and harness sources remained stable throughout runtime verification', before == after)
    finished = scenario_done
