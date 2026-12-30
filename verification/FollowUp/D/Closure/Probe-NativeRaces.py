"""Actual native mutations and store failures with production transport guards installed."""
import argparse, concurrent.futures, hashlib, http.client, json, os, pathlib, subprocess, time
import urllib.error, urllib.parse, urllib.request, uuid
from docker_control import command as docker_command, host_path

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--platform', choices=('Windows', 'Linux'), default='Windows')
p.add_argument('--container')
p.add_argument('--restart-checks', action='store_true')
p.add_argument('--private-volume')
p.add_argument('--extended-io', action='store_true')
a = p.parse_args()
fixture = a.fixture.resolve(strict=True)
from FixturePaths import owned as owned_fixture
storage= pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-Preview').resolve(strict=True)
assert owned_fixture(fixture,'d-closure-verbs-preview-', 'd-closure-linux-derived-preview-')
linux = a.platform == 'Linux'
if linux:
    assert a.container and a.container.startswith('codex-emby-d-source-')
    inspection = json.loads(subprocess.check_output(docker_command(['inspect', a.container]), text=True, timeout=20))[0]
    assert inspection['State']['Running'] and any(m['Destination'] == '/config' and host_path(m['Source']).resolve() == fixture for m in inspection['Mounts'])
    assert inspection['HostConfig']['PortBindings']['18180/tcp'] == [{'HostIp': '127.0.0.1', 'HostPort': '18182'}]
    if a.restart_checks:
        assert a.private_volume and a.private_volume.startswith('codex-emby-d-private-')
        assert any(m['Type'] == 'volume' and m['Name'] == a.private_volume
            and m['Destination'] == '/config/data/youtube-personal' for m in inspection['Mounts'])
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
paths = [root/path for path in candidate['SourceSHA256']] + [pathlib.Path(__file__).resolve()]
for folder in ('verification/FollowUp/D/Closure/Fixture', 'verification/FollowUp/B/Fixture', 'verification/PersonalChannels', 'verification/EmbyFixture'):
    paths += list((root/folder).glob('*.cs')) + list((root/folder).glob('*.csproj'))
paths += [root/'verification/PersonalChannels/Start-NativeClientFixture.ps1', root/'verification/EmbyFixture/Start-IsolatedServer.ps1']
paths += [root/'verification/FollowUp/D/Closure'/name for name in ('docker_control.py', 'Locations.ps1',
    'Linux-Clients.py', 'Run-NativeRaces.ps1', 'Run-NativeRecovery.ps1', 'NativeRecoveryControl.py')]
def sources(): return {path.relative_to(root).as_posix(): digest(path.read_bytes()) for path in paths}
before = sources()
def plugin_hashes(): return {path.name: digest(path.read_bytes()) for path in sorted(plugins.glob('*.dll'))}
native_plugins = plugin_hashes()
rows, users, published, cleanup, saved = [], {}, {}, {}, {}
diagnostics = []
source_inputs = {}
fixture_input_proofs = {}
link_backup = None
file_retirements = []
republications = 0
completed, failure, mutated = False, None, False

def persist():
    result = dict(Completed=completed, DClosed=False, Platform=a.platform, EmbyVersion='4.10.1.0',
        PluginSHA256=candidate['PluginSHA256'], FixtureSHA256=digest((plugins/'FollowUpBFixture.dll').read_bytes()),
        SourceSHA256=before, SourcesUnchanged=before == sources(), Observations=rows, Diagnostics=diagnostics,
        WholeConfiguredLibraryMove=True, Republications=republications, Cleanup=cleanup, FailureType=failure,
        NativeRestartChecks=a.restart_checks, PersistentPrivateVolume=a.private_volume,
        NativePluginFilesSHA256=native_plugins, NativePluginFilesUnchanged=native_plugins == plugin_hashes(),
        ExtendedSourceIO=a.extended_io, FixtureInputSHA256=fixture_input_proofs,
        NativeRescanRecovery=a.extended_io, NativeFileIdentityRetirements=file_retirements,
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
            chunks = []
            try:
                while True:
                    block = response.read(65536)
                    if not block: break
                    chunks.append(block)
            except http.client.IncompleteRead as error: chunks.append(error.partial)
            except ConnectionResetError: pass
            payload = b''.join(chunks)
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
    if status != 200 or digest(content) != users[owner]['Hash']:
        detail = dict(Stage='OwnerControlFailure', Owner=owner, Status=status, ResponseSHA256=digest(content),
            ExpectedSHA256=users[owner]['Hash'])
        try:
            detail['CurrentSourceSHA256'] = digest(read(published[owner]['VideoPath']))
            detail['ServiceGate'] = call('PersonalChannelsFixture/ProductionServiceGate')
            if owner == 'a':
                detail['Native'] = call('FollowUpD/NativeSourceMutation', method='POST', body=dict(Action='Inspect',
                    ItemId=int(published[owner]['VideoId']), RootId=int(published[owner]['RootId'])))
        except Exception as error: detail['DiagnosticErrorType'] = type(error).__name__
        diagnostics.append(detail)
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
        ItemId=int(published['a']['VideoId']), ForeignItemId=int(published['b']['VideoId']), RootId=int(published['a']['RootId'])))
    mutated = action != 'Restore'
    check('Native metadata '+action+' is saved and read back', value.get('Restored', value.get('Mutated')))

