"""Actual native mutations and store failures with production transport guards installed."""
import argparse, concurrent.futures, hashlib, http.client, json, pathlib, subprocess, time
import urllib.error, urllib.parse, urllib.request
from docker_control import command as docker_command, host_path

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--platform', choices=('Windows', 'Linux'), default='Windows')
p.add_argument('--container')
a = p.parse_args()
fixture = a.fixture.resolve(strict=True)
storage = pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
assert fixture.parent == storage and fixture.name.startswith(('d-closure-verbs-20261027-', 'd-closure-linux-derived-20261027-'))
linux = a.platform == 'Linux'
if linux:
    assert a.container and a.container.startswith('codex-emby-d-source-')
    inspection = json.loads(subprocess.check_output(docker_command(['inspect', a.container]), text=True, timeout=20))[0]
    assert inspection['State']['Running'] and any(m['Destination'] == '/config' and host_path(m['Source']).resolve() == fixture for m in inspection['Mounts'])
    assert inspection['HostConfig']['PortBindings']['18180/tcp'] == [{'HostIp': '127.0.0.1', 'HostPort': '18182'}]
state_file = fixture/'client-state.json' if linux else root/'verification/PersonalChannels/bin/native-client-state.json'
state = json.loads(state_file.read_text(encoding='utf-8-sig'))
assert pathlib.Path(state['FixtureRoot']).resolve() == fixture
admin = json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
base = 'http://127.0.0.1:' + ('18182' if linux else '18180') + '/emby/'
personal = '/config/data/youtube-personal' if linux else str(fixture/'data/data/youtube-personal')
plugins = fixture/('plugins' if linux else 'data/plugins')
output = fixture/'native-races.json'
assert not output.exists(), 'Preserve previous evidence'
candidate = json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
def digest(data): return hashlib.sha256(data).hexdigest().upper()
assert digest((plugins/'Emby.YouTubePlugin.dll').read_bytes()) == candidate['PluginSHA256']
paths = list(root.glob('*.cs')) + list(root.glob('*.csproj')) + [pathlib.Path(__file__).resolve()]
paths += list((root/'verification/FollowUp/D/Closure/Fixture').glob('*.cs'))
paths += [root/'verification/FollowUp/D/Closure'/name for name in ('docker_control.py', 'Locations.ps1')]
def sources(): return {path.relative_to(root).as_posix(): digest(path.read_bytes()) for path in paths}
before = sources()
rows, users, published, cleanup, saved = [], {}, {}, {}, {}
completed, failure, mutated = False, None, False

def persist():
    result = dict(Completed=completed, DClosed=False, Platform=a.platform, EmbyVersion='4.10.1.0',
        PluginSHA256=candidate['PluginSHA256'], FixtureSHA256=digest((plugins/'FollowUpBFixture.dll').read_bytes()),
        SourceSHA256=before, SourcesUnchanged=before == sources(), Observations=rows, Cleanup=cleanup, FailureType=failure,
        Scope='Native source/path/parent mutation, later reads and publication/binding store failure; partial D4 evidence')
    temporary = output.with_suffix('.json.tmp')
    temporary.write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
    temporary.replace(output)

def check(label, passed, **details):
    rows.append(dict(Label=label, Pass=bool(passed), **details)); persist()
    assert passed, label

def request(path, token=admin, method='GET', body=None, device=None):
    headers = {'X-Emby-Token': token} if token else {}
    device = device or 'd-races-'+('a' if token == users.get('a', {}).get('Token') else 'b' if token == users.get('b', {}).get('Token') else 'admin')
    headers['Authorization'] = 'MediaBrowser Client="D native races",Device="Isolated",DeviceId="'+device+'",Version="1"'
    data = json.dumps(body).encode() if body is not None else None
    if data is not None: headers['Content-Type'] = 'application/json'
    try:
        try: response = urllib.request.urlopen(urllib.request.Request(base+path, data=data, headers=headers, method=method), timeout=20)
        except urllib.error.HTTPError as error: response = error
        with response:
            try: payload = response.read()
            except http.client.IncompleteRead as error: payload = error.partial
            status, result_headers = response.status, dict(response.headers)
    except (ConnectionResetError, http.client.RemoteDisconnected): return 0, b'', None, {}
    try: value = json.loads(payload)
    except (ValueError, UnicodeDecodeError): value = None
    return status, payload, value, result_headers

def call(path, token=admin, method='GET', body=None, device=None):
    status, _, value, _ = request(path, token, method, body, device)
    assert status in (200, 204), 'Native setup HTTP '+str(status)+': '+path.split('?')[0]
    return value

def owned(path):
    if linux: assert path.startswith('/config/') and '..' not in pathlib.PurePosixPath(path).parts
    else: assert pathlib.Path(path).resolve().is_relative_to(fixture)

def read(path):
    owned(path)
    return subprocess.check_output(docker_command(['exec', a.container, 'cat', path]), timeout=20) if linux else pathlib.Path(path).read_bytes()

def write(path, data):
    owned(path)
    if linux: subprocess.run(docker_command(['exec', '-i', a.container, 'tee', path]), input=data, stdout=subprocess.DEVNULL, timeout=20, check=True)
    else: pathlib.Path(path).write_bytes(data)

def original(owner, token=None, method='GET'):
    return request('Videos/'+published[owner]['VideoId']+'/stream.mp4?Static=true', users[owner]['Token'] if token is None else token, method)

def positive(owner):
    status, content, _, _ = original(owner)
    check(owner+' retains exact attested original', status == 200 and digest(content) == users[owner]['Hash'], Status=status)

