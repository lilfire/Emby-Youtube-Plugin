"""Cold and warm Emby home requests while ordinary library writes are in progress."""
import concurrent.futures
import importlib.util
import json
from pathlib import Path
import sys
import time
import uuid

here = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('server', here.parent / 'E/Native-Journal.py')
server = importlib.util.module_from_spec(spec)
spec.loader.exec_module(server)
server.HERE = here
server.NAME = 'emby-j-home-' + uuid.uuid4().hex[:12]
server.VOLUME = server.NAME + '-private'
server.PORT = 18321
check = server.check
load = 'FollowUpD/InventoryLoad'


def exercise(fixture, users, call, request, read, restart, backup):
    state = json.loads((fixture / 'client-state.json').read_text())
    public = state['Libraries'][0]
    published = {}
    for lib in state['Libraries']:
        owner = lib['Owner']
        call('YouTubePlugin/MyProfile', owner, dict(ExpectedRevision=0, Channels=['UC' + owner * 22]))
        published[owner] = call('FollowUpB/Publish', body=dict(OwnerUserId=users[owner]['Id'],
            Source=lib['Folder'] + '/PrivateNativeVideo_' + owner + '_client.mp4', VideoId='JHomeTest' + owner.upper() + '1'))
        check('Published ' + owner, published[owner]['ContentProofRecorded'])

    def wait(predicate, label, seconds=600):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            value = call(load)
            if value.get('Error'):
                raise RuntimeError(value['Error'])
            if predicate(value):
                return value
            time.sleep(.2)
        raise TimeoutError(label)

    people = int(sys.argv[sys.argv.index('--people') + 1]) if '--people' in sys.argv else 63703
    source = int(public['VideoId'])
    call(load, body=dict(SourceId=source, People=people))
    seeded = wait(lambda s: not s['Running'], 'Native person links')
    check('Native scale', seeded['People'] == people)
    call(load, body=dict(SourceId=source))
    before = wait(lambda s: s['Writes'] >= 2, 'Concurrent native writes')
    check('Native writes active', before['Running'])

    def home(owner):
        other = 'b' if owner == 'a' else 'a'
        prefix = 'Users/' + users[owner]['Id'] + '/'
        path = prefix + 'HomeSections?displayMode=mobile,desktop'
        start = time.monotonic()
        code, data = request(path, owner)
        elapsed = time.monotonic() - start
        print('Home', owner, code, round(elapsed, 2), flush=True)
        if code != 200:
            return False
        sections = {section['Id'] for section in json.loads(data)}
        return ('latestmedia_' + published[owner]['RootId'] in sections
                and 'latestmedia_' + published[other]['RootId'] not in sections
                and published[other]['Generation'].encode() not in data)

    try:
        with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
            results = list(pool.map(home, ('a', 'b')))
        after = call(load)
        print('Writes', before['Writes'], after['Writes'], 'barrier', after['Barrier'], flush=True)
    finally:
        call(load, body={'Stop': True})
        wait(lambda s: not s['Running'], 'Mutation cleanup')
    check('Home under native writes', all(results))
    check('Warm home for both', all(home(owner) for owner in users))
    for owner, item in published.items():
        other = 'b' if owner == 'a' else 'a'
        path = 'Videos/' + item['VideoId'] + '/stream.mp4?Static=true'
        check(owner + ' owner and foreign playback', request(path, owner)[0] == 200 and request(path, other)[0] == 404)
        data = call('Items?Recursive=true&IncludeItemTypes=Video&Limit=200', owner)
        ids = {str(row['Id']) for row in data['Items']}
        check(owner + ' visible public and private items', public['VideoId'] in ids and item['VideoId'] in ids
              and published[other]['VideoId'] not in ids)


if __name__ == '__main__':
    if not server.LINUXSERVER:
        sys.exit('Use --linuxserver-4103')
    server.main(exercise=exercise)