def release(): call('FollowUpD/SourceBoundary', method='POST', body={'Release': True})

def recover_moved_library(reason='library move'):
    global republications
    old = published['a']
    diagnostics.append(call('FollowUpD/NativeSourceMutation', method='POST', body=dict(Action='Inspect',
        ItemId=int(old['VideoId']), RootId=int(old['RootId']))))
    # Restoring native path options alone need not restore the original native
    # location graph. Retire through the real profile/lifecycle, then publish
    # a new generation; never edit ownership tombstones to revive an old ID.
    view = call('YouTubePlugin/MyProfile', users['a']['Token'])
    deleted = call('YouTubePlugin/MyProfile/Delete', users['a']['Token'], 'POST', {'ExpectedRevision': view['Revision']})
    call('FollowUpB/Retire', method='POST', body={'OwnerUserId': users['a']['Id']})
    fresh = call('YouTubePlugin/MyProfile', users['a']['Token'], 'POST', {'ExpectedRevision': deleted['Revision'], 'Channels': ['UC'+'a'*22]})
    check('Explicit owner recovery creates a new generation after '+reason, uuid.UUID(fresh['GenerationId']).hex != old['Generation'])
    republications += 1
    published['a'] = call('FollowUpB/Publish', method='POST', body=dict(OwnerUserId=users['a']['Id'],
        Source=source_inputs['a'], VideoId='DRepubA'+str(republications).zfill(4)))
    check('Native recovery publishes a fresh attested original', published['a']['ContentProofRecorded']
        and published['a']['VideoId'] != old['VideoId'] and published['a']['RootId'] != old['RootId']
        and published['a']['Generation'] == uuid.UUID(fresh['GenerationId']).hex)
    status, content, _, headers = request('Videos/'+old['VideoId']+'/stream.mp4?Static=true', users['a']['Token'])
    check('Retired '+('pre-move' if reason == 'library move' else 'pre-retirement')+' reference stays denied after owner recovery', status in (401,403,404)
        and not (len(content) >= 8 and content[4:8] == b'ftyp')
        and not any(k.lower() in ('etag','content-range','last-modified') for k in headers), Status=status)

def native_restart(label):
    from NativeRecoveryControl import restart
    def inspect():
        return json.loads(subprocess.check_output(docker_command(['inspect', a.container]), text=True, timeout=20))[0]
    def ready():
        info = call('System/Info/Public')
        if info['Version'] != '4.10.1.0' or info['ServerName'] != 'Isolated Watch State Test': return False
        # Check startup before any fixture installation/disable action. A
        # later repair must not conceal a competing experimental startup hook.
        guard = call('PersonalChannelsFixture/Guard')
        service = call('PersonalChannelsFixture/ProductionServiceGate')
        state = dict(Stage='NativeRestartReadiness', PrototypeEnabled=guard['Enabled'],
            ServiceInstalled=service['Installed'], ServiceError=service['Error'])
        if not diagnostics or diagnostics[-1] != state:
            diagnostics.append(state); persist()
        return not guard['Enabled'] and service['Installed']
    proof = restart(fixture, linux, a.container, docker_command, inspect, ready)
    check(label, proof['NativeProcessReplaced'], Restart=proof)

