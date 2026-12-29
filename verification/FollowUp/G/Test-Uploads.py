"""Test the production channel provider and private job queue in an isolated LinuxServer Emby."""
from pathlib import Path
import importlib.util
import socket
import sys
import time
import uuid

here = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('server', here.parent / 'E/Native-Journal.py')
server = importlib.util.module_from_spec(spec)
spec.loader.exec_module(server)
server.HERE = here
server.NAME = 'emby-g-uploads-' + uuid.uuid4().hex[:12]
server.VOLUME = server.NAME + '-private'
with socket.socket() as listener:
    listener.bind(('127.0.0.1', 0))
    server.PORT = listener.getsockname()[1]
check = server.check


def exercise(fixture, users, call, request, read, restart, backup):
    runtime = 'FollowUpD/RefreshRuntime'
    call(runtime, body=dict(Action='StartRemote', SyntheticServerKey=True))

    def run(action, scenario=''):
        result = call('FollowUpG/Uploads', body=dict(Action=action, Scenario=scenario))
        return [c for c in result.get('Calls', []) if not c.startswith('feed-')]

    def wait(label, probe):
        end = time.monotonic() + 20
        while time.monotonic() < end:
            if probe():
                check(label, True)
                return
            time.sleep(.4)
        check(label, False)

    def rows(owner, folder):
        return {i['Name']: i for i in call('Users/' + users[owner]['Id'] + '/Items?ParentId=' + str(folder), owner)['Items']}

    def played(item):
        return item['UserData']['Played']

    def watch(owner, item):
        call('Users/' + users[owner]['Id'] + '/PlayedItems/' + str(item['Id']), owner, {})

    initial = run('Start', 'initial')
    check('Read both public folders', 'playlistItems-s-later' in initial and 'playlistItems-g-later' in initial)
    root = next(i['Id'] for i in call('Channels?UserId=' + users['a']['Id'], 'a')['Items'] if i['Name'] == 'YouTube')
    shared = rows('a', root)['Catalog s']['Id']
    playlist = rows('a', root)['List g']['Id']
    one, two = 'Guploads001', 'Guploads002'

    def state(owner):
        return {name: (item['Id'], played(item)) for name, item in rows(owner, shared).items()}

    def folders():
        return [played(rows(o, root)['Catalog s']) for o in 'ab']

    videos = rows('a', shared)
    check('Two complete pages, both users', set(videos) == set(state('b')) == {one, two})
    watch('a', videos[one])
    watch('a', videos[two])
    watch('b', videos[one])
    wait('Different native folder history', lambda: folders() == [True, False])
    before = [state(o) for o in 'ab']
    check('Different native video history', before[0][two][1] and not before[1][two][1])
    for mode, stage, count in [('timeout', 'playlistItems-s', 3), ('later', 'playlistItems-s-later', 3),
                               ('quota', 'playlistItems-s', 1)]:
        calls = run('Cold', mode)
        if calls.count(stage) != count: print(calls)
        check(mode + ' occurred', calls.count(stage) == count)
        check(mode + ' retains videos, ids and per-user history',
              [state(o) for o in 'ab'] == before and folders() == [True, False])
    check('Same quota cannot send again', not run('Scan', 'quota'))
    run('Recovered', 'recover')
    for i, owner in enumerate('ab'):
        after = state(owner)
        check('New, deleted and retained video ' + owner, set(after) == {two, 'Guploads003'}
              and after[two] == before[i][two] and not after['Guploads003'][1])
    wait('Folder recalculated after complete recovery', lambda: folders() == [False, False])
    watch('a', rows('a', shared)['Guploads003'])
    wait('Watching new item restores owner folder only', lambda: folders() == [True, False])

    call('YouTubePlugin/MyProfile', 'a', dict(ExpectedRevision=0, Channels=['UC' + c * 22 for c in 'ax']))
    wait('Private tree published', lambda: call('YouTubePlugin/MyJob', 'a')['State'] == 'Ready')
    private = rows('a', root)['Catalog a']['Id']
    prior = rows('a', private)
    check('RSS baseline without API', not run('Poll', 'initial'))
    for mode, letter, parent in [('shared', 's', shared), ('playlist', 'g', playlist)]:
        calls = run('Poll', mode)
        check('RSS refresh only ' + mode, bool(calls) and all(c.split('-')[1] == letter for c in calls)
              and 'Gupload' + letter + '004' in rows('a', parent))
        check('No repeat API ' + mode, not run('Poll', mode))
    run('Poll', 'private-fail')
    wait('Private later page failed', lambda: call('YouTubePlugin/MyJob', 'a')['State'] == 'Failed')
    check('Previous private tree intact', rows('a', private).keys() == prior.keys())
    run('Poll', 'personal')
    wait('Private new upload ready', lambda: call('YouTubePlugin/MyJob', 'a')['State'] == 'Ready'
         and 'Guploada004' in rows('a', private))
    calls = run('Observe')
    check('Private upload only fetched affected source', bool(calls) and all(c.split('-')[1] == 'a' for c in calls))
    check('No repeat private API', not run('Poll', 'personal'))
    check('Owner still sees sibling', 'Catalog x' in rows('a', root))
    check('Foreign root and direct access denied', 'Catalog a' not in rows('b', root) and
          request('Users/' + users['b']['Id'] + '/Items?ParentId=' + str(private), 'b')[0] in (401, 403, 404))
    check('Foreign still sees public playlist', 'Guploadg004' in rows('b', playlist))
    automatic = next(i['Id'] for name, i in rows('a', root).items() if name.endswith('List w'))
    run('Automatic', 'initial')
    calls = run('Automatic', 'automatic')
    check('Existing automatic playlist refresh remains scoped', bool(calls)
          and all(c.split('-')[1] == 'w' for c in calls) and 'Guploadw006' in rows('b', automatic))
    run('Cold', 'missed')
    check('Ordinary scan with cold cache finds missed upload', 'Guploads005' in state('b'))
    call(runtime, body=dict(Action='Stop'))


if __name__ == '__main__':
    if sys.argv[1:] != ['--linuxserver-4103']:
        raise SystemExit('Use --linuxserver-4103')
    server.JOBS = server.HOOKS = True
    server.main(exercise=exercise, local_fixture_storage=True)
