"""Concurrent Emby home requests on a large isolated library."""
import argparse
import concurrent.futures
import importlib.util
import json
from pathlib import Path
import socket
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
with socket.socket() as listener:
    listener.bind(('127.0.0.1', 0))
    server.PORT = listener.getsockname()[1]
check = server.check
load = 'FollowUpD/InventoryLoad'


def exercise(fixture, users, call, request, read, restart, backup):
    state = json.loads((fixture / 'client-state.json').read_text())
    public = state['Libraries'][0]
    published = {}
    private_people = {}
    for lib in state['Libraries']:
        owner = lib['Owner']
        call('YouTubePlugin/MyProfile', owner, dict(ExpectedRevision=0, Channels=['UC' + owner * 22]))
        published[owner] = call('FollowUpB/Publish', body=dict(OwnerUserId=users[owner]['Id'],
            Source=lib['Folder'] + '/PrivateNativeVideo_' + owner + '_client.mp4', VideoId='JHomeTest' + owner.upper() + '1'))
        check('Published ' + owner, published[owner]['ContentProofRecorded'])
        person = call(load, body=dict(SourceId=int(published[owner]['VideoId']), LinkFixturePerson=True))
        check('Private native person link ' + owner, person['Linked'])
        private_people[owner] = person['PersonId']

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

    source = int(public['VideoId'])
    call(load, body=dict(SourceId=source, People=options.people, Videos=options.videos))
    seeded = wait(lambda s: not s['Running'], 'Native videos and person links', seconds=1200)
    check('Native scale', seeded['People'] == options.people and seeded['Videos'] == options.videos)

    def home(owner, revoked=False):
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
        return (('latestmedia_' + published[owner]['RootId'] in sections) == (not revoked or owner == 'b')
                and 'latestmedia_' + published[other]['RootId'] not in sections
                and 'latestmedia_' + public['LibraryId'] in sections
                and published[other]['Generation'].encode() not in data)

    def wave(label, owners):
        start = time.monotonic()
        with concurrent.futures.ThreadPoolExecutor(max_workers=len(owners)) as pool:
            pending = [pool.submit(home, owner) for owner in owners]
            try:
                results = [job.result() for job in pending]
            except Exception:
                print(label, 'source status', call(load)['Barrier'], flush=True)
                print(label, 'list status', call('YouTubePlugin/PersonalServerStatus')['Lists'], flush=True)
                raise
        elapsed = time.monotonic() - start
        print(label, round(elapsed, 2), 'seconds', flush=True)
        server.ROWS.append(dict(Check=label, Passed=all(results), Calls=len(owners), Seconds=round(elapsed, 3)))
        check(label + ' owner, foreign and public home sections', all(results))
        return elapsed

    def browser_wave(label, include_collections=False):
        fields = '&Fields=BasicSyncInfo,CanDelete,CanDownload,PrimaryImageAspectRatio'

        def fetch(owner, route):
            if route == 'home':
                safe = home(owner)
                return route, 200 if safe else None, safe
            foreign = published['b' if owner == 'a' else 'a']
            own = published[owner]
            prefix = 'Users/' + users[owner]['Id'] + '/'
            paths = {
                'views': prefix + 'Views',
                'playlists': prefix + 'Items?Fields=PrimaryImageAspectRatio&Recursive=true&IncludeItemTypes=Playlist',
                'boxsets': prefix + 'Items?Fields=PrimaryImageAspectRatio&Recursive=true&IncludeItemTypes=BoxSet',
                'items': prefix + 'Items?Limit=12&Recursive=true' + fields,
                'parent': prefix + 'Items?Limit=12&Recursive=true&IncludeItemTypes=Video&ParentId=' + public['LibraryId'] + fields,
                'section': prefix + 'Sections/latestmedia_' + own['RootId'] + '/Items?Limit=12' + fields
            }
            code, data = request(paths[route], owner)
            if code != 200:
                return route, code, False
            items = json.loads(data)['Items']
            ids = {str(item['Id']) for item in items}
            safe = not ids.intersection((foreign['RootId'], foreign['VideoId']))
            if route in ('playlists', 'boxsets'):
                kind = 'Playlist' if route == 'playlists' else 'BoxSet'
                return route, code, safe and all(item['Type'] == kind for item in items)
            safe = safe and bool(ids)
            return route, code, safe and (route != 'section' or ids == {own['VideoId']})

        start = time.monotonic()
        routes = ('home', 'views', 'items', 'parent', 'section')
        if include_collections:
            routes += ('playlists', 'boxsets')
        inputs = [(owner, route) for owner in ('a', 'b', 'a') for route in routes]
        with concurrent.futures.ThreadPoolExecutor(max_workers=len(inputs)) as pool:
            jobs = [pool.submit(fetch, owner, route) for owner, route in inputs]
            results = []
            for (_, route), job in zip(inputs, jobs):
                try:
                    results.append(job.result())
                except TimeoutError:
                    results.append((route, None, False))
        elapsed = time.monotonic() - start
        print(label, round(elapsed, 2), 'seconds', [(route, code) for route, code, _ in results], flush=True)
        server.ROWS.append(dict(Check=label, Passed=all(safe for _, _, safe in results), Calls=len(results),
                                Seconds=round(elapsed, 3), Statuses=[(route, code) for route, code, _ in results]))
        if not all(safe for _, _, safe in results):
            print(label, 'source status', call(load)['Barrier'], flush=True)
            print(label, 'list status', call('YouTubePlugin/PersonalServerStatus')['Lists'], flush=True)
        check(label + ' public, owner and foreign controls', all(safe for _, _, safe in results))
        return elapsed

    same = ('a',) * 6
    mixed = ('a', 'b') * 6
    wave('Prime', mixed)
    warm_same = wave('Warm, one user', same)
    warm_mixed = wave('Warm, two users', mixed)
    warm_tiles = browser_wave('Warm browser tiles')

    call(load, body={'PausePersonReads': True})
    try:
        call(load, body=dict(SourceId=int(published['a']['VideoId']), LinkFixturePerson=True))
        wait(lambda s: s['PersonReadBlocked'], 'Native person graph read is held', seconds=12)
        browser_wave('Browser tiles with native person reads paused')
        selected = ','.join([public['VideoId'], *private_people.values()])
        page = call('Items?Recursive=true&Ids=' + selected, 'a')
        check('Pending person records stay hidden without hiding ordinary items',
              {str(item['Id']) for item in page['Items']} == {public['VideoId']})
        check('Browser tiles complete before the native person read resumes', call(load)['PersonReadBlocked'])
    finally:
        call(load, body={'PausePersonReads': False})

    latency_checks = []

    def near_warm(label, elapsed, warm):
        threshold = max(2 * warm, warm + 2)
        passed = elapsed <= threshold
        latency_checks.append(passed)
        server.ROWS.append(dict(Check=label + ' duration near warm', Passed=passed,
                                Seconds=round(elapsed, 3), ThresholdSeconds=round(threshold, 3)))
        print(label, 'duration near warm', passed, flush=True)
        if not passed:
            try:
                lines = server.run('docker', 'exec', server.NAME, 'tail', '-n', '1500', '/config/data/youtube-plugin.log')
            except RuntimeError:
                lines = b''
            for row in lines.decode('utf-8', errors='replace').splitlines():
                if '[YT] Item-list gate ' in row and any('dto=' + route + ' ' in row for route in
                        ('GetHomeSections', 'GetUserViews', 'GetItems', 'GetSectionItems')):
                    print(row.split('[YT] ', 1)[1], flush=True)

    call(load, body=dict(SourceId=source, WriteIntervalMs=1000))
    before = wait(lambda s: s['Writes'] >= 2, 'Concurrent native writes')
    check('Native writes active', before['Running'])
    try:
        near_warm('Writes, one user', wave('Writes, one user', same), warm_same)
        near_warm('Writes, two users', wave('Writes, two users', mixed), warm_mixed)
        near_warm('Writes, browser tiles', browser_wave('Writes, browser tiles'), warm_tiles)
        after = wait(lambda s: s['Writes'] > before['Writes'], 'Writer progress after concurrent home calls', seconds=3)
        print('Writes', before['Writes'], after['Writes'], 'barrier', after['Barrier'], flush=True)
        check('Native writes continue during home calls', after['Writes'] > before['Writes'])
    finally:
        call(load, body={'Stop': True})
        wait(lambda s: not s['Running'], 'Mutation cleanup')

    call(load, body=dict(SourceId=source, WriteIntervalMs=1000, WriteImages=True))
    try:
        image_start = wait(lambda s: s['Writes'] > after['Writes'], 'Native folder image write')
        near_warm('Images, browser tiles', browser_wave('Images, browser tiles'), warm_tiles)
        check('Native image writes continue', wait(lambda s: s['Writes'] > image_start['Writes'],
              'Native image writer progress', seconds=5)['Running'])
    finally:
        call(load, body={'Stop': True})
        wait(lambda s: not s['Running'], 'Image mutation cleanup')

    # Folder updates force full rebuilds even while RefreshLibrary is idle.
    # The writer must keep running past the client timeout on the old build.
    prior_writes = call(load)['Writes']
    call(load, body=dict(SourceId=source, WriteIntervalMs=100, WriteFolder=True))
    try:
        before = wait(lambda s: s['Writes'] >= prior_writes + 2, 'Native folder writes', seconds=10)
        initial = call('YouTubePlugin/PersonalServerStatus')['Lists']
        browser_wave('Folder writes, browser tiles', include_collections=True)
        completed = call(load)['Writes']
        after = wait(lambda s: s['Writes'] > completed, 'Folder writer progress', seconds=5)
        check('Native folder writes continue after browser calls', after['Running'])
        final = call('YouTubePlugin/PersonalServerStatus')['Lists']
        waits = final['SourceInventoryWaits'] - initial['SourceInventoryWaits']
        builds = final['SourceInventoryBuilds'] - initial['SourceInventoryBuilds']
        check('Folder writes allow a fresh inventory to be published', builds > 0)
        print('Folder writes completed', after['Writes'] - before['Writes'],
              'inventory waits', waits, 'inventory builds', builds, flush=True)
    finally:
        call(load, body={'Stop': True})
        wait(lambda s: not s['Running'], 'Folder mutation cleanup')

    for index in range(options.restarts):
        restart()
        label = 'Restart' if options.restarts == 1 else f'Restart {index + 1}'
        near_warm(label + ', browser tiles', browser_wave(label + ', browser tiles'), warm_tiles)
        if options.restarts > 1:
            lists = call('YouTubePlugin/PersonalServerStatus')['Lists']
            print('Inventory totals', lists['SourceInventoryBuilds'], lists['SourceInventoryWaits'],
                  lists['PersonGraphBuilds'], lists['InventoryFailure'], flush=True)
        near_warm(label + ', two users', wave(label + ', two users', mixed), warm_mixed)

    if not options.skip_scan:
        task = next(t for t in call('ScheduledTasks') if t.get('Key') == 'RefreshLibrary')
        def scan_status():
            return next(t for t in call('ScheduledTasks') if t['Id'] == task['Id'])
        if task['State'] != 'Running':
            call('ScheduledTasks/Running/' + task['Id'], body={})
        deadline = time.monotonic() + 10
        while scan_status()['State'] != 'Running' and time.monotonic() < deadline:
            time.sleep(.05)
        check('Native library scan started', scan_status()['State'] == 'Running')
        near_warm('Scan, one user', wave('Scan, one user', same), warm_same)
        check('Native library scan overlaps both waves', scan_status()['State'] == 'Running')
        near_warm('Scan, two users', wave('Scan, two users', mixed), warm_mixed)
        near_warm('Scan, browser tiles', browser_wave('Scan, browser tiles'), warm_tiles)
        # The owned restart also terminates the native scan. On failure the
        # fixture runner removes the entire isolated container and volume.
        restart()

    for owner, item in published.items():
        other = 'b' if owner == 'a' else 'a'
        path = 'Videos/' + item['VideoId'] + '/stream.mp4?Static=true'
        check(owner + ' owner and foreign playback', request(path, owner)[0] == 200 and request(path, other)[0] == 404)
        selected = ','.join((public['VideoId'], item['VideoId'], published[other]['VideoId']))
        data = call('Items?Recursive=true&IncludeItemTypes=Video&Ids=' + selected, owner)
        ids = {str(row['Id']) for row in data['Items']}
        check(owner + ' visible public and private items', public['VideoId'] in ids and item['VideoId'] in ids
              and published[other]['VideoId'] not in ids)
        for viewer, status in ((owner, 200), (other, 404)):
            section = 'Users/' + users[viewer]['Id'] + '/Sections/latestmedia_' + item['RootId'] + '/Items?Limit=12'
            code, data = request(section, viewer)
            check(owner + ' section for ' + viewer, code == status
                  and (code != 200 or [str(row['Id']) for row in json.loads(data)['Items']] == [item['VideoId']]))
    def actors(owner):
        data = call('Persons?Recursive=true&IncludeItemTypes=Video&SearchTerm=JInventoryActor&Limit=12', owner)
        return {item['Name'] for item in data['Items']}

    check('Native person results preserve owner and foreign decisions',
          actors('a') == {'JInventoryActorA'} and actors('b') == {'JInventoryActorB'})
    revision = call('YouTubePlugin/MyProfile', 'a')['Revision']
    call('YouTubePlugin/MyProfile/Delete', 'a', dict(ExpectedRevision=revision))
    check('Revoked collection absent on next home call', home('a', revoked=True) and home('b', revoked=True))
    check('Revoked media denied on next call', request('Videos/' + published['a']['VideoId'] + '/stream.mp4?Static=true', 'a')[0] == 404)
    check('Native person results use fresh authority after revocation',
          not actors('a') and actors('b') == {'JInventoryActorB'})
    check('All timing controls near warm', all(latency_checks))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--linuxserver-4103', action='store_true', required=True)
    parser.add_argument('--people', type=int, default=60000, metavar='0..65000')
    parser.add_argument('--videos', type=int, default=40000, metavar='1..40000')
    parser.add_argument('--skip-scan', action='store_true')
    parser.add_argument('--restarts', type=int, default=1, help='Cold starts to measure in the same seeded catalog')
    options = parser.parse_args()
    if options.restarts < 1:
        parser.error('At least one measured restart is required.')
    if not 0 <= options.people <= 65000 or not 1 <= options.videos <= 40000:
        parser.error('Video or person count outside the fixture limits.')
    if options.videos < (options.people + 999) // 1000:
        parser.error('Need one ordinary video per 1000 people.')
    server.main(exercise=exercise, local_fixture_storage=True)
