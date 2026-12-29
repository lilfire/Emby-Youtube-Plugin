"""Native Linux client libraries/users; no replacement transport or access logic."""
import argparse, hashlib, io, json, pathlib, subprocess, tarfile, time, urllib.error, urllib.request
from docker_control import command as docker_command, host_path
from NativeVersions import LINUXSERVER_4103, version_for_image

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser(); p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--container', required=True); p.add_argument('--stop', action='store_true')
p.add_argument('--private-volume')
p.add_argument('--config-volume')
p.add_argument('--provider-media', action='store_true')
a = p.parse_args(); fixture = a.fixture.resolve(strict=True)
external=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve()
from FixturePaths import owned
assert (fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin')
    or owned(fixture,'d-closure-linux-derived-20261027-')) and a.container.startswith('codex-emby-d-')
inspection = json.loads(subprocess.check_output(docker_command(['inspect', a.container]), text=True,timeout=20))[0]
expected_version = version_for_image(inspection['Config']['Image'])
linuxserver = inspection['Config']['Image'] == LINUXSERVER_4103
ffmpeg = '/app/emby/bin/ffmpeg' if linuxserver else '/bin/ffmpeg'
preparation = json.loads((fixture/'preparation.json').read_text())
assert preparation['Image'] == inspection['Config']['Image']
assert inspection['HostConfig']['PortBindings']['18180/tcp'] == [{'HostIp':'127.0.0.1', 'HostPort':'18182'}]
if a.config_volume:
    assert a.config_volume == a.container + '-config'
    assert any(m['Destination'] == '/config' and m['Type'] == 'volume' and m['Name'] == a.config_volume
               for m in inspection['Mounts'])
else:
    assert any(m['Destination'] == '/config' and host_path(m['Source']).resolve() == fixture for m in inspection['Mounts'])
if a.private_volume:
    import re
    assert re.fullmatch(r'codex-emby-d-private-[a-z0-9-]{3,20}', a.private_volume)
    assert any(m['Type'] == 'volume' and m['Name'] == a.private_volume
        and m['Destination'] == '/config/data/youtube-personal' for m in inspection['Mounts'])
else:
    assert '/config/data/youtube-personal' in inspection['HostConfig']['Tmpfs']
token = json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
state_path = fixture/'client-state.json'
state = json.loads(state_path.read_text()) if state_path.exists() else dict(FixtureRoot=str(fixture), Users=[], Libraries=[])

def call(path, method='GET', body=None, credential=None, headers=None):
    h = {'X-Emby-Token':token if credential is None else credential, 'Content-Type':'application/json'}
    if headers: h.update(headers)
    req = urllib.request.Request('http://127.0.0.1:18182/emby/'+path, data=json.dumps(body).encode() if body is not None else None,
        headers=h, method=method)
    with urllib.request.urlopen(req, timeout=30) as response: data = response.read()
    return json.loads(data) if data else None

def docker(*args):
    if linuxserver and args[0] == 'exec' and args[2] == 'mkdir':
        args = ('exec', '-e', 'LD_LIBRARY_PATH=', *args[1:])
    subprocess.run(docker_command(args), check=True, stdout=subprocess.DEVNULL, timeout=120)
def save(): state_path.write_text(json.dumps(state, indent=2)+'\n')

