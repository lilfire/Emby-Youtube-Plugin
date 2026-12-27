"""Observe native transport boundaries on an actual Publisher-generated source."""
import argparse, concurrent.futures, hashlib, http.client, json, os, pathlib, socket, subprocess, time, urllib.error, urllib.parse, urllib.request
from docker_control import command as docker_command, host_path
from NativeVersions import OLD_IMAGE, version_for_image
from FixturePaths import owned

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
p.add_argument('--port', type=int, default=18180)
p.add_argument('--source-boundaries', action='store_true')
p.add_argument('--platform', choices=('Windows','Linux'), default='Windows')
p.add_argument('--container')
p.add_argument('--describe-results', action='store_true')
p.add_argument('--hls-chain', action='store_true')
p.add_argument('--other-hls', action='store_true')
p.add_argument('--metadata-transports', action='store_true')
p.add_argument('--verb-matrix', action='store_true')
p.add_argument('--hls-verbs-only', action='store_true')
p.add_argument('--range-matrix', action='store_true')
p.add_argument('--matrix', choices=('clients','routes','providers','providerio'))
a = p.parse_args()
assert a.port == (18182 if a.platform == 'Linux' else 18180)
assert not a.matrix or not any((a.range_matrix,a.source_boundaries,a.hls_chain,a.verb_matrix,a.other_hls,a.metadata_transports))
assert not a.hls_chain or a.describe_results, 'HLS acceptance requires decoding received native media'
assert not a.hls_verbs_only or a.hls_chain and a.verb_matrix and not a.source_boundaries
fixture = a.fixture.resolve(strict=True)
external=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve()
assert (fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin')
    or owned(fixture,'d-closure-verbs-20261027-','d-closure-linux-derived-20261027-')) and not a.output.exists()
assert a.output.resolve().parent == fixture
admin = json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
state_path = fixture/'client-state.json' if a.platform == 'Linux' else root/'verification/PersonalChannels/bin/native-client-state.json'
state = json.loads(state_path.read_text(encoding='utf-8-sig'))
assert pathlib.Path(state['FixtureRoot']).resolve() == fixture
build = json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert all(hashlib.sha256((root/path).read_bytes()).hexdigest().upper() == value for path, value in build['SourceSHA256'].items())
fixture_paths = list((root/'verification/FollowUp/D/Closure/Fixture').glob('*.cs')) + list((root/'verification/FollowUp/D/Closure/Fixture').glob('*.csproj'))
fixture_paths += list((root/'verification/FollowUp/B/Fixture').glob('*.cs'))
fixture_sources = {str(path.relative_to(root)).replace('\\','/'):hashlib.sha256(path.read_bytes()).hexdigest().upper() for path in fixture_paths}
harness = pathlib.Path(__file__).resolve()
harness_sha = hashlib.sha256(harness.read_bytes()).hexdigest().upper()
plugin_path = fixture/('plugins' if a.platform == 'Linux' else 'data/plugins')/'Emby.YouTubePlugin.dll'
assert hashlib.sha256(plugin_path.read_bytes()).hexdigest().upper() == build['PluginSHA256']
test_fixture_path = plugin_path.with_name('FollowUpBFixture.dll')
test_fixture_sha = hashlib.sha256(test_fixture_path.read_bytes()).hexdigest().upper()
base = f'http://127.0.0.1:{a.port}/emby/'
users = {}; published = {}; rows = []; cleanup = {}; completed = False; scratch = []; hls_references = []; metadata_tags = {}
expected_version = '4.10.1.0'
native_version = None
contract_audit = None
if a.platform == 'Linux':
    assert a.container and a.container.startswith('codex-emby-d-')
    inspection=json.loads(subprocess.check_output(docker_command(['inspect',a.container]),text=True,timeout=20))[0]
    assert inspection['State']['Running'] and any(m['Destination']=='/config' and host_path(m['Source']).resolve()==fixture for m in inspection['Mounts'])
    assert '/config/data/youtube-personal' in inspection['HostConfig']['Tmpfs']
    expected_version = version_for_image(inspection['Config']['Image'])
    image_proof=None
    if inspection['Config']['Image']=='codex-emby-d-verified:4.10.1.0':
        image_proof=json.loads((external/'d-linux-image-20261027-01/fresh-unpack.json').read_text())
        image=json.loads(subprocess.check_output(docker_command(['image','inspect',inspection['Image']]),text=True,timeout=20))[0]
        assert image_proof['Completed'] and image['RootFS']['Layers']==image_proof['ExpectedDiffIDs']
    elif inspection['Config']['Image'] == OLD_IMAGE:
        image=json.loads(subprocess.check_output(docker_command(['image','inspect',inspection['Image']]),text=True,timeout=20))[0]
        assert OLD_IMAGE in image['RepoDigests']
control_sources=[root/'verification/FollowUp/D/Closure'/name for name in
    ('docker_control.py','Prepare-Linux.py','Linux-Clients.py','Run-Linux.ps1','Locations.ps1','NativeVersions.py')] if a.platform=='Linux' else [
    harness.with_name(name) for name in ('Run-Baseline.ps1','Run-Windows.ps1','Locations.ps1')]
control_sources += [harness.with_name('FixturePaths.py')]
if a.matrix:
    import sys
    import importlib
    matrix = importlib.import_module({'clients':'ClientPlayback','routes':'NativeRoutes','providers':'NativeProviders','providerio':'NativeProviderPressure'}[a.matrix])
    control_sources += [harness.parent/name for name in matrix.CONTROLS]
control_hashes={path.relative_to(root).as_posix():hashlib.sha256(path.read_bytes()).hexdigest().upper() for path in control_sources}

def docker(*args, data=None):
    return subprocess.check_output(docker_command(args), input=data, stderr=subprocess.PIPE,timeout=60)

def file_read(path):
    if a.platform == 'Linux':
        assert path.startswith('/config/')
        return docker('exec', a.container, 'cat', path)
    return pathlib.Path(path).read_bytes()