def prepare_input(owner, original_path):
    if not a.extended_io: return original_path
    data = read(original_path)
    size = 2 * 1024 * 1024
    assert len(data) + 8 < size and data[4:8] == b'ftyp'
    # A valid MP4 free box gives the native reader multiple real I/O blocks,
    # without replacing the production reader or introducing new media.
    content = data + (size-len(data)).to_bytes(4, 'big') + b'free' + bytes(size-len(data)-8)
    directory = '/config/d-race-inputs' if linux else str(fixture/'d-race-inputs')
    if linux:
        subprocess.run(docker_command(['exec', a.container, 'mkdir', '-p', directory]), check=True, timeout=20)
    else: pathlib.Path(directory).mkdir(exist_ok=True)
    path = directory+'/PrivateNativeVideo_'+owner+'_lateio.mp4'
    write(path, content)
    fixture_input_proofs[owner] = dict(Path=path, Bytes=len(content), SHA256=digest(content))
    check('Synthetic '+owner+' has a complete two-MiB native MP4 input', len(content) == size and digest(read(path)) == digest(content))
    return path

def wait_read_boundary():
    deadline = time.monotonic()+10
    while time.monotonic() < deadline:
        state = call('FollowUpD/SourceBoundary')
        if state['Active'] and state['Reached'] and not state['TimedOut']: return state
        time.sleep(.05)
    raise AssertionError('Native reader did not reach its later I/O boundary')

def transfer_change(label, apply, restore, must_abort=True):
    expected = read(published['a']['VideoPath'])
    call('FollowUpD/SourceBoundary', method='POST', body={'ItemId': int(published['a']['VideoId']), 'Phase': 'AfterSomeBytes'})
    with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
        pending = pool.submit(original, 'a')
        try:
            boundary = wait_read_boundary()
            check(label+' pauses the actual reader after at least 64 KiB', boundary['ReadPosition'] >= 65536,
                ReaderBytes=boundary['ReadPosition'], SourceBytes=len(expected))
            apply()
            positive('b'); public(); release()
            status, content, _, _ = pending.result(timeout=20)
            maximum = boundary['ReadPosition'] if must_abort else len(expected)
            directory = fixture/'received-races'; directory.mkdir(exist_ok=True)
            artifact = directory/(str(len(rows))+'.bin')
            assert not artifact.exists(), 'Preserve previous received bytes'
            artifact.write_bytes(content)
            check(label+' returns only the authorized A prefix after mutation', status == 200 and 0 < len(content) <= maximum
                and content == expected[:len(content)] and (len(content) < len(expected) if must_abort else True),
                Status=status, ReceivedBytes=len(content), ReaderBytesAtMutation=boundary['ReadPosition'], SourceBytes=len(expected),
                ReceivedSHA256=digest(content), ExpectedPrefixSHA256=digest(expected[:len(content)]), MustAbort=must_abort,
                ReceivedArtifact=artifact.relative_to(fixture).as_posix())
        finally:
            release()
            try: pending.result(timeout=20)
            finally: restore()

def hardlink_replace(force_native_rescan=False):
    global link_backup
    assert link_backup is None
    source, foreign = published['a']['VideoPath'], published['b']['VideoPath']
    backup = source+'.d-link-original'
    owned(source); owned(foreign); owned(backup)
    if linux:
        subprocess.run(docker_command(['exec', a.container, 'test', '!', '-e', backup]), check=True, timeout=20)
        subprocess.run(docker_command(['exec', a.container, 'mv', source, backup]), check=True, timeout=20)
        link_backup = (source, backup)
        try:
            if force_native_rescan: rescan_missing_source()
            subprocess.run(docker_command(['exec', a.container, 'ln', foreign, source]), check=True, timeout=20)
        except BaseException:
            subprocess.run(docker_command(['exec', a.container, 'mv', backup, source]), check=True, timeout=20)
            link_backup = None
            raise
        ids = subprocess.check_output(docker_command(['exec', a.container, 'stat', '-c', '%i', source, foreign]), text=True, timeout=20).splitlines()
        same = len(ids) == 2 and ids[0] == ids[1]
    else:
        assert not pathlib.Path(backup).exists()
        os.replace(source, backup)
        link_backup = (source, backup)
        try:
            if force_native_rescan: rescan_missing_source()
            os.link(foreign, source)
        except BaseException:
            os.replace(backup, source)
            link_backup = None
            raise
        same = os.stat(source).st_ino == os.stat(foreign).st_ino
    replacement, prior = read(source), read(backup)
    check('Actual A and B paths share the same hardlinked file identity', same and len(replacement) == len(prior)
        and digest(replacement) != digest(prior), SameLength=len(replacement) == len(prior),
        DifferentContent=digest(replacement) != digest(prior))