def public():
    entry = next(value for value in state['Libraries'] if value['Owner'] == 'a')
    source = entry['Folder'].rstrip('/\\')+'/PrivateNativeVideo_a_client.mp4'
    status, content, _, _ = request('Videos/'+str(entry['VideoId'])+'/stream.mp4?Static=true', users['b']['Token'])
    check('Ordinary native library remains exact', status == 200 and digest(content) == digest(read(source)), Status=status)

def denial(label, owner='a', token=None, prepared=False):
    status, content, _, headers = original(owner, token)
    media = content.startswith(b'#EXTM3U') or len(content) >= 8 and content[4:8] == b'ftyp'
    entity = [key for key in headers if key.lower() in ('etag', 'last-modified', 'content-range', 'content-disposition', 'accept-ranges')]
    check(label, (status in (401, 403, 404) and not media and not entity) or prepared and status in (0, 200) and not content,
        Status=status, ResponseBytes=len(content), EntityHeaders=entity)

def mutation(action):
    global mutated
    value = call('FollowUpD/NativeSourceMutation', method='POST', body=dict(Action=action,
        ItemId=int(published['a']['VideoId']), ForeignItemId=int(published['b']['VideoId'])))
    mutated = action != 'Restore'
    check('Native metadata '+action+' is saved and read back', value.get('Restored', value.get('Mutated')))

def release(): call('FollowUpD/SourceBoundary', method='POST', body={'Release': True})

try:
    call('PersonalChannelsFixture/ProductionServiceGate', method='POST', body={'DisableExperimentalGuard': True})
    for owner in ('a', 'b'):
        account = next(value for value in state['Users'] if value['Owner'] == owner)
        # Login establishes exactly the same per-owner device used by requests.
        login = call('Users/AuthenticateByName', None, 'POST', {'Username': account['Name'], 'Pw': ''}, device='d-races-'+owner)
        users[owner] = dict(Id=account['UserId'], Token=login['AccessToken'])
        policy = call('Users/'+account['UserId'])['Policy']; policy['EnableAllFolders'] = True
        call('Users/'+account['UserId']+'/Policy', method='POST', body=policy)
        call('YouTubePlugin/MyProfile', users[owner]['Token'], 'POST', {'ExpectedRevision': 0, 'Channels': ['UC'+'a'*22]})
        entry = next(value for value in state['Libraries'] if value['Owner'] == owner)
        published[owner] = call('FollowUpB/Publish', method='POST', body=dict(OwnerUserId=account['UserId'],
            Source=entry['Folder'].rstrip('/\\')+'/PrivateNativeVideo_'+owner+'_client.mp4', VideoId='DRaces'+owner.upper()+'0001'))
        check('Publisher records '+owner+' original content proof', published[owner]['ContentProofRecorded'])
        users[owner]['Hash'] = digest(read(published[owner]['VideoPath'])); positive(owner)
    journal_path = personal+'/publication-journal.json'
    journal = json.loads(read(journal_path))
    check('Both native publications have active journal entries', len(journal['Entries']) == 2 and all(e['State'] == 'Active' for e in journal['Entries']))
    public()
    for action in ('Path', 'VideoParent', 'PhysicalParent'):
        try:
            mutation(action)
            denial(action+' denies old A source to owner')
            denial(action+' denies A source to B', token=users['b']['Token'])
            positive('b'); public()
        finally:
            if mutated: mutation('Restore')
        positive('a'); positive('b')
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
        for action in ('Path', 'VideoParent', 'PhysicalParent'):
            call('FollowUpD/SourceBoundary', method='POST', body={'ItemId': int(published['a']['VideoId']), 'Phase': 'BeforeRead'})
            pending = pool.submit(original, 'a')
            try:
                deadline = time.monotonic()+10
                while time.monotonic() < deadline:
                    boundary = call('FollowUpD/SourceBoundary')
                    if boundary['Active'] and boundary['Reached']: break
                    time.sleep(.05)
                check('Actual reader pauses before '+action, boundary['Active'] and boundary['Reached'] and not boundary['TimedOut'])
                mutation(action); positive('b'); release()
                status, content, _, _ = pending.result(timeout=20)
                check('Prepared native body rechecks '+action+' before later I/O', status in (0, 200) and not content or status in (401, 403, 404)
                    and not (len(content) >= 8 and content[4:8] == b'ftyp'), Status=status, ResponseBytes=len(content))
            finally:
                release()
                if mutated: mutation('Restore')
                pending.result(timeout=20)
            positive('a'); positive('b'); public()
    for name in ('native-reference-bindings.json', 'publication-journal.json', 'original-content-attestations.json'):
        path = personal+'/'+name; saved[path] = read(path)
        try:
            write(path, b'{invalid-d-owned-document')
            denial(name+' corruption denies A'); denial(name+' corruption denies B', owner='b'); public()
        finally:
            write(path, saved.pop(path))
        positive('a'); positive('b'); public()
    completed = True
except BaseException as error:
    failure = type(error).__name__
    raise
finally:
    if mutated:
        mutation('Restore')
    for path, data in saved.items(): write(path, data)
    for owner in published:
        try:
            profile = call('YouTubePlugin/MyProfile', users[owner]['Token'])
            if profile['State'] != 'Deleted': call('YouTubePlugin/MyProfile/Delete', users[owner]['Token'], 'POST', {'ExpectedRevision': profile['Revision']})
            retired = call('FollowUpB/Retire', method='POST', body={'OwnerUserId': users[owner]['Id']})
            cleanup[owner+'Retired'] = True
        except Exception: cleanup[owner+'Retired'] = False
    persist()
print('Native race/store checks:', len(rows), '; completed:', completed)
