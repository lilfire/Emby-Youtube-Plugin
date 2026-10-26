"""Set up/retire an owned Linux fixture for the unchanged native B assertions."""
import argparse, json, pathlib, subprocess, time, urllib.request, urllib.error

p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--container', required=True)
p.add_argument('--stop', action='store_true')
a = p.parse_args()
fixture = a.fixture.resolve(strict=True)
assert fixture.is_relative_to(pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve())
assert a.container.startswith('codex-emby-b-linux-final-')
token = json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
state_path = fixture/'client-state.json'
state = json.loads(state_path.read_text()) if state_path.exists() else dict(Users=[], Libraries=[])

def call(path, method='GET', body=None):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request('http://127.0.0.1:18172/emby/'+path, data=data,
        headers={'X-Emby-Token': token, 'Content-Type': 'application/json'}, method=method)
    with urllib.request.urlopen(req, timeout=30) as response:
        payload = response.read()
    return json.loads(payload) if payload else None

def docker(*args):
    subprocess.run(['docker', *args], check=True, stdout=subprocess.DEVNULL)

def save():
    state_path.write_text(json.dumps(state, indent=2)+'\n')

if a.stop:
    cleanup = {}
    for label, entries, route in [('LibrariesGone', state['Libraries'], 'Library/VirtualFolders/Delete'),
                                  ('UsersGone', state['Users'], 'Users/')]:
        try:
            for entry in entries:
                if label == 'LibrariesGone':
                    call(route, 'POST', {'Id': entry['LibraryId']})
                else:
                    call(route+entry['UserId'], 'DELETE')
            if label == 'LibrariesGone':
                remaining = {str(x['ItemId']) for x in call('Library/VirtualFolders/Query')['Items']}
                cleanup[label] = all(x['LibraryId'] not in remaining for x in entries)
            else:
                remaining = {x['Id'] for x in call('Users')}
                cleanup[label] = all(x['UserId'] not in remaining for x in entries)
        except Exception:
            cleanup[label] = False
    for entry in state['Libraries']:
        directory = entry['Folder']
        assert directory in ('/config/b-fixture-media/a', '/config/b-fixture-media/b')
        target = fixture/directory.removeprefix('/config/')
        assert target.resolve().is_relative_to(fixture)
        docker('exec', a.container, 'rm', '-f', directory+'/PrivateNativeVideo_'+entry['Owner']+'_client.mp4')
    docker('stop', '-t', '10', a.container)
    cleanup['ServerStopped'] = subprocess.check_output(['docker', 'inspect', a.container,
        '--format', '{{.State.Running}}'], text=True).strip() == 'false'
    (fixture/'client-cleanup.json').write_text(json.dumps(cleanup, indent=2)+'\n')
    assert all(cleanup.values()), 'Linux fixture cleanup failed'
else:
    assert not state_path.exists(), 'Preserve existing fixture state'
    save()
    deadline = time.monotonic()+90
    while True:
        try:
            info = call('System/Info/Public')
            assert info['Version'] == '4.10.1.0' and info['ServerName'] == 'Isolated Watch State Test'
            break
        except Exception:
            if time.monotonic() > deadline:
                raise RuntimeError('Linux readiness timed out') from None
            time.sleep(.3)
    call('PersonalChannelsFixture/ProductionServiceGate', 'POST', {'DisableExperimentalGuard': True})
    for owner in ('a', 'b'):
        directory = '/config/b-fixture-media/'+owner
        docker('exec', a.container, 'mkdir', '-p', directory)
        docker('exec', a.container, '/bin/ffmpeg', '-hide_banner', '-loglevel', 'error', '-f', 'lavfi',
            '-i', 'testsrc2=s=160x90:r=25:d=6', '-f', 'lavfi', '-i', 'anullsrc=r=44100:cl=stereo',
            '-t', '6', '-c:v', 'libx264', '-threads', '2', '-pix_fmt', 'yuv420p', '-c:a', 'aac',
            '-y', directory+'/PrivateNativeVideo_'+owner+'_client.mp4')
        name = 'B Linux events '+owner
        call('Library/VirtualFolders', 'POST', {'Name': name, 'CollectionType': 'homevideos',
            'Paths': [directory], 'RefreshLibrary': False,
            'LibraryOptions': {'EnableRealtimeMonitor': False, 'SaveLocalMetadata': False}})
        library = next(x for x in call('Library/VirtualFolders/Query')['Items'] if x['Name'] == name)
        entry = dict(Owner=owner, Name=name, LibraryId=str(library['ItemId']), Folder=directory)
        state['Libraries'].append(entry); save()
        # The shared timing adapter deliberately permits only these two names.
        user_name = 'native-privacy-fixture-'+owner
        user = call('Users/New', 'POST', {'Name': user_name})
        state['Users'].append(dict(Owner=owner, Name=user_name, UserId=user['Id'])); save()
        policy = call('Users/'+user['Id'])['Policy']
        policy['EnableAllFolders'] = True
        call('Users/'+user['Id']+'/Policy', 'POST', policy)
        call('Items/'+entry['LibraryId']+'/Refresh?Recursive=true&MetadataRefreshMode=FullRefresh', 'POST')
        deadline = time.monotonic()+45
        while True:
            items = call('Items?ParentId='+entry['LibraryId']+'&Recursive=true&IncludeItemTypes=Video')['Items']
            if len(items) == 1:
                entry['VideoId'] = str(items[0]['Id']); save(); break
            if time.monotonic() > deadline:
                raise RuntimeError('Linux library scan timed out')
            time.sleep(.2)
    print('Owned Linux clients ready')