def rescan_missing_source():
    proof = call('FollowUpD/NativeSourceMutation', method='POST', body=dict(Action='RescanMissingSource',
        ItemId=int(published['a']['VideoId']), ForeignItemId=int(published['b']['VideoId']), RootId=int(published['a']['RootId'])))
    check('Actual native rescan retires the temporarily missing A source', proof['NativeRescanCompleted']
        and proof['OriginalItemAbsent'] and proof['OriginalFileStillBackedUp'], NativeRescan=proof)

def recover_retired_file_identity(required=False):
    # A native scan may legitimately remove the old row while the pathname is
    # absent. Inspect that identity before making any owner control request;
    # never retry a denied existing identity or resurrect an ownership binding.
    proof = call('FollowUpD/NativeSourceMutation', method='POST', body=dict(Action='Inspect',
        ItemId=int(published['a']['VideoId']), RootId=int(published['a']['RootId'])))
    if proof['ItemPresent']:
        assert not required, 'Forced native retirement did not persist'
        return
    restored_hash = digest(read(published['a']['VideoPath']))
    check('Restored original cannot revive a retired native identity', proof['AttestedFilePresent']
        and proof['ProfileGenerationMatches'] and proof['Decision'] == 'Denied' and restored_hash == users['a']['Hash'],
        Native=proof, RestoredSHA256=restored_hash, Forced=required)
    file_retirements.append(dict(Native=proof, RestoredSHA256=restored_hash, Forced=required))
    denial('Restored pathname retains denial of retired A reference')
    positive('b'); public()
    recover_moved_library('native identity retirement')

def restore_hardlink():
    global link_backup
    if link_backup is None: return
    source, backup = link_backup
    if linux:
        subprocess.run(docker_command(['exec', a.container, 'rm', '-f', source]), check=True, timeout=20)
        subprocess.run(docker_command(['exec', a.container, 'mv', backup, source]), check=True, timeout=20)
    else:
        pathlib.Path(source).unlink(missing_ok=True)
        os.replace(backup, source)
    link_backup = None

