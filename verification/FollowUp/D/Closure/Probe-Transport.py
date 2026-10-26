"""Observe native transport boundaries on an actual Publisher-generated source."""
import argparse, concurrent.futures, hashlib, http.client, json, os, pathlib, subprocess, time, urllib.error, urllib.parse, urllib.request

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
p.add_argument('--port', type=int, default=18180)
p.add_argument('--source-boundaries', action='store_true')
p.add_argument('--platform', choices=('Windows','Linux'), default='Windows')
p.add_argument('--container')
a = p.parse_args()
fixture = a.fixture.resolve(strict=True)
assert fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin') and not a.output.exists()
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
users = {}; published = {}; rows = []; cleanup = {}; completed = False; scratch = []
if a.platform == 'Linux': assert a.container and a.container.startswith('codex-emby-d-')

def docker(*args, data=None):
    return subprocess.check_output(['docker', *args], input=data, stderr=subprocess.PIPE)

def file_read(path):
    if a.platform == 'Linux':
        assert path.startswith('/config/')
        return docker('exec', a.container, 'cat', path)
    return pathlib.Path(path).read_bytes()

def file_exists(path):
    if a.platform == 'Linux':
        assert path.startswith('/config/')
        result = subprocess.run(['docker', 'exec', a.container, 'test', '-e', path], stdout=subprocess.DEVNULL)
        assert result.returncode in (0,1)
        return result.returncode == 0
    return pathlib.Path(path).exists()

def request(path, token=admin, method='GET', body=None, headers=None):
    h = {'X-Emby-Token': token} if token else {}
    if headers: h.update(headers)
    data = json.dumps(body).encode() if body is not None else None
    if data is not None: h['Content-Type'] = 'application/json'
    try:
        try:
            response = urllib.request.urlopen(urllib.request.Request(base+path, data=data, headers=h, method=method), timeout=15)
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

def check(label, passed, **details):
    rows.append(dict(Label=label, Pass=bool(passed), **details))
    if not passed: raise AssertionError(label)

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
    call('PersonalChannelsFixture/ProductionServiceGate', method='POST', body={'DisableExperimentalGuard': True})
    assert call('PersonalChannelsFixture/ProductionServiceGate')['Installed']
    software = call('FollowUpB/SoftwareFixture', method='POST', body={})
    assert software['NativeSoftwareCapabilitiesReady'] and software['NativeSoftwareCodecsReady']
    for owner in ('a', 'b'):
        user = next(x for x in state['Users'] if x['Owner'] == owner)
        login = call('Users/AuthenticateByName', method='POST', body={'Username': user['Name'], 'Pw': ''},
            headers={'Authorization': 'MediaBrowser Client="D native transport",Device="Isolated",DeviceId="d-native-'+owner+'",Version="1"'})
        users[owner] = dict(Id=user['UserId'], Token=login['AccessToken'])
        policy = call('Users/'+user['UserId'])['Policy']; policy['EnableAllFolders'] = True
        call('Users/'+user['UserId']+'/Policy', method='POST', body=policy)
        call('YouTubePlugin/MyProfile', users[owner]['Token'], 'POST', {'ExpectedRevision': 0, 'Channels': ['UC'+'a'*22]})
        library = next(x for x in state['Libraries'] if x['Owner'] == owner)
        source = library['Folder'].rstrip('/')+'/PrivateNativeVideo_'+owner+'_client.mp4' if a.platform == 'Linux' else str(pathlib.Path(library['Folder'])/('PrivateNativeVideo_'+owner+'_client.mp4'))
        published[owner] = call('FollowUpB/Publish', method='POST', body={'OwnerUserId': user['UserId'], 'Source': str(source), 'VideoId': 'DNative'+owner.upper()+'001'})
        assert published[owner]['ContentProofRecorded']
        users[owner]['Hash'] = digest(file_read(published[owner]['VideoPath']))
    templates = [
        'Videos/{id}/stream.mp4?Static=true', 'Videos/{id}/stream?Static=true', 'Videos/{id}/original',
        'Audio/{id}/stream.mp4?Static=true', 'Audio/{id}/stream?Static=true', 'Audio/{id}/original',
        'Videos/{id}/stream.mp4?Static=false&VideoCodec=mpeg4&AudioCodec=aac&VideoBitrate=2000000&AudioBitrate=128000',
        'Videos/{id}/master.m3u8?VideoCodec=h264&AudioCodec=aac',
        'Videos/{id}/main.m3u8?VideoCodec=h264&AudioCodec=aac',
        'Audio/{id}/master.m3u8?AudioCodec=aac', 'Audio/{id}/universal?Container=mp3&AudioCodec=mp3']
    for template in templates:
        path = template.replace('{id}', published['a']['VideoId'])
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
    for owner in ('a', 'b'):
        status, payload, _, _ = request('Videos/'+published[owner]['VideoId']+'/stream.mp4?Static=true', users[owner]['Token'])
        assert status == 200 and digest(payload) == users[owner]['Hash'], 'Owner baseline bytes missing'
    if a.source_boundaries:
        source = published['a']['VideoPath']
        backup = file_read(source)
        if a.platform == 'Linux':
            assert source.startswith('/config/data/youtube-personal/media/')
            backup_path = source+'.d-owned-backup'; scratch.append(backup_path)
            docker('exec', a.container, 'cp', '-p', source, backup_path)
        else:
            stat = pathlib.Path(source).stat(); original_times = (stat.st_atime_ns, stat.st_mtime_ns)
        foreign = file_read(published['b']['VideoPath'])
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
                        docker('exec', a.container, 'cp', published['b']['VideoPath'], replacement)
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
            finally: release_boundary()
            name = next(x['Name'] for x in state['Users'] if x['Owner'] == 'a')
            login = call('Users/AuthenticateByName', method='POST', body={'Username': name, 'Pw': ''},
                headers={'Authorization': 'MediaBrowser Client="D native transport",Device="Isolated",DeviceId="d-native-a",Version="1"'})
            users['a']['Token'] = login['AccessToken']
            owner_bytes('a'); owner_bytes('b')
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
    completed = True
finally:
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
    output = dict(Completed=completed, DClosed=False, BaselineOnly=not a.source_boundaries, SourceBoundaries=a.source_boundaries, ProductionPublisher=True, Platform=a.platform,
        EmbyVersion='4.10.1.0', InstalledPluginSHA256=digest(installed.read_bytes()),
        Observations=rows, Cleanup=cleanup, CandidateBuild=build, FixtureSourceSHA256=fixture_sources,
        TestFixtureDLLSHA256=test_fixture_sha, HarnessSHA256=harness_sha,
        ArtifactMatched=digest(installed.read_bytes()) == build['PluginSHA256'] == digest((root/'bin/Release/net6.0/Emby.YouTubePlugin.dll').read_bytes())
            and digest(test_fixture_path.read_bytes()) == test_fixture_sha,
        HarnessStable=hashlib.sha256(harness.read_bytes()).hexdigest().upper() == harness_sha,
        Scope='Current-code native route observations on real Publisher sources; neither positive support nor closure is inferred from status codes alone')
    a.output.write_text(json.dumps(output, indent=2)+'\n')
print('D native transport observations:', len(rows), '; foreign failures:', sum(x.get('ForeignIsolation') is False for x in rows))