if not a.stop:
    assert not state_path.exists(); save()
    deadline = time.monotonic()+90
    while True:
        try:
            info = call('System/Info/Public')
            assert info['Version'] == expected_version and info['ServerName'] == 'Isolated Watch State Test'
            if linuxserver:
                if call('FollowUpB/Global')['DlnaInstalled']: break
            else:
                call('PersonalChannelsFixture/ProductionServiceGate', 'POST', {'DisableExperimentalGuard': True})
                if call('PersonalChannelsFixture/ProductionServiceGate')['Installed']: break
        except Exception: pass
        if time.monotonic() > deadline: raise RuntimeError('Owned Linux fixture readiness timed out')
        time.sleep(.25)
    encoding = call('System/Configuration/encoding'); encoding['EncodingThreadCount'] = 2
    call('System/Configuration/encoding', 'POST', encoding)
    for owner in ('a', 'b'):
        folder = ('/config/b-fixture-media/' if a.provider_media else '/config/d-native-media/')+owner
        docker('exec', a.container, 'mkdir', '-p', folder)
        docker('exec', a.container, ffmpeg, '-hide_banner', '-loglevel', 'error', '-f', 'lavfi',
            '-i', 'color=c='+('blue' if owner == 'a' else 'red')+':s=160x90:r=25:d=6', '-f', 'lavfi',
            '-i', 'anullsrc=r=44100:cl=stereo', '-t', '6', '-c:v', 'libx264', '-threads', '2', '-pix_fmt',
            'yuv420p', '-c:a', 'aac', '-y', folder+'/PrivateNativeVideo_'+owner+'_client.mp4')
        name = 'D Linux source '+owner
        call('Library/VirtualFolders', 'POST', {'Name':name, 'CollectionType':'homevideos', 'Paths':[folder],
            'RefreshLibrary':True, 'LibraryOptions':{'EnableRealtimeMonitor':False, 'SaveLocalMetadata':False}})
        library = next(x for x in call('Library/VirtualFolders/Query')['Items'] if x['Name'] == name)
        entry = dict(Owner=owner, Folder=folder, LibraryId=str(library['ItemId']), Name=name)
        state['Libraries'].append(entry); save()
        user = call('Users/New', 'POST', {'Name':'native-privacy-fixture-'+owner})
        state['Users'].append(dict(Owner=owner, Name=user['Name'], UserId=user['Id'])); save()
        policy = user['Policy']; policy['EnableAllFolders'] = True
        call('Users/'+user['Id']+'/Policy', 'POST', policy)
        # Creation queues the actual native background indexer. Do not bypass
        # the production HTTP refresh policy to initialize this public fixture.
        deadline = time.monotonic()+45
        while True:
            try:
                items = call('Items?ParentId='+entry['LibraryId']+'&Recursive=true&IncludeItemTypes=Video')['Items']
            except urllib.error.HTTPError as error:
                if error.code != 404: raise
                # Native indexing changes the source inventory. Only setup
                # readiness polls may wait through its fail-closed snapshots.
                items = []
            if len(items) == 1: entry['VideoId'] = str(items[0]['Id']); save(); break
            if time.monotonic() > deadline: raise RuntimeError('Native Linux scan timed out')
            time.sleep(.2)
    print('D Linux native clients ready')
else:
    cleanup = {}
    try:
        for entry in state['Libraries']: call('Library/VirtualFolders/Delete', 'POST', {'Id':entry['LibraryId']})
        remaining = {str(x['ItemId']) for x in call('Library/VirtualFolders/Query')['Items']}
        cleanup['LibrariesGone'] = all(x['LibraryId'] not in remaining for x in state['Libraries'])
        for entry in state['Users']: call('Users/'+entry['UserId'], 'DELETE')
        remaining = {x['Id'] for x in call('Users')}
        cleanup['UsersGone'] = all(x['UserId'] not in remaining for x in state['Users'])
    finally:
        try:
            snapshot = fixture/'terminal-private'
            assert not snapshot.exists(), 'Preserve previous private-state export'
            filesystem = subprocess.check_output(docker_command(['exec', a.container, 'stat', '-f', '-c', '%T', '/config/data/youtube-personal']), text=True,timeout=20).strip()
            assert filesystem in ('ext2/ext3', 'ext4', 'xfs') if a.private_volume else filesystem == 'tmpfs'
            # Read through the running process mount namespace. Docker's archive
            # API can expose the covered bind-directory instead of tmpfs contents.
            data = subprocess.check_output(docker_command(['exec', a.container, 'tar', '-cf', '-', '-C', '/config/data/youtube-personal', '.']),timeout=120)
            snapshot.mkdir(); exported = {}
            with tarfile.open(fileobj=io.BytesIO(data)) as archive:
                for member in archive.getmembers():
                    relative = pathlib.PurePosixPath(member.name)
                    assert not relative.is_absolute() and '..' not in relative.parts and (member.isfile() or member.isdir())
                    target = snapshot.joinpath(*relative.parts).resolve()
                    assert target == snapshot or target.is_relative_to(snapshot)
                    if member.isdir(): target.mkdir(parents=True, exist_ok=True)
                    else:
                        target.parent.mkdir(parents=True, exist_ok=True)
                        content = archive.extractfile(member).read(); target.write_bytes(content)
                        exported[member.name] = hashlib.sha256(content).hexdigest().upper()
            assert exported, 'Native private-state export must contain actual records'
            (fixture/'private-export.json').write_text(json.dumps(dict(Filesystem=filesystem, FilesSHA256=exported,
                PersistentPrivateVolume=a.private_volume), indent=2)+'\n')
        finally:
            docker('stop', '-t', '10', a.container)
            cleanup['ServerStopped'] = subprocess.check_output(docker_command(['inspect', a.container, '--format', '{{.State.Running}}']), text=True,timeout=20).strip() == 'false'
            (fixture/'client-cleanup.json').write_text(json.dumps(cleanup, indent=2)+'\n')
    assert cleanup == dict(LibrariesGone=True, UsersGone=True, ServerStopped=True)