try:
    call('PersonalChannelsFixture/ProductionServiceGate', method='POST', body={'DisableExperimentalGuard': True})
    software = call('FollowUpB/SoftwareFixture', method='POST', body={})
    check('Owned fixture pins actual native plugin and system update tasks', software['Installed']
        and software['NativeUpdateTasksPinned'] and software['NativeUpdatesSkipped'] >= 2)
    for owner in ('a', 'b'):
        account = next(value for value in state['Users'] if value['Owner'] == owner)
        # Login establishes exactly the same per-owner device used by requests.
        login = call('Users/AuthenticateByName', None, 'POST', {'Username': account['Name'], 'Pw': ''}, device='d-races-'+owner)
        users[owner] = dict(Id=account['UserId'], Token=login['AccessToken'])
        policy = call('Users/'+account['UserId'])['Policy']; policy['EnableAllFolders'] = True
        call('Users/'+account['UserId']+'/Policy', method='POST', body=policy)
        call('YouTubePlugin/MyProfile', users[owner]['Token'], 'POST', {'ExpectedRevision': 0, 'Channels': ['UC'+'a'*22]})
        entry = next(value for value in state['Libraries'] if value['Owner'] == owner)
        source_inputs[owner] = prepare_input(owner, entry['Folder'].rstrip('/\\')+'/PrivateNativeVideo_'+owner+'_client.mp4')
        published[owner] = call('FollowUpB/Publish', method='POST', body=dict(OwnerUserId=account['UserId'],
            Source=source_inputs[owner], VideoId='DRaces'+owner.upper()+'0001'))
        check('Publisher records '+owner+' original content proof', published[owner]['ContentProofRecorded'])
        users[owner]['Hash'] = digest(read(published[owner]['VideoPath'])); positive(owner)
    journal_paths = {key: personal+'/publication-owners/'+uuid.UUID(users[key]['Id']).hex+'.json' for key in ('a','b')}
    journal_path = journal_paths['a']
    journals = [json.loads(read(path))['Journal'] for path in journal_paths.values()]
    check('Both native publications have active journal entries', all(len(j['Entries']) == 1 and j['Entries'][0]['State'] == 'Active' for j in journals))
    public()
    for action in ('Path', 'VideoParent', 'PhysicalParent', 'LibrarySource'):
        try:
            mutation(action)
            denial(action+' denies old A source to owner')
            denial(action+' denies A source to B', token=users['b']['Token'])
            positive('b'); public()
        finally:
            if mutated: mutation('Restore')
        if action == 'LibrarySource': recover_moved_library()
        positive('a'); positive('b')
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
        for action in ('Path', 'VideoParent', 'PhysicalParent', 'LibrarySource'):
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
            if action == 'LibrarySource': recover_moved_library()
            positive('a'); positive('b'); public()
    if a.extended_io:
        for action in ('Path', 'VideoParent', 'PhysicalParent', 'LibrarySource'):
            transfer_change('Later native '+action, lambda action=action: mutation(action), lambda: mutation('Restore'))
            if action == 'LibrarySource': recover_moved_library()
            positive('a'); positive('b'); public()
        for change in ('Preparing', 'MissingEntry'):
            for phase in ('BeforeRequest', 'AfterSomeBytes'):
                prior = read(journal_path)
                record = json.loads(prior)
                document = record['Journal']
                entries = document['Entries']
                current = next(e for e in entries if uuid.UUID(e['GenerationId']).hex == published['a']['Generation'])
                if change == 'Preparing':
                    current['State'] = 'Preparing'
                    current['Root'] = None
                else: document['Entries'] = [e for e in entries if e is not current]
                record['Digest'] = digest(json.dumps(document, separators=(',', ':')).encode())
                modified = json.dumps(record).encode()
                label = 'Active journal '+change+' '+phase
                saved[journal_path] = prior
                try:
                    if phase == 'BeforeRequest':
                        write(journal_path, modified)
                        denial(label+' denies A'); positive('b'); public()
                    else:
                        transfer_change(label, lambda: write(journal_path, modified), lambda: write(journal_path, prior))
                finally: write(journal_path, saved.pop(journal_path))
                positive('a'); positive('b'); public()
        try:
            hardlink_replace()
            denial('Hardlinked foreign original denies A')
            denial('Hardlinked foreign original denies B through A reference', token=users['b']['Token'])
            positive('b'); public()
        finally: restore_hardlink()
        recover_retired_file_identity()
        positive('a'); positive('b'); public()
        transfer_change('Later hardlink inode replacement', hardlink_replace, restore_hardlink, must_abort=False)
        recover_retired_file_identity()
        positive('a'); positive('b'); public()
        try:
            hardlink_replace(force_native_rescan=True)
            denial('Rescanned hardlinked foreign original denies A')
            denial('Rescanned hardlinked foreign original denies B through A reference', token=users['b']['Token'])
            positive('b'); public()
        finally: restore_hardlink()
        recover_retired_file_identity(required=True)
        positive('a'); positive('b'); public()
    for name in ('native-reference-bindings.json', 'publication-journal.required', 'original-content-attestations.json'):
        path = personal+'/'+name; saved[path] = read(path)
        try:
            write(path, b'{invalid-d-owned-document')
            if a.restart_checks:
                native_restart(name+' corrupt document survives actual native restart')
                check(name+' remains corrupt after native restart', read(path) == b'{invalid-d-owned-document')
            denial(name+' corruption denies A'); denial(name+' corruption denies B', owner='b'); public()
        finally:
            write(path, saved.pop(path))
        if a.restart_checks: native_restart(name+' exact store restore survives actual native restart')
        positive('a'); positive('b'); public()
    check('Native dependency DLLs remain byte-identical throughout the matrix', native_plugins == plugin_hashes())
    completed = True
except BaseException as error:
    failure = type(error).__name__
    raise
finally:
    restore_hardlink()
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