def file_exists(path):
    if a.platform == 'Linux':
        assert path.startswith('/config/')
        result = subprocess.run(docker_command(['exec', a.container, 'test', '-e', path]), stdout=subprocess.DEVNULL,timeout=20)
        assert result.returncode in (0,1)
        return result.returncode == 0
    return pathlib.Path(path).exists()

def head_wire(path,headers):
    # urllib deliberately hides any illegal HEAD body. Observe the actual TCP
    # response through EOF, with a bounded body capture, instead.
    with socket.create_connection(('127.0.0.1',a.port),timeout=15) as connection:
        lines=['HEAD /emby/'+path+' HTTP/1.1','Host: 127.0.0.1:'+str(a.port),'Connection: close']
        assert all('\r' not in value and '\n' not in value for pair in headers.items() for value in pair)
        connection.sendall(('\r\n'.join(lines+[key+': '+value for key,value in headers.items()])+'\r\n\r\n').encode())
        response=bytearray()
        while b'\r\n\r\n' not in response:
            part=connection.recv(4096); assert part,'Native HEAD closed without headers'
            response.extend(part); assert len(response)<65536
        raw,payload=response.split(b'\r\n\r\n',1)
        lines=raw.decode('iso-8859-1').split('\r\n'); status=int(lines[0].split()[1])
        actual={key.strip():value.strip() for key,value in (line.split(':',1) for line in lines[1:] if ':' in line)}
        while len(payload)<65536:
            try: part=connection.recv(min(4096,65536-len(payload)))
            except ConnectionResetError: break
            if not part: break
            payload.extend(part)
        return status,bytes(payload),actual

def request(path, token=admin, method='GET', body=None, headers=None):
    h = {'X-Emby-Token': token} if token else {}
    if headers: h.update(headers)
    if a.describe_results: h['X-D-Describe'] = 'true'
    data = json.dumps(body).encode() if body is not None else None
    if data is not None: h['Content-Type'] = 'application/json'
    try:
        if method=='HEAD' and (a.verb_matrix or a.matrix):
            status,payload,response_headers=head_wire(path,h)
            return status,payload,None,response_headers
        try:
            response = urllib.request.urlopen(urllib.request.Request(base+path, data=data, headers=h, method=method), timeout=90 if a.matrix=='providerio' else 15)
        except urllib.error.HTTPError as error: response = error
        with response:
            status = response.status; response_headers = dict(response.headers)
            try: payload = response.read()
            except http.client.IncompleteRead as error:
                payload = error.partial; response_headers['ClientReadAborted'] = 'true'
        try: result = json.loads(payload)
        except (ValueError, UnicodeDecodeError): result = None
        return status, payload, result, response_headers
    except (TimeoutError, ConnectionResetError, http.client.RemoteDisconnected) as error:
        return 0, b'', None, {'ClientFailureType': type(error).__name__}

def call(path, token=admin, method='GET', body=None, headers=None):
    status, _, result, _ = request(path, token, method, body, headers)
    if status not in (200, 204): raise RuntimeError('Native setup HTTP '+str(status)+': '+path.split('?')[0])
    return result

def digest(data): return hashlib.sha256(data).hexdigest().upper()

def decode_transport(payload, index):
    # Decode the HTTP response itself, rather than trusting an encoder exit
    # status or an output file that the client might never have received.
    directory = fixture/'received-transports'; directory.mkdir(exist_ok=True)
    path = directory/(str(index)+'.media'); assert not path.exists(); path.write_bytes(payload)
    if a.platform == 'Linux':
        native_path = '/config/'+path.relative_to(fixture).as_posix()
        probe_command = docker_command(['exec',a.container,'/bin/ffprobe'])
        decode_command = docker_command(['exec',a.container,'/bin/ffmpeg'])
    else:
        native_path = str(path); native = fixture/'server/system'
        probe_command = [str(native/'ffprobe.exe')]; decode_command = [str(native/'ffmpeg.exe')]
    probe = subprocess.run(probe_command + ['-v', 'error', '-show_streams', '-of', 'json', native_path],
        capture_output=True, timeout=20)
    streams = json.loads(probe.stdout).get('streams', []) if probe.returncode == 0 else []
    decoded = subprocess.run(decode_command + ['-v', 'error', '-i', native_path, '-f', 'null', '-'],
        capture_output=True, timeout=20)
    return dict(Artifact=path.relative_to(fixture).as_posix(), SHA256=digest(payload), Bytes=len(payload), ProbeExit=probe.returncode, DecodeExit=decoded.returncode,
        Streams=[dict(Type=x.get('codec_type'), Codec=x.get('codec_name')) for x in streams],
        Decoded=probe.returncode == 0 and decoded.returncode == 0 and bool(streams))

def check(label, passed, **details):
    rows.append(dict(Label=label, Pass=bool(passed), **details))
    if not passed: raise AssertionError(label)

