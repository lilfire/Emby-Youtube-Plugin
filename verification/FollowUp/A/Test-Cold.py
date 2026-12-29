"""Isolate cold launches from the independent paused-person fault injection."""
import argparse
import concurrent.futures
import importlib.util
import json
from pathlib import Path
import shutil
import time
import uuid

here = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('home', here.parent / 'J/Test-HomeInventory.py')
home = importlib.util.module_from_spec(spec)
spec.loader.exec_module(home)
server = home.server
server.HERE = here
server.NAME = 'emby-a-cold-' + uuid.uuid4().hex[:12]
server.VOLUME = server.NAME + '-private'
prepare = server.prepare


def setup(work, fixture, configure):
    scripts = prepare(work, fixture, configure)
    plugin = here / 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll'
    shutil.copyfile(plugin, fixture / 'plugins' / plugin.name)
    return scripts


server.prepare = setup
check = server.check
probe = 'FollowUpA/ListProbe'


def exercise(fixture, users, call, request, read, restart, backup):
    state = json.loads((fixture / 'client-state.json').read_text())
    public = state['Libraries'][0]
    published = {}
    for lib in state['Libraries']:
        actor = lib['Owner']
        call('YouTubePlugin/MyProfile', actor, dict(ExpectedRevision=0, Channels=['UC' + actor * 22]))
        item = call('FollowUpB/Publish', body=dict(OwnerUserId=users[actor]['Id'],
            Source=lib['Folder'] + '/PrivateNativeVideo_' + actor + '_client.mp4',
            VideoId='JHomeTest' + actor.upper() + '1'))
        published[actor] = item
        check('Owner published ' + actor, item['ContentProofRecorded'])
        check('Person link ' + actor, call(home.load, body=dict(SourceId=int(item['VideoId']),
              LinkFixturePerson=True))['Linked'])

    def wait(predicate, seconds):
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            stats = call(home.load)
            if stats.get('Error'):
                raise RuntimeError(stats['Error'])
            if predicate(stats):
                return stats
            time.sleep(.2)
        raise TimeoutError('Inventory preparation')

    source = int(public['VideoId'])
    call(home.load, body=dict(SourceId=source, People=options.people, Videos=options.videos))
    seeded = wait(lambda row: not row['Running'], 1200)
    check('Native scale', seeded['Videos'] == options.videos and seeded['People'] == options.people)

    def fetch(pair):
        actor, route = pair
        own = published[actor]
        other = published['b' if actor == 'a' else 'a']
        fields = '&Fields=BasicSyncInfo,CanDelete,CanDownload,PrimaryImageAspectRatio'
        paths = dict(home='HomeSections?displayMode=mobile,desktop', views='Views',
            items='Items?Limit=12&Recursive=true' + fields,
            parent='Items?Limit=12&Recursive=true&IncludeItemTypes=Video&ParentId=' + public['LibraryId'] + fields,
            section='Sections/latestmedia_' + own['RootId'] + '/Items?Limit=12' + fields)
        start = time.monotonic()
        try:
            code, raw = request('Users/' + users[actor]['Id'] + '/' + paths[route], actor)
        except TimeoutError:
            code, raw = None, b''
        ms = round(1000 * (time.monotonic()-start), 1)
        safe = code == 200 and other['Generation'].encode() not in raw
        if safe and route == 'home':
            rows = {item['Id'] for item in json.loads(raw)}
            safe = ('latestmedia_' + other['RootId'] not in rows and 'latestmedia_' + own['RootId'] in rows
                    and 'latestmedia_' + public['LibraryId'] in rows)
        elif safe:
            ids = {str(item['Id']) for item in json.loads(raw)['Items']}
            safe = bool(ids) and not ids.intersection((other['RootId'], other['VideoId']))
            if route == 'section':
                safe = safe and ids == {own['VideoId']}
        return route, code, safe, ms

    def wave(label):
        call(probe, body={})
        inputs = [(u, r) for u in ('a', 'b', 'a') for r in ('home', 'views', 'items', 'parent', 'section')]
        start = time.monotonic()
        with concurrent.futures.ThreadPoolExecutor(max_workers=len(inputs)) as pool:
            results = list(pool.map(fetch, inputs))
        elapsed = round(time.monotonic() - start, 3)
        events = call(probe, body={}).get('Rows', [])
        totals = call('YouTubePlugin/PersonalServerStatus')['Lists']
        counts = {key: totals[key] for key in ('SourceInventoryBuilds', 'SourceInventoryWaits', 'PersonGraphBuilds')}
        passed = all(safe for _, _, safe, _ in results)
        server.ROWS.append(dict(Check=label, Passed=passed, Calls=len(inputs), Seconds=elapsed,
            Statuses=[(route, code) for route, code, _, _ in results], Timing=events,
            ClientMs=[(route, ms) for route, _, _, ms in results], Inventory=counts))
        print(label, elapsed, counts, 'events', len(events), flush=True)
        check(label + ' public, owner and foreign controls', passed)
        check(label + ' delivered item timing', any(t['Route'] == 'GetItems' for t in events))

    wave('Warm browser tiles')
    call(home.load, body=dict(SourceId=source, WriteIntervalMs=100, WriteFolder=True))
    try:
        wait(lambda s: s['Writes'] >= 2, 15)
        wave('Folder writes, browser tiles')
        previous = call(home.load)['Writes']
        wait(lambda s: s['Writes'] > previous, 10)
    finally:
        call(home.load, body=dict(Stop=True))
        wait(lambda s: not s['Running'], 15)

    for n in range(1, options.restarts + 1):
        restart()
        wave(f'Restart {n}, browser tiles')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--linuxserver-4103', action='store_true', required=True)
    parser.add_argument('--people', type=int, default=63700)
    parser.add_argument('--videos', type=int, default=13800)
    parser.add_argument('--restarts', type=int, default=4)
    options = parser.parse_args()
    if not (0 <= options.people <= 65000 and 1 <= options.videos <= 40000
            and options.videos * 1000 >= options.people and options.restarts >= 1):
        parser.error('Invalid fixture size or restart count')
    server.main(exercise=exercise, local_fixture_storage=True)
