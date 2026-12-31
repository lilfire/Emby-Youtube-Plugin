"""Isolated Emby HTTP checks with the existing D client setup and B publisher."""
import hashlib
import os
import json
import pathlib
import shutil
import subprocess
import tempfile
import time
import sys
import xml.etree.ElementTree as ET
import urllib.error
import urllib.parse
import urllib.request
import uuid

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parents[2]
SETUP = HERE.parent / 'D' / 'Closure'
sys.path.insert(0, str(SETUP))
from NativeVersions import LINUXSERVER_4103, version_for_image
LINUXSERVER = '--linuxserver-4103' in sys.argv
IMAGE = LINUXSERVER_4103 if LINUXSERVER else 'codex-emby-d-verified:4.10.1.0'
NAME = 'emby-e-' + uuid.uuid4().hex[:12]
WINDOWS = '--windows' in sys.argv
HOOKS = '--hooks' in sys.argv
INDEXED = '--indexed' in sys.argv
PARTIAL = '--partial' in sys.argv
DOWNLOAD = '--download' in sys.argv
BACKUP = '--backup' in sys.argv
KEY_LOSS = '--key-loss' in sys.argv
VOLUME_LOSS = '--volume-loss' in sys.argv
PHASES = '--phases' in sys.argv
REUSE = '--reuse' in sys.argv
NUMERIC_REUSE = '--numeric-reuse' in sys.argv
MEMBERS = '--members' in sys.argv or REUSE or NUMERIC_REUSE
ACCOUNT = '--account' in sys.argv
JOBS = '--jobs' in sys.argv or HOOKS or PHASES or INDEXED or PARTIAL or DOWNLOAD or VOLUME_LOSS
PORT = 18275 if WINDOWS else 18273
PRIVATE = '/config/data/youtube-personal'
VOLUME = NAME + '-private'
PLUGIN = ROOT / 'bin/Release/net6.0/Emby.YouTubePlugin.dll'
ROWS = []


def run(*args, data=None):
    if LINUXSERVER and args[:2] == ('docker', 'exec') and '/app/emby/bin/ffmpeg' not in args:
        args = (*args[:2], '-e', 'LD_LIBRARY_PATH=', *args[2:])
    result = subprocess.run(args, input=data, capture_output=True, timeout=50)
    if result.returncode:
        raise RuntimeError(f'{args[0]} {args[1]} failed ({result.returncode})')
    return result.stdout


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def check(label, passed):
    ROWS.append(dict(Check=label, Passed=bool(passed)))
    print(label, bool(passed), flush=True)
    if not passed:
        raise AssertionError(label)