def hls_verbs(target,kind,depth,segment_length=None):
    # Only hls1 segment HEAD is declared by this native build. Legacy segment
    # and variant-playlist HEAD may return the native method-not-allowed result.
    declared_head='/hls1/' in urllib.parse.urlsplit(base+target).path
    for verb in ('HEAD','OPTIONS'):
        for actor in ('a','b','anonymous','serverkey'):
            token=users[actor]['Token'] if actor in users else admin if actor=='serverkey' else None
            status,payload,_,headers=request(target,token,method=verb)
            entity=[key for key in headers if key.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges','location','content-location')]
            mime=next((value.split(';')[0].lower() for key,value in headers.items() if key.lower()=='content-type'),'')
            media=mime.startswith(('video/','audio/')) or mime in ('application/vnd.apple.mpegurl','application/x-mpegurl')
            length=next((value for key,value in headers.items() if key.lower()=='content-length'),None)
            if verb=='OPTIONS': passed=status in (200,204,401,403,404,405) and not payload and not entity and not media
            elif actor!='a': passed=status in ((401,403,404) if declared_head else (401,403,404,405)) and not payload and not entity and not media
            elif declared_head:
                passed=status==200 and not payload and segment_length is not None and int(length or -1)==segment_length
            else: passed=status in (200,404,405) and not payload
            check('Issued HLS verb preserves authority and native HEAD semantics',passed,Transport=kind,Depth=depth,
                TargetClass='Segment' if segment_length is not None else 'Playlist',DeclaredHEAD=declared_head,
                Verb=verb,Actor=actor,Status=status,Bytes=len(payload),ContentLength=length,ExpectedSegmentLength=segment_length,
                EntityHeaders=entity,MediaContentType=media,NativeGate=call('FollowUpB/LiveGate') if not passed else None)

def hls_chain(path, depth=0, kind='Adaptive'):
    assert depth < 4
    status, payload, _, _ = request(path, users['a']['Token'])
    check('Owner receives native HLS playlist at depth '+str(depth), status == 200 and payload.startswith(b'#EXTM3U'),
        Status=status, NativeGate=call('FollowUpB/LiveGate'), Transport=kind)
    import re
    references = []
    for line in payload.decode('utf-8').splitlines():
        if line and not line.startswith('#'): references.append(line)
        references += re.findall(r'URI="([^"]+)"', line)
    check('Native HLS playlist contains protected references at depth '+str(depth),
        bool(references) and all('PersonalHlsReference=' in url for url in references), ReferenceCount=len(references))
    for reference in references[:2]:
        url = urllib.parse.urljoin(base+path, reference)
        assert url.startswith(base)
        target = url[len(base):]; hls_references.append(target)
        if a.other_hls:
            denied, changed, _, _ = request(target+'&VideoBitrate=17', users['a']['Token'])
            check('Issued HLS reference rejects changed encoder/query options', denied in (401,403,404)
                and not changed.startswith(b'#EXTM3U'), Status=denied)
        for actor in ('b','anonymous','serverkey'):
            token = users['b']['Token'] if actor == 'b' else admin if actor == 'serverkey' else None
            denied, content, _, headers = request(target, token)
            check('HLS child denies '+actor+' at depth '+str(depth), denied in (401,403,404)
                and not content.startswith(b'#EXTM3U') and not any(k.lower() in ('etag','content-range','last-modified') for k in headers), Status=denied)
        if urllib.parse.urlsplit(url).path.endswith('.m3u8'):
            hls_chain(target, depth+1, kind)
            if a.verb_matrix: hls_verbs(target,kind,depth)
        else:
            received, content, _, _ = request(target, users['a']['Token'])
            decoded = decode_transport(content, 'hls-'+str(len(rows))) if received == 200 else None
            gate = call('FollowUpB/LiveGate')
            check('Owner receives and decodes actual native HLS segment', received == 200 and decoded is not None and decoded['Decoded'],
                Status=received, DecodedResponse=decoded, NativeGate=gate,
                ServiceGate=call('PersonalChannelsFixture/ProductionServiceGate'), Transport=kind)
            if a.verb_matrix: hls_verbs(target,kind,depth,len(content))
            stripped = re.sub(r'([?&])PersonalHlsReference=[^&]*', r'\1', target).rstrip('?&')
            denied, content, _, _ = request(stripped, users['a']['Token'])
            check('Raw HLS segment reference requires its issued generation binding', denied in (401,403,404), Status=denied)

def boundary(phase):
    call('FollowUpD/SourceBoundary', method='POST', body={'ItemId': int(published['a']['VideoId']), 'Phase': phase})

def wait_boundary(phase):
    deadline = time.monotonic()+8
    while time.monotonic() < deadline:
        state = call('FollowUpD/SourceBoundary')
        if state['Reached'] and state['Active']:
            check(phase+' reaches the actual production source boundary', not state['TimedOut'], Boundary=state)
            return
        time.sleep(.05)
    raise AssertionError('Actual production boundary not reached: '+phase)

def release_boundary():
    call('FollowUpD/SourceBoundary', method='POST', body={'Release': True})

def owner_bytes(owner):
    status, payload, _, _ = request('Videos/'+published[owner]['VideoId']+'/stream.mp4?Static=true', users[owner]['Token'])
    check(owner+' retains exact native owner bytes', status == 200 and digest(payload) == users[owner]['Hash'], Status=status)

def denied_or_aborted(status, payload):
    if status in (0,200): return not payload
    return status in (401,403,404) and digest(payload) not in {x['Hash'] for x in users.values()} \
        and not (len(payload) >= 8 and payload[4:8] == b'ftyp') and b'PrivateNativeVideo_' not in payload

try:
    native_info = call('System/Info/Public')
    native_version = native_info['Version']
    assert native_version == expected_version and native_info['ServerName'] == 'Isolated Watch State Test'
    call('PersonalChannelsFixture/ProductionServiceGate', method='POST', body={'DisableExperimentalGuard': True})
    assert call('PersonalChannelsFixture/ProductionServiceGate')['Installed']
    software = call('FollowUpB/SoftwareFixture', method='POST', body={})
    assert software['NativeSoftwareCapabilitiesReady'] and software['NativeSoftwareCodecsReady']
    if native_version == '4.10.0.40':
        contract_audit = call('FollowUpD/NativeContractAudit')
        assert contract_audit['AssemblyPinsMatched'] and contract_audit['AllAliasesMatched']
        assert contract_audit['ExpectedMethods'] == contract_audit['FoundMethods'] == 73
    if a.hls_verbs_only:
        encoding=call('System/Configuration/encoding'); encoding['EncodingThreadCount']=2
        call('System/Configuration/encoding',method='POST',body=encoding)
        check('Native HLS fixture uses two encoding threads',call('System/Configuration/encoding')['EncodingThreadCount']==2)
    if a.describe_results: assert call('FollowUpD/DescribeTransports', method='POST', body={})['Installed']
    for owner in ('a', 'b'):
        user = next(x for x in state['Users'] if x['Owner'] == owner)
        login = call('Users/AuthenticateByName', method='POST', body={'Username': user['Name'], 'Pw': ''},
            headers={'Authorization': 'MediaBrowser Client="D native transport",Device="Isolated",DeviceId="d-native-'+owner+'",Version="1"'})
        users[owner] = dict(Id=user['UserId'], Token=login['AccessToken'])
        policy = call('Users/'+user['UserId'])['Policy']; policy['EnableAllFolders'] = True
        if a.metadata_transports or a.range_matrix or a.matrix: policy['EnableContentDownloading'] = True
        call('Users/'+user['UserId']+'/Policy', method='POST', body=policy)
        call('YouTubePlugin/MyProfile', users[owner]['Token'], 'POST', {'ExpectedRevision': 0, 'Channels': ['UC'+'a'*22]})
        library = next(x for x in state['Libraries'] if x['Owner'] == owner)
        source = library['Folder'].rstrip('/')+'/PrivateNativeVideo_'+owner+'_client.mp4' if a.platform == 'Linux' else str(pathlib.Path(library['Folder'])/('PrivateNativeVideo_'+owner+'_client.mp4'))
        if a.matrix in ('providers','providerio','routes'): matrix.prepare(sys.modules[__name__],owner,source,login['SessionInfo']['Id'])
        published[owner] = call('FollowUpB/Publish', method='POST', body={'OwnerUserId': user['UserId'], 'Source': str(source), 'VideoId': 'DNative'+owner.upper()+'001'})
        assert published[owner]['ContentProofRecorded']
        users[owner]['Hash'] = digest(file_read(published[owner]['VideoPath']))
    if a.other_hls:
        metadata = call('Users/'+users['a']['Id']+'/Items/'+published['a']['VideoId']+'?Fields=MediaStreams,MediaSources', users['a']['Token'])
        streams = metadata.get('MediaStreams') or [stream for source in metadata.get('MediaSources',[]) for stream in source.get('MediaStreams',[])]
        check('Published fixture has no subtitle media stream', bool(streams)
            and all(str(stream.get('Type')).lower() not in ('subtitle','2') for stream in streams),
            MediaStreamTypes=[str(stream.get('Type')) for stream in streams])
    templates = [
        'Videos/{id}/stream.mp4?Static=true', 'Videos/{id}/stream?Static=true', 'Videos/{id}/original',
        'Audio/{id}/stream.mp4?Static=true', 'Audio/{id}/stream?Static=true', 'Audio/{id}/original',
        'Videos/{id}/stream.mp4?Static=false&VideoCodec=mpeg4&AudioCodec=aac&VideoBitrate=2000000&AudioBitrate=128000',
        'Videos/{id}/master.m3u8?VideoCodec=h264&AudioCodec=aac',
        'Videos/{id}/main.m3u8?VideoCodec=h264&AudioCodec=aac',
        'Audio/{id}/master.m3u8?AudioCodec=aac', 'Audio/{id}/universal?Container=mp3&AudioCodec=mp3',
        'Audio/{id}/universal?Container=mp3&AudioCodec=mp3&UserId={user}']
    if a.other_hls:
        templates += ['Videos/{id}/live.m3u8?VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts',
            'Audio/{id}/live.m3u8?AudioCodec=aac&SegmentContainer=ts',
            'Videos/{id}/subtitles.m3u8?CurrentSubtitleStreamIndex=0',
            'Videos/{id}/live_subtitles.m3u8?CurrentSubtitleStreamIndex=0',
            'Videos/{id}/hls/missing/output_0.ts?PlaySessionId=00000000000000000000000000000001']
    if a.metadata_transports: templates += ['Items/{id}/Download']
    if a.verb_matrix: templates += ['Audio/{id}/universal.mp3?AudioCodec=mp3']
    if a.hls_verbs_only or a.matrix: templates=[]
    if a.range_matrix:
        assert not (a.hls_chain or a.other_hls or a.metadata_transports or a.verb_matrix or a.source_boundaries)
        templates = [family+'/{id}/'+ending for family in ('Videos','Audio')
            for ending in ('stream.mp4?Static=true','stream?Static=true','original')] + ['Items/{id}/Download']
    for template in templates:
        path = template.replace('{id}', published['a']['VideoId']).replace('{user}', users['a']['Id'])
        for actor in ('a', 'b', 'anonymous', 'serverkey'):
            token = users[actor]['Token'] if actor in users else admin if actor == 'serverkey' else None
            status, payload, _, headers = request(path, token)
            playlist = payload.startswith(b'#EXTM3U')
            private_id = playlist and published['a']['VideoId'].encode() in payload
            entity = [key for key in headers if key.lower() in ('content-range', 'content-disposition', 'etag', 'last-modified', 'accept-ranges')]
            matches = digest(payload) == users['a']['Hash']
            rows.append(dict(Route=template, Actor=actor, Status=status, Bytes=len(payload),
                MatchesOriginal=matches, Playlist=playlist, PrivateReference=private_id, EntityHeaders=entity,
                ForeignIsolation=(status in (401, 403, 404) and not matches and not playlist and not entity) if actor != 'a' else None))
            if a.describe_results and actor == 'a' and ('Static=false' in template or 'universal' in template):
                rows[-1]['NativeGate'] = call('FollowUpB/LiveGate')
                if status == 200: rows[-1]['DecodedResponse'] = decode_transport(payload, len(rows))
    for owner in ('a', 'b'):
        status, payload, _, _ = request('Videos/'+published[owner]['VideoId']+'/stream.mp4?Static=true', users[owner]['Token'])
        assert status == 200 and digest(payload) == users[owner]['Hash'], 'Owner baseline bytes missing'
    if a.matrix:
        matrix.run(sys.modules[__name__])
    if a.range_matrix:
        expected = file_read(published['a']['VideoPath'])
        length = len(expected)
        assert length > 4096
        cases = [('SuffixOne','bytes=-1',length-1,length-1),
            ('SuffixSeventeen','bytes=-17',length-17,length-1),
            ('Suffix128','bytes=-128',length-128,length-1),
            ('InitialByte','bytes=0-0',0,0),
            ('ClippedEnd','bytes=128-'+str(length+17),128,length-1),
            ('MultipleBeyondFirst','bytes='+str(length)+'-,32-47',32,47),
            ('MultipleEmptySuffixFirst','bytes=-0,64-79',64,79),
            ('Suffix4096','bytes=-4096',length-4096,length-1),
            ('SuffixBeyondLength','bytes=-'+str(length+4096),0,length-1),
            ('MultipleDisjoint','bytes=0-15,32-47',0,15),
            ('MultipleReversed','bytes=32-47,0-15',32,47),
            ('MultipleSuffixFirst','bytes=-17,0-15',length-17,length-1),
            ('OpenEnded','bytes=32-',32,length-1)]
        entity_names = {'etag','last-modified','content-range','content-disposition','accept-ranges'}
        artifacts = fixture/'received-ranges'; artifacts.mkdir(exist_ok=False)
        for template in templates:
            route = template.replace('{id}',published['a']['VideoId'])
            for label, header, start, end in cases:
                for actor in ('a','b','anonymous','serverkey'):
                    token = users[actor]['Token'] if actor in users else admin if actor == 'serverkey' else None
                    status,payload,_,headers = request(route,token,headers={'Range':header})
                    visible = {k.lower():v for k,v in headers.items() if k.lower() in entity_names | {'content-length','content-type'}}
                    artifact = artifacts/(str(len(rows))+'.bin'); artifact.write_bytes(payload)
                    passed = (status == 206 and payload == expected[start:end+1]
                        and visible.get('content-range') == 'bytes '+str(start)+'-'+str(end)+'/'+str(length)
                        and visible.get('content-length') == str(end-start+1)
                        and visible.get('accept-ranges') == 'bytes') if actor == 'a' else (
                        status in (401,403,404) and not any(k in entity_names for k in visible)
                        and not (len(payload) >= 8 and payload[4:8] == b'ftyp'))
                    check('Native byte range '+label,passed,Route=template,Actor=actor,RequestedRange=header,
                        Status=status,Bytes=len(payload),Headers=visible,ExpectedStart=start,ExpectedEnd=end,
                        SourceBytes=length,ReceivedSHA256=digest(payload),ExpectedSHA256=digest(expected[start:end+1]),
                        ReceivedArtifact=artifact.relative_to(fixture).as_posix(),
                        MultiplePolicy='First requested satisfiable range' if label.startswith('Multiple') else None)
        owner_bytes('b')
        library = next(value for value in state['Libraries'] if value['Owner']=='a')
        public_source = library['Folder'].rstrip('/\\')+'/PrivateNativeVideo_a_client.mp4'
        status,payload,_,_ = request('Videos/'+str(library['VideoId'])+'/stream.mp4?Static=true',users['b']['Token'])
        check('Ordinary native public source remains exact after ranges',status == 200 and digest(payload) == digest(file_read(public_source)))
        assert payload==expected, 'Compare public and private readers on identical synthetic inputs'
        for tag,header,start,end in [('suffix','bytes=-128',length-128,length-1),
                                     ('multiple','bytes=32-47,0-15',32,47),('bounded','bytes=64-79',64,79)]:
            status,data,_,fields=request('Videos/'+str(library['VideoId'])+'/stream.mp4?Static=true',
                                         users['b']['Token'],headers={'Range':header})
            if tag=='suffix' and data==expected[:129]: start,end=0,128
            path=artifacts/('public-'+tag+'.bin')
            path.write_bytes(data)
            info={k.lower():v for k,v in fields.items() if k.lower() in ('content-range','content-length','accept-ranges')}
            check('Public native range control',status==206 and data==expected[start:end+1] and
                  info.get('content-range')=='bytes '+str(start)+'-'+str(end)+'/'+str(length)
                  and info.get('content-length')==str(len(data)) and info.get('accept-ranges')=='bytes',
                  Case=tag,Actor='b',RequestedRange=header,ExpectedStart=start,ExpectedEnd=end,Headers=info,
                  Status=status,Bytes=len(data),ReceivedArtifact=path.relative_to(fixture).as_posix(),ReceivedSHA256=digest(data))
    if a.verb_matrix and not a.hls_verbs_only:
        check('All GET alternative-entry negatives deny private bytes, references and validators',
            all(row['ForeignIsolation'] for row in rows if 'ForeignIsolation' in row and row['Actor']!='a'))
        public_id=str(next(value for value in state['Libraries'] if value['Owner']=='a')['VideoId'])
        entity_names={'content-range','content-disposition','etag','last-modified','accept-ranges'}
        for template in templates:
            route=template.replace('{id}',published['a']['VideoId']).replace('{user}',users['a']['Id'])
            for verb in ('HEAD','OPTIONS'):
                for actor in ('a','b','anonymous','serverkey'):
                    token=users[actor]['Token'] if actor in users else admin if actor=='serverkey' else None
                    finite_head=actor=='a' and verb=='HEAD' and ('Static=false' in template or '/universal' in template)
                    live_ledger=fixture/'data/data/youtube-personal/live-provenance/sync-provenance.json'
                    old_ids={row['Identity']['JobItemId'] for row in json.loads(live_ledger.read_text())['Entries']} if finite_head else set()
                    status,payload,_,headers=request(route,token,method=verb)
                    entity=[key for key in headers if key.lower() in entity_names]
                    mime=next((value.split(';')[0].lower() for key,value in headers.items() if key.lower()=='content-type'),'')
                    media_type=mime.startswith(('video/','audio/')) or mime in ('application/vnd.apple.mpegurl','application/x-mpegurl')
                    if verb=='HEAD' and actor!='a':
                        passed=status in (401,403,404) and not payload and not entity and not media_type
                    elif verb=='OPTIONS':
                        passed=status in (200,204,401,403,404,405) and not payload.startswith(b'#EXTM3U') and not entity and not media_type
                    else:
                        passed=not payload
                        if 'Static=true' in template or template.endswith('/original'):
                            length=next((value for key,value in headers.items() if key.lower()=='content-length'),'0')
                            passed=passed and status==200 and int(length)==len(file_read(published['a']['VideoPath']))
                        elif '/main.m3u8' not in template:
                            public_route=template.replace('{id}',public_id).replace('{user}',users['a']['Id'])
                            public_status,_,_,_=request(public_route,users['a']['Token'],method=verb)
                            rows.append(dict(Label='Ordinary native HEAD comparison',Pass=True,Route=template,Status=public_status))
                            passed=passed and (status==200 or status==public_status)
                    check('Native alternative-entry verb preserves authority',passed,Route=template,Verb=verb,Actor=actor,
                        Status=status,Bytes=len(payload),EntityHeaders=entity,MediaContentType=media_type,
                        NativeGate=call('FollowUpB/LiveGate') if not passed else None)
                    if finite_head:
                        entries=[row for row in json.loads(live_ledger.read_text())['Entries'] if row['Identity']['JobItemId'] not in old_ids]
                        check('Finite native HEAD immediately purges its temporary leases',bool(entries) and all(row['State']=='Purged' for row in entries),
                            Route=template,NewEntries=len(entries),States=[row['State'] for row in entries])
    if a.metadata_transports:
        for template in templates:
            if not ('Static=true' in template or template.endswith('/original') or template.endswith('/Download')): continue
            route = template.replace('{id}', published['a']['VideoId'])
            status, payload, _, headers = request(route, users['a']['Token'])
            tag = next((v for k,v in headers.items() if k.lower() == 'etag'), None)
            check('Verified metadata route returns exact original and validator', status == 200 and digest(payload) == users['a']['Hash'] and bool(tag),
                Route=template, Status=status, Bytes=len(payload))
            metadata_tags[template] = tag
            status, payload, _, headers = request(route, users['a']['Token'], headers={'If-None-Match':tag})
            check('Verified original conditional request returns empty 304', status == 304 and not payload, Route=template, Status=status)
            status, payload, _, headers = request(route, users['b']['Token'], headers={'If-None-Match':tag})
            check('Foreign conditional request cannot disclose original validators', status in (401,403,404)
                and not any(k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges') for k in headers),
                Route=template, Status=status)
            if not template.endswith('/Download'):
                status, payload, _, headers = request(route, users['a']['Token'], method='HEAD')
                actual_tag = next((v for k,v in headers.items() if k.lower() == 'etag'), None)
                length = next((v for k,v in headers.items() if k.lower() == 'content-length'), None)
                check('Verified HEAD has no body and retains original length and ETag', status == 200 and not payload
                    and actual_tag == tag and int(length or -1) == len(file_read(published['a']['VideoPath'])),
                    Route=template, Status=status, ContentLength=length, StableETag=actual_tag == tag)
    if a.hls_chain:
        hls_chain('Videos/'+published['a']['VideoId']+'/master.m3u8?VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts')
        hls_chain('Audio/'+published['a']['VideoId']+'/master.m3u8?AudioCodec=aac&SegmentContainer=ts')
        if a.other_hls:
            hls_chain('Videos/'+published['a']['VideoId']+'/live.m3u8?VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts', kind='LiveLegacyVideo')
            hls_chain('Audio/'+published['a']['VideoId']+'/live.m3u8?AudioCodec=aac&SegmentContainer=ts', kind='LiveLegacyAudio')
        if a.verb_matrix:
            profile=call('YouTubePlugin/MyProfile',users['a']['Token'])
            deleted=call('YouTubePlugin/MyProfile/Delete',users['a']['Token'],'POST',{'ExpectedRevision':profile['Revision']})
            check('Profile deletion completes after issued HLS verb matrix',deleted['State']=='Deleted')
            for reference in hls_references:
                for verb in ('GET','HEAD','OPTIONS'):
                    status,payload,_,headers=request(reference,users['a']['Token'],method=verb)
                    entity=[key for key in headers if key.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges','location','content-location')]
                    mime=next((value.split(';')[0].lower() for key,value in headers.items() if key.lower()=='content-type'),'')
                    media=mime.startswith(('video/','audio/')) or mime in ('application/vnd.apple.mpegurl','application/x-mpegurl')
                    allowed=(200,204,401,403,404,405) if verb=='OPTIONS' else (401,403,404,405) if verb=='HEAD' and '/hls1/' not in reference else (401,403,404)
                    check('Old issued HLS verb reveals no media or validators after deletion',status in allowed and not entity and not media
                        and not payload.startswith(b'#EXTM3U') and (not payload if verb in ('HEAD','OPTIONS') else True),Verb=verb,Status=status,Bytes=len(payload),EntityHeaders=entity)
            owner_bytes('b')
            public_id=str(next(value for value in state['Libraries'] if value['Owner']=='a')['VideoId'])
            public_path='Videos/'+public_id+'/stream.mp4?Static=true'
            status,payload,_,_=request(public_path,users['b']['Token'])
            public_source=next(value for value in state['Libraries'] if value['Owner']=='a')['Folder'].rstrip('/')+'/PrivateNativeVideo_a_client.mp4'
            check('Ordinary native source stays exact after HLS owner deletion',status==200 and digest(payload)==digest(file_read(public_source)),Status=status)
    if a.source_boundaries:
        source = published['a']['VideoPath']
        backup = file_read(source)
        if a.platform == 'Linux':
            assert source.startswith('/config/data/youtube-personal/media/')
            backup_path = source+'.d-owned-backup'; scratch.append(backup_path)
            docker('exec', a.container, 'cp', '-p', source, backup_path)
        else:
            stat = pathlib.Path(source).stat(); original_times = (stat.st_atime_ns, stat.st_mtime_ns)
        foreign_original = file_read(published['b']['VideoPath'])
        foreign = (foreign_original + bytes(len(backup)))[:len(backup)]
        check('Foreign replacement has the exact A length but different content',len(foreign)==len(backup) and foreign!=backup,
            OriginalLength=len(backup),ReplacementLength=len(foreign),AttestedSHA256=digest(backup),ReplacementSHA256=digest(foreign))
        path = 'Videos/'+published['a']['VideoId']+'/stream.mp4?Static=true'
        def replace(payload):
            if a.platform == 'Linux':
                docker('exec', '-i', a.container, '/bin/sh', '-c', 'cat > "$1"', 'd-owned-write', source, data=payload)
                docker('exec', a.container, 'touch', '-r', backup_path, source)
            else:
                pathlib.Path(source).write_bytes(payload); os.utime(source, ns=original_times)
            assert file_read(source) == payload
        try:
            replace(foreign)
            if a.metadata_transports:
                for template, tag in metadata_tags.items():
                    route = template.replace('{id}', published['a']['VideoId'])
                    cases = [('GET',{'If-None-Match':tag})] + ([] if template.endswith('/Download') else [('HEAD',{})])
                    for verb, conditional in cases:
                        denied, content, _, entity_headers = request(route, users['a']['Token'], method=verb, headers=conditional)
                        check('Changed original is denied before HEAD or conditional metadata is returned', denied in (401,403,404)
                            and digest(content) != users['b']['Hash'] and not any(k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges') for k in entity_headers),
                            Route=template, Verb=verb, Status=denied)
            status, payload, _, headers = request(path, users['a']['Token'])
            check('A path containing B bytes before request is denied without foreign content',
                status in (401,403,404) and digest(payload) != users['b']['Hash'], Status=status)
        finally: replace(backup)
        owner_bytes('a'); owner_bytes('b')
        with concurrent.futures.ThreadPoolExecutor(max_workers=3) as pool:
            for phase in ('BeforeFreeze', 'AfterFreeze'):
                boundary(phase)
                future = pool.submit(request, path, users['a']['Token'])
                try:
                    wait_boundary(phase)
                    if a.platform == 'Linux' and phase == 'AfterFreeze':
                        inode_before = docker('exec', a.container, 'stat', '-c', '%i', source).strip()
                        replacement = source+'.d-new'; scratch.append(replacement)
                        docker('exec', '-i', a.container, '/bin/sh', '-c', 'cat > "$1"', 'd-owned-write', replacement, data=foreign)
                        docker('exec', a.container, 'mv', '-f', replacement, source)
                        docker('exec', a.container, 'touch', '-r', backup_path, source)
                        inode_after = docker('exec', a.container, 'stat', '-c', '%i', source).strip()
                        check('Actual Linux rename replaces the original inode after frozen input', inode_before != inode_after)
                    else: replace(foreign)
                    owner_bytes('b')
                    release_boundary()
                    status, payload, _, _ = future.result(timeout=15)
                    if phase == 'BeforeFreeze':
                        check('File replacement after authorization before frozen native input is denied',
                            status in (401,403,404) and digest(payload) != users['b']['Hash'], Status=status)
                    else:
                        check('File replacement after frozen input yields attested A bytes or denial, never B',
                            (status == 200 and digest(payload) == users['a']['Hash'])
                            or (status in (401,403,404) and digest(payload) != users['b']['Hash']),
                            Status=status, MatchesAttestedA=digest(payload) == users['a']['Hash'], MatchesForeignB=digest(payload) == users['b']['Hash'])
                finally:
                    release_boundary(); replace(backup)
                owner_bytes('a'); owner_bytes('b')
            if a.platform == 'Linux':
                saved = source+'.d-symlink-original'; scratch.append(saved)
                docker('exec', a.container, 'mv', source, saved)
                try:
                    docker('exec', a.container, 'ln', '-s', published['b']['VideoPath'], source)
                    status, payload, _, _ = request(path, users['a']['Token'])
                    check('Actual Linux symlink to B at attested A path is denied without B bytes',
                        status in (401,403,404) and digest(payload) != users['b']['Hash'], Status=status)
                    owner_bytes('b')
                finally:
                    docker('exec', a.container, 'rm', '-f', source)
                    docker('exec', a.container, 'mv', saved, source)
                owner_bytes('a')
                for scratch_path in scratch: docker('exec', a.container, 'rm', '-f', scratch_path)
                scratch.clear()
            boundary('BeforeRead')
            future = pool.submit(request, path, users['a']['Token'])
            try:
                wait_boundary('BeforeRead')
                revoked = call('FollowUpB/RevokeReceiverCredential', users['a']['Token'], 'POST', {})
                check('Exact active A credential is revoked with account and native session retained',
                    revoked['Inactive'] and revoked['SessionRetained'] and revoked['AccountRetained'])
                release_boundary()
                status, payload, _, headers = future.result(timeout=15)
                check('Already prepared source reader sends no bytes after credential revocation before read',
                    denied_or_aborted(status, payload), Status=status, ResponseBytes=len(payload), ClientReadAborted=headers.get('ClientReadAborted') == 'true')
                for reference in hls_references:
                    revoked_status, revoked_bytes, _, _ = request(reference, users['a']['Token'])
                    check('Issued HLS reference is denied after exact credential revocation', revoked_status in (401,403,404)
                        and not revoked_bytes.startswith(b'#EXTM3U'), Status=revoked_status)
            finally: release_boundary()
            name = next(x['Name'] for x in state['Users'] if x['Owner'] == 'a')
            login = call('Users/AuthenticateByName', method='POST', body={'Username': name, 'Pw': ''},
                headers={'Authorization': 'MediaBrowser Client="D native transport",Device="Isolated",DeviceId="d-native-a",Version="1"'})
            users['a']['Token'] = login['AccessToken']
            owner_bytes('a'); owner_bytes('b')
            if a.hls_chain:
                if a.other_hls:
                    for old in hls_references:
                        status, content, _, _ = request(old, users['a']['Token'])
                        check('New active credential cannot reuse old credential HLS reference', status in (401,403,404)
                            and not content.startswith(b'#EXTM3U'), Status=status)
                # Reissue with the new active credential so profile deletion
                # is an independent denial cause, not an old-token replay.
                hls_references.clear()
                hls_chain('Videos/'+published['a']['VideoId']+'/master.m3u8?VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts')
                if a.other_hls:
                    hls_chain('Videos/'+published['a']['VideoId']+'/live.m3u8?VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts', kind='LiveLegacyVideo')
            boundary('BeforeRead')
            future = pool.submit(request, path, users['a']['Token'])
            try:
                wait_boundary('BeforeRead')
                view = call('YouTubePlugin/MyProfile', users['a']['Token'])
                deletion = pool.submit(call, 'YouTubePlugin/MyProfile/Delete', users['a']['Token'], 'POST', {'ExpectedRevision': view['Revision']})
                deleted = deletion.result(timeout=3)
                check('Production profile deletion completes while its actual native reader is paused', deleted['State'] == 'Deleted')
                owner_bytes('b')
                release_boundary()
                status, payload, _, _ = future.result(timeout=15)
                check('Already prepared native reader sends no bytes after profile deletion before read',
                    denied_or_aborted(status, payload), Status=status, ResponseBytes=len(payload))
            finally: release_boundary()
            status, payload, _, headers = request(path, users['a']['Token'])
            check('Old private source is denied after completed production profile deletion',
                status in (401,403,404) and not any(key.lower() in ('etag','content-range','last-modified','content-disposition') for key in headers), Status=status)
            owner_bytes('b')
            for reference in hls_references:
                status, payload, _, _ = request(reference, users['a']['Token'])
                check('Issued HLS reference is denied after completed production profile deletion', status in (401,403,404)
                    and not payload.startswith(b'#EXTM3U'), Status=status)
    completed = True
finally:
    descriptions = call('FollowUpD/DescribeTransports') if a.describe_results else None
    if a.platform == 'Linux':
        for scratch_path in scratch:
            try: docker('exec', a.container, 'rm', '-f', scratch_path)
            except Exception: cleanup['ScratchRemovalFailed'] = True
    for owner in users:
        try:
            status, _, profile, _ = request('YouTubePlugin/MyProfile', users[owner]['Token'])
            if status in (401,403):
                name = next(x['Name'] for x in state['Users'] if x['Owner'] == owner)
                login = call('Users/AuthenticateByName', method='POST', body={'Username': name, 'Pw': ''},
                    headers={'Authorization': 'MediaBrowser Client="D cleanup",Device="Isolated",DeviceId="d-cleanup-'+owner+'",Version="1"'})
                assert login['User']['Id'] == users[owner]['Id']
                users[owner]['Token'] = login['AccessToken']
                profile = call('YouTubePlugin/MyProfile', users[owner]['Token'])
            elif status != 200: raise RuntimeError('Owned cleanup profile read failed')
            if profile['State'] != 'Deleted':
                call('YouTubePlugin/MyProfile/Delete', users[owner]['Token'], 'POST', {'ExpectedRevision': profile['Revision']})
            call('FollowUpB/Retire', method='POST', body={'OwnerUserId': users[owner]['Id']})
            cleanup[owner+'Retired'] = True
            if owner in published: cleanup[owner+'PrivateSourceAbsentBeforeServerStop'] = not file_exists(published[owner]['VideoPath'])
        except Exception: cleanup[owner+'Retired'] = False
    installed = fixture/('plugins' if a.platform == 'Linux' else 'data/plugins')/'Emby.YouTubePlugin.dll'
    output = dict(Completed=completed, DClosed=False, BaselineOnly=not a.source_boundaries, SourceBoundaries=a.source_boundaries, OtherHls=a.other_hls, MetadataTransports=a.metadata_transports, VerbMatrix=a.verb_matrix, HlsVerbsOnly=a.hls_verbs_only, ProductionPublisher=True, Platform=a.platform,
        EmbyVersion=native_version, ExpectedEmbyVersion=expected_version, NativeContractAudit=contract_audit, RangeMatrix=a.range_matrix, Matrix=a.matrix,
        InstalledPluginSHA256=digest(installed.read_bytes()),
        Observations=rows, Cleanup=cleanup, CandidateBuild=build, FixtureSourceSHA256=fixture_sources, TransportDescriptions=descriptions,
        TestFixtureDLLSHA256=test_fixture_sha, HarnessSHA256=harness_sha,
        NativeImage=dict(ImageId=inspection['Image'],RequestedImage=inspection['Config']['Image'],RepackProof=image_proof) if a.platform=='Linux' else None,
        ControlSourceSHA256=control_hashes,ControlSourcesStable=all(hashlib.sha256((root/k).read_bytes()).hexdigest().upper()==v for k,v in control_hashes.items()),
        SourcesStable=all(digest((root/k).read_bytes())==v for k,v in {**fixture_sources,**build['SourceSHA256']}.items()),
        ArtifactMatched=digest(installed.read_bytes()) == build['PluginSHA256'] == digest((root/'bin/Release/net6.0/Emby.YouTubePlugin.dll').read_bytes())
            and digest(test_fixture_path.read_bytes()) == test_fixture_sha,
        HarnessStable=hashlib.sha256(harness.read_bytes()).hexdigest().upper() == harness_sha,
        Scope='Current-code native route observations on real Publisher sources; neither positive support nor closure is inferred from status codes alone')
    a.output.write_text(json.dumps(output, indent=2)+'\n')
print('D native transport observations:', len(rows), '; foreign failures:', sum(x.get('ForeignIsolation') is False for x in rows))