def prepare(work, fixture, configure=None):
    # Use fresh copies of the setup scripts with E paths and port. Never run
    # the D scripts against another worktree's build or mutable server data.
    scripts = work / 'setup'
    scripts.mkdir()
    for name in ('FixturePaths.py', 'NativeVersions.py', 'docker_control.py',
                 'Prepare-Linux.py', 'Linux-Clients.py'):
        source = (SETUP / name).read_text(encoding='utf-8')
        source = source.replace('pathlib.Path(__file__).resolve().parents[4]', f'pathlib.Path({str(ROOT)!r})')
        source = source.replace("root/'verification/FollowUp/D/Closure/bin'", f'pathlib.Path({str(work)!r})')
        source = source.replace("startswith('codex-emby-d-')", f"startswith('{NAME}')").replace('18182', str(PORT))
        source = source.replace('codex-emby-d-private-[a-z0-9-]{3,20}', VOLUME)
        if configure:
            source = source.replace('verification/FollowUp/D/Closure/Fixture/', 'verification/FollowUp/F/Fixture/')
        if WINDOWS and name == 'Linux-Clients.py':
            source = source[:source.index('inspection =')] + "expected_version = '4.10.1.0'\nlinuxserver = False\n" + source[source.index('token = json.loads'):]
            source = source.replace("'/config/d-native-media/'", "str(fixture / 'media') + '/'")
            source = source.replace("docker('exec', a.container, 'mkdir', '-p', folder)", "pathlib.Path(folder).mkdir(parents=True)")
            source = source.replace("docker('exec', a.container, ffmpeg,", "subprocess.run(['ffmpeg',")
            source = source.replace("+'_client.mp4')", "+'_client.mp4'], check=True, timeout=30)")
        (scripts / name).write_text(source, encoding='utf-8')
    common = pathlib.Path(run('git', 'rev-parse', '--path-format=absolute', '--git-common-dir').decode().strip())
    baseline = common.parent / 'verification/WatchState/bin/emby-isolated'
    if WINDOWS:
        run('python', str(HERE.parent / 'B/Prepare-Isolated.py'), '--baseline', str(baseline),
            '--destination', str(fixture), '--port', str(PORT), '--disable-hardware-detection')
        for source in (PLUGIN, ROOT / 'verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll',
                       SETUP / 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll'):
            shutil.copyfile(source, fixture / 'data/plugins' / source.name)
    else:
        run('python', str(scripts / 'Prepare-Linux.py'), '--baseline', str(baseline),
            '--destination', str(fixture), '--image', IMAGE)
    # Disable the experimental Harmony adapter before plugin loading.
    if not LINUXSERVER:
        data = fixture / ('data/data' if WINDOWS else 'data')
        (data / 'personal-channels-fixture.json.production-service-only').write_bytes(b'production-service-only\n')
    config = fixture / ('data/plugins' if WINDOWS else 'plugins') / 'configurations/Emby.YouTubePlugin.xml'
    if not WINDOWS:
        config.parent.mkdir(exist_ok=True)
        shutil.copyfile(baseline / 'data/plugins/configurations/Emby.YouTubePlugin.xml', config)
    settings = ET.parse(config)
    enabled = settings.getroot().find('PersonalYouTubeEnabled')
    if enabled is None:
        enabled = ET.SubElement(settings.getroot(), 'PersonalYouTubeEnabled')
    enabled.text = 'false' if JOBS else 'true'
    if configure:
        configure(settings.getroot())
    settings.write(config, encoding='utf-8', xml_declaration=True)
    if JOBS or MEMBERS:
        data = fixture / ('data/data' if WINDOWS else 'data')
        (data / 'followup-d-refresh.fixture').write_bytes(b'isolated-d-refresh\n')
        if HOOKS or PHASES or MEMBERS or INDEXED or PARTIAL or DOWNLOAD or configure:
            (data / 'followup-e.fixture').write_bytes(b'isolated-e')
            extension = HERE / 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll'
            shutil.copyfile(extension, fixture / ('data/plugins' if WINDOWS else 'plugins') / extension.name)
        if MEMBERS:
            return scripts
        run('ffmpeg', '-hide_banner', '-loglevel', 'error', '-f', 'lavfi', '-i', 'testsrc2=size=320x180:rate=25:duration=8',
            '-f', 'lavfi', '-i', 'anullsrc=r=44100:cl=stereo', '-t', '8', '-c:v', 'libx264', '-threads', '2',
            '-pix_fmt', 'yuv420p', '-c:a', 'aac', '-movflags', '+faststart', str(data / 'D5Fixture01.mp4'))
        if not WINDOWS:
            wrappers = fixture / 'personal-tools'
            wrappers.mkdir()
            for tool in ('yt-dlp', 'node', 'ffmpeg', 'ffprobe'):
                loader = '' if LINUXSERVER else 'LD_LIBRARY_PATH=/lib exec /lib/ld-linux-x86-64.so.2 --library-path /lib '
                (wrappers / tool).write_bytes(('#!/bin/sh\n' + (loader or 'exec ') + '/d-tools/' + tool + ' "$@"\n').encode())
    return scripts


def probe(fixture, restart, backup, exercise=None, session=None):
    state = json.loads((fixture / 'client-state.json').read_text())
    admin = json.loads((fixture / 'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
    users, published = {}, {}

    def request(path, owner='admin', body=None, method=None):
        token = admin if owner == 'admin' else users[owner]['Token'] if owner else None
        device = body['Username'].rsplit('-', 1)[-1] if path == 'Users/AuthenticateByName' else owner
        if exercise and path == 'Users/AuthenticateByName':
            device = uuid.uuid4().hex
        headers = {'Authorization': f'MediaBrowser Client="E",Device="Isolated",DeviceId="e-{device}",Version="1"'}
        if token:
            headers['X-Emby-Token'] = token
        if body is not None:
            headers['Content-Type'] = 'application/json'
        url = f'http://127.0.0.1:{PORT}/emby/{path}'
        data = body if isinstance(body, bytes) else json.dumps(body).encode() if body is not None else None
        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        try:
            response = urllib.request.urlopen(req, timeout=25)
        except urllib.error.HTTPError as error:
            response = error
        with response:
            return response.status, response.read()

    def call(path, owner='admin', body=None):
        status, payload = request(path, owner, body)
        if status not in (200, 204):
            raise RuntimeError(f'{path.split("?")[0]} HTTP {status}')
        return json.loads(payload) if payload else None

    def read(path):
        if WINDOWS:
            return pathlib.Path(path).read_bytes()
        return run('docker', 'exec', NAME, 'cat', path)

    def write(path, data):
        if WINDOWS:
            temporary = pathlib.Path(path + '.e-tmp')
            temporary.write_bytes(data)
            temporary.replace(path)
            return
        run('docker', 'exec', '-i', NAME, 'tee', path + '.e-tmp', data=data)
        run('docker', 'exec', NAME, 'mv', path + '.e-tmp', path)

    def stream(owner, viewer):
        return request('Videos/' + published[owner]['VideoId'] + '/stream.mp4?Static=true', viewer)

    def controls(label, allowed):
        for owner in ('a', 'b'):
            access = allowed or owner == 'b'
            video = published[owner]['VideoId']
            status, body = stream(owner, owner)
            check(label + ' ' + owner + ' media', (status == 200 and body == users[owner]['Content'])
                  if access else status in (401, 403, 404) and not body.startswith(users[owner]['Content'][:16]))
            path = 'Users/' + users[owner]['Id'] + '/Items/' + video
            status, body = request(path, owner)
            check(label + ' ' + owner + ' reference', status == 200 if access else status in (401, 403, 404))
            items = call('Items?Recursive=true&IncludeItemTypes=Video&Limit=200', owner)['Items']
            ids = {str(item['Id']) for item in items}
            if (video in ids) != access or published['b' if owner == 'a' else 'a']['VideoId'] in ids:
                print('Unexpected query IDs', owner, 'own', video in ids, 'foreign',
                      published['b' if owner == 'a' else 'a']['VideoId'] in ids, flush=True)
            check(label + ' ' + owner + ' query', (video in ids) == access
                  and published['b' if owner == 'a' else 'a']['VideoId'] not in ids)
            foreign = 'b' if owner == 'a' else 'a'
            check(label + ' ' + owner + ' foreign', stream(owner, foreign)[0] in (401, 403, 404))
        check(label + ' anonymous', stream('a', None)[0] in (401, 403, 404))
        ordinary = state['Libraries'][0]
        status, body = request('Videos/' + ordinary['VideoId'] + '/stream.mp4?Static=true', 'b')
        check(label + ' ordinary', status == 200 and body == read(ordinary['Folder'] + '/PrivateNativeVideo_a_client.mp4'))

    if exercise:
        common = pathlib.Path(run('git', 'rev-parse', '--path-format=absolute', '--git-common-dir').decode().strip())
        credentials = json.loads((common.parent / 'verification/WatchState/bin/emby-isolated/test-credentials.json').read_text(encoding='utf-8-sig'))
        admin = call('Users/AuthenticateByName', None, dict(Username=credentials['Name'], Pw=credentials['Password']))['AccessToken']
    if session is not None:
        # F imposes a maximum session age. Use the same fresh administrator
        # session for readiness after restart instead of the older seed login.
        session['admin'] = admin
    check('Verified production dispatcher', call('YouTubePlugin/PersonalServerStatus').get('DispatchVerified') is True)
    software = call('FollowUpB/SoftwareFixture', body={})
    check('Native update tasks pinned', software['Installed'] and software['NativeUpdateTasksPinned'])
    if LINUXSERVER:
        status = call('YouTubePlugin/PersonalServerStatus')
        for gate in ('Creation', 'References', 'Lists', 'Sync', 'Events', 'Sessions', 'GlobalOutput', 'Live'):
            check(gate + ' installed', status[gate]['Installed'])
        check('Native source barrier', status['Lists']['SourceBarrierInstalled'])
        check('DLNA boundary', status['GlobalOutput']['DlnaInstalled'])
        contracts = call('FollowUpD/NativeContractAudit')
        check('Exact LinuxServer assembly pins', contracts['AssemblyPinsMatched'])
        check('All runtime method signatures and hashes', contracts['AllAliasesMatched']
              and contracts['ExpectedMethods'] == contracts['FoundMethods'] == 215)
    for account in state['Users']:
        owner = account['Owner']
        login = call('Users/AuthenticateByName', None, dict(Username=account['Name'], Pw=''))
        users[owner] = dict(Id=account['UserId'], Token=login['AccessToken'])
    if exercise:
        return exercise(fixture, users, call, request, read, restart, backup)
    if JOBS:
        return exercise_jobs(fixture, users, call, request, read, restart)
    check('Worker active', call('YouTubePlugin/PersonalServerStatus')['WorkerRunning'])
    for account in state['Users']:
        owner = account['Owner']
        profile = dict(ExpectedRevision=0, Channels=['UC' + 'a'*22])
        if BACKUP or KEY_LOSS and owner == 'a':
            profile['ApiKey'] = 'isolated-e-synthetic-' + owner
        call('YouTubePlugin/MyProfile', owner, profile)
        source = next(lib['Folder'] for lib in state['Libraries'] if lib['Owner'] == owner)
        published[owner] = call('FollowUpB/Publish', body=dict(OwnerUserId=account['UserId'],
            Source=source + '/PrivateNativeVideo_' + owner + '_client.mp4', VideoId='ERaces' + owner.upper() + '0001'))
        users[owner]['Content'] = read(published[owner]['VideoPath'])
        check('Published ' + owner, published[owner]['ContentProofRecorded'])
    controls('baseline', True)
    if LINUXSERVER:
        sys.path.insert(0, str(HERE.parent / 'J'))
        from Access4103 import check_access
        check_access(PORT, state, users, published, request, call, check)
    if KEY_LOSS:
        private = str(fixture / 'data/data/youtube-personal') if WINDOWS else PRIVATE
        key = private + '/encryption.key'
        saved = read(key)
        try:
            for label, replacement in (('Wrong key', os.urandom(len(saved))), ('Truncated key', b'')):
                write(key, replacement)
                restart()
                controls(label, True)
                check(label + ' worker', call('YouTubePlugin/PersonalServerStatus')['WorkerRunning'])
                check(label + ' B job', call('YouTubePlugin/MyJob', 'b')['State'] != 'Disabled')
                check(label + ' no key regeneration', read(key) == replacement)
        finally:
            write(key, saved)
        restart()
        controls('Restored key', True)
        check('Worker after key restoration', call('YouTubePlugin/PersonalServerStatus')['WorkerRunning'])
        return
    if ACCOUNT:
        source = published['a']['VideoId']
        policy = call('Users/' + users['a']['Id'])['Policy']
        policy['EnableAllFolders'] = policy['EnableContentDownloading'] = True
        call('Users/' + users['a']['Id'] + '/Policy', body=policy)
        derived = 'Videos/' + source + '/master.m3u8?VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts'
        status, playlist = request(derived, 'a')
        print('HLS status', status, flush=True)
        check('Owner receives derived HLS', status == 200 and playlist.startswith(b'#EXTM3U'))
        variant = next(line for line in playlist.decode().splitlines() if line and not line.startswith('#'))
        path = urllib.parse.urljoin('/emby/' + derived, variant)
        check('Issued variant reference', path.startswith('/emby/') and 'PersonalHlsReference=' in path)
        variant = path[len('/emby/'):]
        check('Owner receives variant', request(variant, 'a')[0] == 200)
        check('Foreign derived denied', request(derived, 'b')[0] in (401, 403, 404))
        check('Delete synthetic owner', request('Users/' + users['a']['Id'], method='DELETE')[0] in (200, 204))
        def account_controls(label):
            check(label + ' deleted owner denied', stream('a', 'a')[0] in (401, 403, 404))
            check(label + ' deleted owner HLS denied', request(derived, 'a')[0] in (401, 403, 404))
            check(label + ' old variant denied', all(request(variant, owner)[0] in (401, 403, 404) for owner in ('a', 'b')))
            check(label + ' foreign denied', stream('a', 'b')[0] in (401, 403, 404) and request(derived, 'b')[0] in (401, 403, 404))
            check(label + ' B retained', stream('b', 'b') == (200, users['b']['Content']))
        account_controls('After deletion')
        restart()
        account_controls('After restart')
        return
    if MEMBERS:
        event = call('FollowUpE/MemberEvents', body={'ItemId': int(published['a']['VideoId'])})
        check('Native transient member removed', event['Removed'])
        check('Tombstones before a new inventory', event['NumberDenied'] and event['GuidDenied'])
        for alias in (event['Number'], event['Guid']):
            for owner in ('a', 'b'):
                check('Transient alias denied ' + owner, request('Users/' + users[owner]['Id'] + '/Items/' + alias, owner)[0] in (401, 403, 404))
        if REUSE:
            recreated = call('FollowUpE/MemberEvents', body={'ItemId': int(published['a']['VideoId']), 'Keep': True})
            reused = [key for key in ('Number', 'Guid') if event[key] == recreated[key]]
            check('Native identity reused: ' + ', '.join(reused), bool(reused))
            for owner in ('a', 'b'):
                for alias in (event['Number'], event['Guid'], recreated['Number'], recreated['Guid']):
                    check('Recreated member denied ' + owner, request('Users/' + users[owner]['Id'] + '/Items/' + alias, owner)[0] in (401, 403, 404))
                ids = {str(item['Id']) for item in call('Items?Recursive=true&IncludeItemTypes=Video&Limit=200', owner)['Items']}
                check('No unbound item in list ' + owner, recreated['Number'] not in ids)
        if NUMERIC_REUSE:
            import sqlite3
            from contextlib import closing
            def reuse_id():
                # Reset only the disposable server's allocation counter for
                # the just-deleted child. Never edit any existing item row.
                db_path = fixture / ('data/data/library.db' if WINDOWS else 'data/library.db')
                assert db_path.resolve().is_relative_to(HERE / 'bin') and fixture.name == 'server'
                number = int(event['Number'])
                with closing(sqlite3.connect(db_path)) as db, db:
                    maximum = db.execute('SELECT max(Id) FROM MediaItems').fetchone()[0]
                    sequence = db.execute("SELECT seq FROM sqlite_sequence WHERE name='MediaItems'").fetchone()[0]
                    check('Deleted child was last allocation', maximum < number and sequence == number)
                    db.execute("UPDATE sqlite_sequence SET seq=? WHERE name='MediaItems'", (number - 1,))
            restart(offline=reuse_id)
            recreated = call('FollowUpE/MemberEvents', body={
                'ItemId': int(published['a']['VideoId']), 'Keep': True, 'DifferentPath': True})
            check('Emby reused number with a new GUID', event['Number'] == recreated['Number'] and event['Guid'] != recreated['Guid'])
            for owner in ('a', 'b'):
                for alias in (event['Number'], event['Guid'], recreated['Guid']):
                    check('Reused number denied ' + owner, request('Users/' + users[owner]['Id'] + '/Items/' + alias, owner)[0] in (401, 403, 404))
                ids = {str(item['Id']) for item in call('Items?Recursive=true&IncludeItemTypes=Video&Limit=200', owner)['Items']}
                check('No reused number in list ' + owner, event['Number'] not in ids)
        controls('after growth', True)
        restart()
        controls('after growth restart', True)
        return
    if BACKUP:
        # Both accounts, their policies, the DB, the publication documents,
        # encryption key and original files belong to this disposable server.
        policies = {owner: call('Users/' + users[owner]['Id'])['Policy'] for owner in users}
        backup(False)
        controls('backup restart', True)
        revision = call('YouTubePlugin/MyProfile', 'a')['Revision']
        call('YouTubePlugin/MyProfile/Delete', 'a', dict(ExpectedRevision=revision))
        controls('revoked before restore', False)
        backup(True)
        controls('older backup', False)
        check('Native accounts and policies restored', all(call('Users/' + users[o]['Id'])['Policy'] == policies[o] for o in users))
        check('Restored worker and B encrypted profile', call('YouTubePlugin/PersonalServerStatus')['WorkerRunning']
              and call('YouTubePlugin/MyProfile', 'b')['HasApiKey'])
        restored = call('YouTubePlugin/MyProfile', 'a')
        check('Restored A requires new approval', restored['State'] == 'Deleted' and not restored['HasApiKey'])
        restart()
        controls('older backup after restart', False)
        return
    for action in ('VideoParent', 'PhysicalParent'):
        def mutate(operation):
            return call('FollowUpD/NativeSourceMutation', body=dict(Action=operation,
                ItemId=int(published['a']['VideoId']), ForeignItemId=int(published['b']['VideoId']),
                RootId=int(published['a']['RootId'])))
        check(action + ' native mutation', mutate(action)['Mutated'])
        try:
            controls(action, False)
        finally:
            mutate('Restore')
        controls(action + ' restored', True)
    private = str(fixture / 'data/data/youtube-personal') if WINDOWS else PRIVATE
    journal = private + '/publication-owners/' + uuid.UUID(users['a']['Id']).hex + '.json'
    original = read(journal)
    for fault in ('missing', 'revision', 'corrupt'):
        envelope = json.loads(original)
        document = envelope['Journal']
        entry = next(e for e in document['Entries'] if e['OwnerUserId'].replace('-', '') == users['a']['Id'].replace('-', ''))
        if fault == 'missing':
            document['Entries'].remove(entry)
        else:
            entry['CreationRevision'] += 1
        try:
            envelope['Digest'] = hashlib.sha256(json.dumps(document, separators=(',', ':')).encode()).hexdigest().upper()
            write(journal, b'{' if fault == 'corrupt' else json.dumps(envelope).encode())
            controls(fault, False)
        finally:
            write(journal, original)
        controls(fault + ' restored', True)
    restart()
    controls('restart', True)
    profile = private + '/' + uuid.UUID(users['a']['Id']).hex + '.json'
    saved = read(profile)
    try:
        write(profile, b'{')
        restart()
        controls('bad profile', False)
        running = call('YouTubePlugin/PersonalServerStatus')['WorkerRunning']
        check('Worker after damaged profile', running)
        check('B worker status after damaged profile', call('YouTubePlugin/MyJob', 'b')['State'] != 'Disabled')
    finally:
        write(profile, saved)
    restart()
    controls('profile restored', True)
    check('Worker after restoring profile', call('YouTubePlugin/PersonalServerStatus')['WorkerRunning'])
    revision = call('YouTubePlugin/MyProfile', 'a')['Revision']
    call('YouTubePlugin/MyProfile/Delete', 'a', dict(ExpectedRevision=revision))
    controls('revoked', False)
    restart()
    controls('revoked after restart', False)


def exercise_jobs(fixture, users, call, request, read, restart, exercise=None):
    common = pathlib.Path(run('git', 'rev-parse', '--path-format=absolute', '--git-common-dir').decode().strip()).parent
    runtime = 'FollowUpD/RefreshRuntime'
    private = str(fixture / 'data/data/youtube-personal') if WINDOWS else PRIVATE
    def entries():
        path = private + '/publication-owners/' + uuid.UUID(users['a']['Id']).hex + '.json'
        if WINDOWS and not pathlib.Path(path).exists():
            return []
        if not WINDOWS and not run('docker', 'exec', NAME, 'sh', '-c', 'if test -f "$1"; then echo present; fi', 'check', path):
            return []
        return json.loads(read(path))['Journal']['Entries']

    def start_worker():
        call(runtime, body=dict(Action='Start',
            Downloader=str(common / 'verification/PersonalChannels/bin/media-tools/yt-dlp.exe') if WINDOWS else '/config/personal-tools/yt-dlp',
            Ffmpeg=str(fixture / 'server/system/ffmpeg.exe') if WINDOWS else '/config/personal-tools/ffmpeg',
            Node='C:/Program Files/nodejs/node.exe' if WINDOWS else '/config/personal-tools/node'))
        check('Production worker running', call('YouTubePlugin/PersonalServerStatus')['WorkerRunning'])

    def save(owner, channel):
        revision = call('YouTubePlugin/MyProfile', owner)['Revision']
        call('YouTubePlugin/MyProfile', owner, dict(ExpectedRevision=revision, Channels=['UC' + channel*22],
             ApiKey='isolated-e-synthetic-' + owner))

    def ready(owner):
        deadline = time.monotonic() + 100
        while time.monotonic() < deadline:
            job = call('YouTubePlugin/MyJob', owner)
            if job['State'] == 'Ready':
                items = call('Users/' + users[owner]['Id'] + '/Items?ParentId=' + str(job['LibraryId'])
                             + '&Recursive=true&IncludeItemTypes=Video', owner)['Items']
                check(owner + ' native video count', len(items) == 1)
                return str(items[0]['Id'])
            if job['State'] in ('Failed', 'Cancelled'):
                for failure in call(runtime)['Failures']:
                    print('Job failure', failure['Type'], failure['Operation'], failure.get('Frames', [])[:4], flush=True)
                if WINDOWS:
                    for logfile in (fixture / 'data/logs').glob('*.txt'):
                        for line in logfile.read_text(errors='replace').splitlines():
                            if 'Personal refresh failed at' in line:
                                print(line.split('Personal refresh failed at', 1)[1][:200], flush=True)
                    current = pathlib.Path(private)
                    plugin_log = current.parent / 'youtube-plugin.log'
                    if plugin_log.exists():
                        for line in plugin_log.read_text(errors='replace').splitlines():
                            if 'Personal refresh failed at' in line:
                                print(line.split('Personal refresh failed at', 1)[1][:200], flush=True)
                    print('Volume markers', (current / 'media-volume.id').exists(),
                          (current / 'media/.media-volume.id').exists(), flush=True)
                raise RuntimeError('Job ' + job['State'] + ' ' + str(job.get('ErrorCode')))
            time.sleep(.25)
        raise RuntimeError('Job deadline')

    def media(item, owner):
        return request('Videos/' + item + '/stream.mp4?Static=true', owner)

    if exercise:
        return exercise(private, start_worker, save, ready, media, entries)
    if PARTIAL:
        check('Incomplete installation', call('FollowUpE/PublicationControl', body={'Control': 'writer', 'BeforeWorker': True})['Detected'])
        start_worker()
        save('a', 'a')
        deadline = time.monotonic() + 40
        while time.monotonic() < deadline:
            job = call('YouTubePlugin/MyJob', 'a')
            if job['State'] in ('Failed', 'Ready'):
                break
            time.sleep(.15)
        check('No publication with incomplete controls', job['State'] == 'Failed' and not entries())
        restart()
        start_worker()
        check('Publication after full installation', media(ready('a'), 'a')[0] == 200)
        call(runtime, body=dict(Action='Stop'))
        return
    start_worker()
    save('b', 'b')
    b = ready('b')
    status, original = media(b, 'b')
    check('B media before interruption', status == 200 and len(original) > 1024)
    if VOLUME_LOSS:
        save('a', 'a')
        a = ready('a')
        check('A before volume loss', media(a, 'a') == (200, original))
        revisions = {owner: call('YouTubePlugin/MyProfile', owner)['Revision'] for owner in users}
        def switch_volume(restore):
            source, target = ('offline-media', 'media') if restore else ('media', 'offline-media')
            if WINDOWS:
                (pathlib.Path(private) / source).rename(pathlib.Path(private) / target)
            else:
                run('docker', 'run', '--rm', '--network', 'none', '--mount', f'type=volume,source={VOLUME},target=/private',
                    '--entrypoint', '/bin/mv', IMAGE, '/private/' + source, '/private/' + target)
        restart(offline=lambda: switch_volume(False))
        start_worker()
        for owner, video in (('a', a), ('b', b)):
            deadline = time.monotonic() + 25
            while time.monotonic() < deadline:
                job = call('YouTubePlugin/MyJob', owner)
                if job['State'] == 'Failed':
                    break
                time.sleep(.15)
            check(owner + ' storage unavailable', job['State'] == 'Failed' and job['ErrorCode'] == 'StorageUnavailable')
            check(owner + ' unavailable media denied', media(video, owner)[0] in (401, 403, 404))
            check(owner + ' revision retained', call('YouTubePlugin/MyProfile', owner)['Revision'] == revisions[owner])
        restart(offline=lambda: switch_volume(True))
        start_worker()
        for owner, video in (('a', a), ('b', b)):
            check(owner + ' returned volume', ready(owner) == video and media(video, owner) == (200, original))
        call(runtime, body=dict(Action='Stop'))
        return
    if DOWNLOAD:
        call('FollowUpE/JobTiming', body=dict(Phase='Download', OwnerUserId=users['a']['Id']))
        save('a', 'a')
        stage = private + '/buffer/' + uuid.UUID(users['a']['Id']).hex
        deadline = time.monotonic() + 45
        while time.monotonic() < deadline:
            if WINDOWS:
                files = list(pathlib.Path(stage).rglob('*.part'))
                size = max((file.stat().st_size for file in files), default=0)
            else:
                paths = run('docker', 'exec', NAME, 'sh', '-c',
                            'if test -d "$1"; then find "$1" -name "*.part" -exec wc -c {} +; fi', 'check', stage)
                size = max((int(line.split()[0]) for line in paths.splitlines()), default=0)
            if 0 < size < len(original):
                break
            if call('YouTubePlugin/MyJob', 'a')['State'] in ('Ready', 'Failed'):
                raise RuntimeError('Download finished before the partial file could be inspected')
            time.sleep(.05)
        else:
            raise RuntimeError('No partial download observed')
        check('Actual partial file before forced termination', call('YouTubePlugin/MyJob', 'a')['State'] == 'Buffering')
        restart(kill=True)
        start_worker()
        a = ready('a')
        check('Interrupted download recovered', media(a, 'a') == (200, original) and media(a, 'b')[0] in (401, 403, 404))
        check('B retained access during download recovery', media(b, 'b') == (200, original))
        call(runtime, body=dict(Action='Stop'))
        return
    if PHASES:
        timing = 'FollowUpE/JobTiming'
        phases = ('Fetching', 'Queued', 'Buffering', 'Flush', 'Ready', 'Cleaning')
        for phase in phases:
            if '--flush-only' in sys.argv and phase != 'Flush':
                continue
            check(phase + ' timing armed', call(timing, body=dict(Phase=phase, OwnerUserId=users['a']['Id']))['Armed'])
            if phase == 'Cleaning':
                revision = call('YouTubePlugin/MyProfile', 'a')['Revision']
                call('YouTubePlugin/MyProfile/Delete', 'a', dict(ExpectedRevision=revision))
            else:
                save('a', 'a')
            deadline = time.monotonic() + 90
            while time.monotonic() < deadline:
                if call(timing)['Reached']:
                    break
                time.sleep(.1)
            else:
                raise RuntimeError(phase + ' timing deadline')
            status = call('YouTubePlugin/MyJob', 'a')['State']
            check(phase + ' persisted job', status == ('Publishing' if phase in ('Ready', 'Flush') else phase))
            if phase == 'Flush':
                entry = entries()[-1]
                check('Flush before activation commit', entry['State'] == 'Preparing' and bool(entry['ReservedRootId']))
            else:
                profile = call('YouTubePlugin/MyProfile', 'a')
                entry = next((e for e in entries() if uuid.UUID(e['GenerationId']) == uuid.UUID(profile['GenerationId'])), None)
            if phase == 'Ready':
                check('Active before Ready', entry['State'] == 'Active')
            elif phase == 'Cleaning':
                check('Revoked before media deletion', media(a, 'a')[0] in (401, 403, 404))
            elif phase != 'Flush':
                check(phase + ' before Begin', entry is None)
            restart(kill=True)
            start_worker()
            if phase == 'Cleaning':
                deadline = time.monotonic() + 60
                while time.monotonic() < deadline:
                    if call('YouTubePlugin/MyJob', 'a')['State'] == 'Deleted':
                        break
                    time.sleep(.2)
                else:
                    raise RuntimeError('Cleanup recovery deadline')
                check('Cleanup retry retained denial', media(a, 'a')[0] in (401, 403, 404))
                path = private + '/media/' + '/'.join(uuid.UUID(entry[key]).hex for key in ('OwnerUserId','CollectionId','GenerationId'))
                if WINDOWS:
                    gone = not pathlib.Path(path).exists()
                else:
                    gone = not run('docker', 'exec', NAME, 'sh', '-c', 'if test -d "$1"; then echo present; fi', 'check', path)
                check('Cleanup removed retired media', gone)
            else:
                a = ready('a')
                check(phase + ' recovery', media(a, 'a') == (200, original) and media(a, 'b')[0] in (401, 403, 404))
                if phase == 'Ready':
                    check('Resumed active native root', str(call('YouTubePlugin/MyJob', 'a')['LibraryId']) == str(entry['Root']['InternalId']))
            check(phase + ' B retained access', ready('b') == b and media(b, 'b') == (200, original))
        call(runtime, body=dict(Action='Stop'))
        return
    for fault in ('writer',) if INDEXED else ('creation', 'references', 'lists', 'writer') if HOOKS else ('kill',):
        if INDEXED:
            call('FollowUpE/JobTiming', body=dict(Phase='Indexed', OwnerUserId=users['a']['Id']))
        else:
            call(runtime, body=dict(Action='Arm', OwnerUserId=users['a']['Id']))
        save('a', 'a')
        deadline = time.monotonic() + 100
        while time.monotonic() < deadline:
            boundary = call(runtime)
            if call('FollowUpE/JobTiming')['Reached'] if INDEXED else boundary['Active'] and boundary['Reached']:
                break
            if call('YouTubePlugin/MyJob', 'a')['State'] == 'Failed':
                raise RuntimeError('Job failed before publisher')
            time.sleep(.15)
        else:
            raise RuntimeError('Publisher deadline')
        root = boundary['Publications'][-1]
        def publication():
            return next(e for e in entries()
                        if uuid.UUID(e['GenerationId']) == uuid.UUID(root['Generation']))
        check(fault + ' before activation', publication()['State'] == 'Preparing' and root['Buffers'][0]['Bytes'] > 0
              and call('YouTubePlugin/MyJob', 'a')['State'] == 'Publishing')
        check('Preparing root denied to both owners', all(request('Users/' + users[o]['Id'] + '/Items/' + str(root['RootId']), o)[0]
              in (401, 403, 404) for o in ('a', 'b')))
        if HOOKS or INDEXED:
            check(fault + ' loss detected', call('FollowUpE/PublicationControl', body={'Control': fault})['Detected'])
            if not INDEXED:
                call(runtime, body=dict(Action='Release'))
            deadline = time.monotonic() + 20
            while time.monotonic() < deadline:
                status = call('YouTubePlugin/MyJob', 'a')['State']
                if status in ('Failed', 'Ready'):
                    break
                time.sleep(.15)
            check(fault + ' publication blocked', status == 'Failed' and publication()['State'] == 'Preparing')
        restart(kill=True)
        start_worker()
        a = ready('a')
        check('New generation after interruption', uuid.UUID(call('YouTubePlugin/MyProfile', 'a')['GenerationId']) != uuid.UUID(root['Generation']))
        check('Retired root remains denied', request('Users/' + users['a']['Id'] + '/Items/' + str(root['RootId']), 'a')[0] in (401, 403, 404))
        check('B survived interruption', ready('b') == b and media(b, 'b') == (200, original))
        check('A after interruption', media(a, 'a') == (200, original) and media(a, 'b')[0] in (401, 403, 404)
              and media(b, 'a')[0] in (401, 403, 404))
    call(runtime, body=dict(Action='Stop'))


def main(configure=None, exercise=None, local_fixture_storage=False, private_config=False):
    if private_config and (WINDOWS or local_fixture_storage or configure):
        raise ValueError("Private configuration requires a standalone Linux fixture")
    output = HERE / 'bin' / (NAME + '.json')
    output.parent.mkdir(exist_ok=True)
    expected = digest(PLUGIN)
    if WINDOWS and LINUXSERVER:
        raise ValueError('LinuxServer image requires Linux')
    result = dict(EmbyVersion=version_for_image(IMAGE), Platform='Windows' if WINDOWS else 'Linux', PluginSHA256=expected,
                  Container=NAME, Port=PORT, Observations=ROWS)
    if LINUXSERVER:
        result['Image'] = IMAGE
    base = HERE / 'Closure/bin' if JOBS and WINDOWS else output.parent
    base.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=base, prefix='native-') as directory:
        work = pathlib.Path(directory).resolve()
        if configure:
            run('powershell', '-NoProfile', '-File', str(HERE / 'Protect-Backup.ps1'), str(work))
        fixture = work / 'server'
        scripts = prepare(work, fixture, configure)
        installed = fixture / ('data/plugins' if WINDOWS else 'plugins') / PLUGIN.name
        result['FixtureSHA256'] = digest(installed.with_name('FollowUpBFixture.dll'))
        check('Installed plugin', digest(installed) == expected)
        created = False
        volume = False
        local_volumes = []
        process = None
        def start():
            nonlocal process
            if WINDOWS:
                executable = fixture / 'server/system/EmbyServer.exe'
                process = subprocess.Popen([str(executable), '-programdata', str(fixture / 'data'),
                    '-noautorunwebapp', '-nosplash', '-service'], cwd=executable.parent,
                    env=dict(os.environ, DOTNET_GCHeapHardLimit='0x18000000', EMBY_YOUTUBE_HISTORY_ROOT=str(work / 'history')),
                    creationflags=subprocess.CREATE_NO_WINDOW,
                    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            else:
                run('docker', 'start', NAME)

        def stop():
            if WINDOWS:
                if process and process.poll() is None:
                    process.terminate()
                    process.wait(timeout=25)
            else:
                run('docker', 'stop', '--time', '8', NAME)

        session = {}

        def restart(kill=False, offline=None):
            if kill and not WINDOWS:
                run('docker', 'kill', NAME)
            else:
                stop()
            if offline:
                offline()
            check('Plugin before restart', digest(installed) == expected)
            start()
            token = session['admin']
            deadline = time.monotonic() + 75
            while time.monotonic() < deadline:
                try:
                    gate = 'FollowUpB/Global' if LINUXSERVER else 'PersonalChannelsFixture/ProductionServiceGate'
                    req = urllib.request.Request(f'http://127.0.0.1:{PORT}/emby/{gate}',
                                                 headers={'X-Emby-Token': token})
                    with urllib.request.urlopen(req, timeout=5) as response:
                        if json.load(response)['Installed']:
                            # Outbound hooks can report ready before the final
                            # production dispatcher has verified all callbacks.
                            req = urllib.request.Request(f'http://127.0.0.1:{PORT}/emby/YouTubePlugin/PersonalServerStatus',
                                                         headers={'X-Emby-Token': token})
                            with urllib.request.urlopen(req, timeout=5) as status:
                                if json.load(status).get('DispatchVerified') is True:
                                    return
                except (OSError, ValueError):
                    pass
                time.sleep(.25)
            raise RuntimeError('Restart did not restore production guard')

        def backup(restore):
            def copy():
                stored = work / 'backup'
                if restore:
                    fixture.rename(work / 'revoked')
                    shutil.copytree(stored, fixture, ignore=shutil.ignore_patterns('.writer.lock'))
                else:
                    shutil.copytree(fixture, stored, ignore=shutil.ignore_patterns('.writer.lock'))
                if configure and WINDOWS:
                    target = fixture if restore else stored
                    if restore:
                        (target / 'data/data/youtube-personal/restore-media.request').touch()
                    run('powershell', '-NoProfile', '-File', str(HERE / 'Protect-Backup.ps1'), str(target / 'data/data/youtube-personal'))
                if not WINDOWS:
                    # The Linux private store is on its own Docker volume.
                    mount = f'type=volume,source={VOLUME},target=/private'
                    archive = work / 'private.tar'
                    command = ['docker', 'run', '--rm', '-i', '--network', 'none', '--mount', mount]
                    if configure:
                        command.extend(['--user', '1001:1001', '--mount', f'type=volume,source={NAME}-backup,target=/backup'])
                    command.extend(['--entrypoint', '/bin/sh', IMAGE, '-c'])
                    if configure:
                        if restore:
                            run(*command, 'umask 077 && cd /private && tar -xf /backup/private.tar && touch restore-media.request')
                        else:
                            run(*command, 'umask 077 && chmod 700 /backup && cd /private && tar --exclude=.writer.lock -cf /backup/private.tar .')
                            check('Private backup permissions', run(*command, 'stat -c %a /backup /backup/private.tar').split() == [b'700', b'600'])
                            run('docker', 'run', '--rm', '--user', '2000:2000', '--network', 'none', '--mount',
                                f'type=volume,source={NAME}-backup,target=/backup,readonly', '--entrypoint', '/bin/sh',
                                IMAGE, '-c', 'test ! -x /backup && test ! -r /backup/private.tar')
                            check('Backup inaccessible to other OS user', True)
                        return
                    if restore:
                        run(*command, 'umask 077 && cd /private && tar -xf -', data=archive.read_bytes())
                    else:
                        archive.write_bytes(run(*command, 'cd /private && tar --exclude=.writer.lock -cf - .'))
            restart(offline=copy)

        try:
            if not WINDOWS:
                run('docker', 'volume', 'create', VOLUME)
                volume = True
                history = f'type=bind,source={work / "history"},target=/history'
                if configure:
                    history = f'type=volume,source={NAME}-history,target=/history'
                    run('docker', 'volume', 'create', NAME + '-history')
                    run('docker', 'volume', 'create', NAME + '-backup')
                mounts = ['--mount', f'type=bind,source={fixture},target=/config',
                          '--mount', f'type=volume,source={VOLUME},target={PRIVATE}',
                          '--mount', history]
                (work / 'history').mkdir()
                if private_config:
                    # Bind mounts on desktop hosts may ignore POSIX permissions.
                    # Seed dedicated volumes before dropping to the server UID.
                    for name in (NAME + '-config', NAME + '-history'):
                        run('docker', 'volume', 'create', name)
                        local_volumes.append(name)
                    seed = mounts[1].replace('target=/config', 'target=/seed,readonly')
                    mounts[1] = f'type=volume,source={NAME}-config,target=/config'
                    mounts[5] = f'type=volume,source={NAME}-history,target=/history'
                    run('docker', 'run', '--rm', '--network', 'none', '--mount', seed, *mounts,
                        '--entrypoint', '/bin/sh', IMAGE, '-ec',
                        'cp -R /seed/. /config/; chmod 700 /config /history /config/data/youtube-personal; '
                        'chmod 755 /config/personal-tools/*; chown -R 1001:1001 /config /history')
                    mounts.extend(['--user', '1001:1001', '-e', 'HOME=/tmp'])
                if local_fixture_storage:
                    # Give this run a Linux-native index and media filesystem.
                    # The seed directory and artifact remain read-only inputs.
                    data_volume, media_volume = NAME + '-data', NAME + '-media'
                    for name in (data_volume, media_volume):
                        run('docker', 'volume', 'create', name)
                        local_volumes.append(name)
                    run('docker', 'run', '--rm', '--network', 'none',
                        '--mount', f'type=bind,source={fixture / "data"},target=/seed,readonly',
                        '--mount', f'type=volume,source={data_volume},target=/native-data',
                        '--entrypoint', '/bin/cp', IMAGE, '-a', '/seed/.', '/native-data')
                    mounts += ['--mount', f'type=volume,source={data_volume},target=/config/data',
                               '--mount', f'type=volume,source={media_volume},target=/config/d-native-media']
                if JOBS:
                    common = pathlib.Path(run('git', 'rev-parse', '--path-format=absolute', '--git-common-dir').decode().strip()).parent
                    tools = common / 'verification/FollowUp/J/bin/tools'
                    mounts += ['--mount', f'type=bind,source={tools},target=/d-tools,readonly']
                if configure:
                    run('docker', 'run', '--rm', '--network', 'none', '--mount', mounts[3], '--mount', mounts[5],
                        '--mount', f'type=volume,source={NAME}-backup,target=/backup',
                        '--entrypoint', '/bin/chown', IMAGE, '1001:1001', PRIVATE, '/history', '/backup')
                    mounts.extend(['--user', '1001:1001', '-e', 'HOME=/tmp'])
                prefix = '/app/emby' if LINUXSERVER else ''
                if LINUXSERVER:
                    mounts += ['--workdir', prefix, '-e', 'LD_LIBRARY_PATH=/app/emby/lib:/app/emby/extra/lib']
                run('docker', 'create', '--name', NAME, '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges',
                    '--cpus', '2', '--memory', '2048m', '-e', 'DOTNET_GCHeapHardLimit=0x18000000',
                    '-e', 'EMBY_YOUTUBE_HISTORY_ROOT=/history',
                    '-e', 'DOTNET_GCConserveMemory=9', '-p', f'127.0.0.1:{PORT}:18180', *mounts,
                    '--entrypoint', prefix + '/system/EmbyServer', IMAGE, '-programdata', '/config', '-ffdetect', prefix + '/bin/ffdetect',
                    '-ffmpeg', prefix + '/bin/ffmpeg', '-ffprobe', prefix + '/bin/ffprobe', '-noautorunwebapp', '-nosplash', '-service')
                created = True
            start()
            if JOBS and not WINDOWS and not configure and not private_config:
                run('docker', 'exec', NAME, 'chmod', '755', *('/config/personal-tools/' + tool for tool in ('yt-dlp','node','ffmpeg','ffprobe')))
            def check_volume_dll():
                content = run('docker', 'exec', NAME, 'cat', '/config/plugins/' + PLUGIN.name)
                check('Server volume plugin unchanged', hashlib.sha256(content).hexdigest().upper() == expected)
            if private_config:
                check_volume_dll()
            setup_args = ['python', str(scripts / 'Linux-Clients.py'), '--fixture', str(fixture), '--container', NAME]
            if not WINDOWS:
                setup_args += ['--private-volume', VOLUME]
            if private_config:
                setup_args += ['--config-volume', NAME + '-config']
            setup = subprocess.run(setup_args, capture_output=True, timeout=180)
            if setup.returncode:
                raise RuntimeError('Client setup: ' + str(setup.stderr.decode(errors='replace').splitlines()[-3:])[:350])
            probe(fixture, restart, backup, exercise, session)
            if private_config:
                check_volume_dll()
            result['Completed'] = True
        finally:
            if created:
                run('docker', 'rm', '-f', NAME)
            if volume:
                run('docker', 'volume', 'rm', VOLUME)
                if configure:
                    run('docker', 'volume', 'rm', NAME + '-history')
                    run('docker', 'volume', 'rm', NAME + '-backup')
                result['VolumeGone'] = not run('docker', 'volume', 'ls', '--filter', 'name=' + VOLUME, '-q')
            for name in local_volumes:
                run('docker', 'volume', 'rm', name)
            if local_volumes:
                result['FixtureVolumesGone'] = all(not run('docker', 'volume', 'ls', '--filter', 'name='+name, '-q')
                                                   for name in local_volumes)
            if process:
                stop()
            result['ContainerGone'] = process.poll() is not None if WINDOWS else not run('docker', 'ps', '-a', '--filter', 'name=' + NAME, '-q')
            result['PluginUnchanged'] = digest(installed) == digest(PLUGIN) == expected
            output.write_text(json.dumps(result, indent=2))
    result['FixtureGone'] = not work.exists()
    output.write_text(json.dumps(result, indent=2))
    assert result['ContainerGone'] and result['FixtureGone'] and result['PluginUnchanged']


if __name__ == '__main__':
    main()
