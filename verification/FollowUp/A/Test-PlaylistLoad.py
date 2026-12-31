"""Isolated playlist scale, privacy and concurrent Emby Web tile requests."""
import argparse
import concurrent.futures
import importlib.util
import json
from pathlib import Path
import time

here = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('lists', here / 'Test-Lists.py')
lists = importlib.util.module_from_spec(spec)
spec.loader.exec_module(lists)
server = lists.server
check = server.check


def exercise(fixture, users, call, request, read, restart, backup):
    state = json.loads((fixture / 'client-state.json').read_text())
    public = next(lib for lib in state['Libraries'] if lib['Owner'] == 'a')
    source = int(public['VideoId'])
    profile = call('YouTubePlugin/MyProfile', 'a', dict(ExpectedRevision=0, Channels=['UC' + 'a' * 22]))
    own = call('FollowUpB/Publish', body=dict(OwnerUserId=users['a']['Id'],
        Source=public['Folder'] + '/PrivateNativeVideo_a_client.mp4', VideoId='JHomeTestA1'))
    check('Private owner fixture', own['ContentProofRecorded'])
    call(lists.load, body=dict(SourceId=source, People=options.people, Videos=options.videos))
    end = time.monotonic() + 1200
    while time.monotonic() < end:
        loaded = call(lists.load)
        if loaded.get('Error'):
            raise RuntimeError(loaded['Error'])
        if not loaded['Running']:
            break
        time.sleep(.25)
    check('Synthetic catalog', not loaded['Running'] and loaded['People'] == options.people
          and loaded['Videos'] == options.videos)
    prefix = 'Users/' + users['b']['Id'] + '/'
    fields = '&Fields=BasicSyncInfo,CanDelete,CanDownload,PrimaryImageAspectRatio'
    page = 'Sections/latestmedia_' + public['LibraryId'] + '/Items?Limit=12' + fields
    paths = dict(home='HomeSections?displayMode=mobile,desktop', views='Views',
        playlists='Items?Fields=PrimaryImageAspectRatio&Recursive=true&IncludeItemTypes=Playlist',
        boxsets='Items?Fields=PrimaryImageAspectRatio&Recursive=true&IncludeItemTypes=BoxSet',
        items='Items?Limit=12&Recursive=true' + fields, row=page)
    expected_names = set()
    restricted = set()

    def playlist_name(index):
        return f'List bench p{index:04d}x' if options.native_lists or options.privacy else 'List bench ' + str(index)

    def fetch(route):
        start = time.monotonic()
        try:
            status, raw = request(prefix + paths[route], 'b')
        except TimeoutError:
            return route, 0, 25000, False
        ms = round((time.monotonic()-start)*1000, 1)
        valid = status == 200 and own['Generation'].encode() not in raw
        if valid:
            response = json.loads(raw)
            items = response if route == 'home' else response['Items']
            ids = {str(item['Id']) for item in items}
            if route == 'playlists':
                visible = [item['Name'] for item in items if item.get('Name', '').startswith('List bench ')]
                expected = expected_names - restricted
                print('Visible test playlists', len(visible), 'expected', len(expected), flush=True)
                valid &= len(visible) == len(expected) and set(visible) == expected
                if set(visible) != expected:
                    print('Missing test labels', sorted(expected.difference(visible))[:5], flush=True)
            valid &= not ids.intersection([own['VideoId'], own['RootId'], 'latestmedia_' + own['RootId']])
            if route == 'home':
                valid &= 'latestmedia_' + public['LibraryId'] in ids
            if route in ('views', 'items', 'row'):
                valid &= bool(ids)
        return route, status, ms, valid

    def wave(label, routes, hold_writer=False):
        call(lists.probe, body=dict(HoldWriter=hold_writer))
        started = time.monotonic()
        with concurrent.futures.ThreadPoolExecutor(max_workers=len(routes)) as pool:
            results = list(pool.map(fetch, routes))
        ms = round(1000 * (time.monotonic()-started), 1)
        timing = call(lists.probe, body={}).get('Rows', [])
        passed = all(row[3] for row in results)
        print(label, ms, [row[1] for row in results], 'max scan ms',
              max([t['ScanMs'] for t in timing] or [0]), 'max playlist ms',
              max([t['PlaylistMs'] for t in timing] or [0]), flush=True)
        server.ROWS.append(dict(Check=label, Passed=passed, Milliseconds=ms, Results=results, Timing=timing))
        check(label + ' public and foreign controls', passed)
        if hold_writer:
            homes = [t for t in timing if t['Route'] in ('GetUserViews', 'GetHomeSections')]
            print('Home playlist checks (total, detailed, unstable, wait ms)',
                  [(t['Total'], t['Detailed'], t['Unstable'], t.get('PlaylistWaitMs')) for t in homes], flush=True)
            check('Both home requests wait for the writer without per-list fallback',
                  len(homes) == 2 and all(t['Total'] >= n and t['Unstable'] == 0 and
                                          t['Detailed'] <= 1 and t.get('PlaylistWaitMs', 0) > 250 for t in homes))

    rows = ['playlists', 'boxsets', 'items', 'items', 'row', 'row', 'row', 'row']
    n = 0
    wave('Before lists, warmup', ['home','views'])
    wave('Before lists, tiles', rows)
    wave('Before lists, repeat', rows)
    batch = 'FollowUpA/PlaylistLoad'

    def create(name, ids, actor='a'):
        return call('Playlists', actor, dict(Name=name, UserId=users[actor]['Id'],
            Ids=','.join(ids), MediaType='Video', IsPublic=True))['Id']
    if options.privacy:
        normal = create('Ordinary control', [public['VideoId']])
        mixed = create('Personal control', [own['VideoId'], public['VideoId']])
        time.sleep(2)
    # Use genuine user playlists for owner/foreign controls. In a fresh
    # server the first HTTP creation may reconcile other synthetic rows.
    native_ids = []
    if options.native_lists or options.privacy:
        inventory = call('Users/' + users['a']['Id'] +
            '/Items?IncludeItemTypes=Video&Recursive=true&SearchTerm=Inventory%20public', 'a')
        sources = sorted((item['Id'] for item in inventory['Items']
                          if item['Name'].startswith('Inventory public ')), key=int)
        check('Public sources for native user playlists', len(sources) >= 248)
        while n < options.count:
            ids = [sources[(n*3+i) % 248] for i in range(3 if n < 851 else 2)]
            native_ids.append(create(playlist_name(n), ids, 'b'))
            n += 1
            if n % 40 == 0:
                print('Native playlists', n, flush=True)
        check('Distinct IDs from native playlist creation', len(set(native_ids)) == n)
        time.sleep(3)
    while n < options.count:
        size = min(options.count - n, 80)
        stored = call(batch, body=dict(Source=source, Count=size))
        n += size
        if stored['Count'] != n:
            raise AssertionError(('Stored count', stored['Count'], n))
        print('Stored', n, flush=True)
    expected_names.update(playlist_name(i) for i in range(n))

    def validate_membership(label):
        report = call(batch, body=dict(Source=source))
        print(label, report, flush=True)
        check(label, report['Count'] == n and report['Links'] == min(n, 851) + 2*n
              and report['GroupMatches'] and report['UniqueSources'] == min(248, 3*n))
        return report

    # Optional cold run avoids priming per-list queries with the test probe.
    if not options.verify_after:
        validate_membership('Membership before measurement')
    for index in range(options.repeat):
        if index > 0 and options.restart and index == options.repeat-1:
            restart()
        wave('Home and views ' + str(index+1), ['home','views'])
        wave('Eight tiles ' + str(index+1), rows)
    if options.updates and not options.privacy and n >= 128:
        wave('Home during a long write', ['home', 'views'], hold_writer=True)

    def during_updates(kind, images=False):
        start = call(lists.load)['Writes']
        call(lists.load, body=dict(SourceId=source, WriteIntervalMs=100, WriteImages=images))
        try:
            deadline = time.monotonic() + 10
            while time.monotonic() < deadline and call(lists.load)['Writes'] == start:
                time.sleep(.05)
            before = call(lists.load)
            check(kind + ' writer active', before['Running'] and before['Writes'] > start)
            wave('Tiles during ' + kind, rows)
            after = call(lists.load)
            check(kind + ' overlapped the requests', after['Writes'] > before['Writes'])
        finally:
            call(lists.load, body=dict(Stop=True))
            deadline = time.monotonic() + 10
            while time.monotonic() < deadline and call(lists.load)['Running']:
                time.sleep(.05)
            stopped = call(lists.load)
            check(kind + ' writer stopped', not stopped['Running'] and not stopped.get('Error'))
        wave('Tiles after ' + kind, rows)

    if options.updates:
        during_updates('metadata updates')
    if options.image_updates:
        during_updates('image updates', images=True)
    report = validate_membership('Membership after measurement')
    check('Owner can access own video', request('Users/' + users['a']['Id'] + '/Items/' + own['VideoId'],'a')[0] == 200)
    check('Other account cannot access private video', request(prefix + 'Items/' + own['VideoId'], 'b')[0] in (403,404))
    if options.privacy:
        if options.membership_probe:
            # Distinguish the mutation from background playlist refresh.
            deadline = time.monotonic() + 40
            quiet = time.monotonic()
            version = None
            while time.monotonic() - quiet < 1:
                barrier = call(lists.load)['Barrier']
                if barrier['Writers'] or barrier['Waiting'] or barrier['Version'] != version:
                    quiet = time.monotonic()
                version = barrier['Version']
                if time.monotonic() > deadline:
                    raise TimeoutError('Native playlists still being refreshed')
                time.sleep(.1)
            result = call(batch, body=dict(Source=source, ProbeMembership=True))
            check('A native membership-only change is persisted', result['Installed'] and result['Added']
                  and result['Before'] == 3 and result['After'] == 4)
            server.ROWS.append(dict(Check='Native membership and inventory revision', Passed=True, **result))
            print('Native membership and inventory revision', result, flush=True)
            report['Links'] += 1
            restricted.add(playlist_name(1))
        marked = call(batch, body=dict(Source=source, MarkForOwner=users['a']['Id']))
        print('First classification', marked, flush=True)
        check('Only the imported source starts classified', marked['MemberClassified']
              and marked['Affected'] > 0 and marked['TotalClassified'] == 0)
        restricted.update(playlist_name(i) for i in range(n)
                          if any((3*i+k) % 248 == 0 for k in range(3 if i < 851 else 2)))
        check('Known set of affected lists', len(restricted) == marked['Affected'])
        # Trigger discovery via a list request before any direct item lookups.
        wave('Classify imported lists', ['playlists'])
        def verify_import(label):
            observed = call(batch, body=dict(Source=source))
            print('Imported lists', label, observed, 'target count', marked['Affected'], flush=True)
            check(label, observed['MemberClassified'] and observed['GroupMatches']
                  and observed['Count'] == n and observed['Links'] == report['Links']
                  and observed['Classified'] == observed['TotalClassified'] == marked['Affected'])
        verify_import('Exactly the affected imported lists are classified')
        def contents(pid, actor, claim):
            return request('Playlists/' + pid + '/Items?UserId=' + users[claim]['Id'], actor)
        def allowed(pid, actor, expected):
            status, raw = contents(pid, actor, actor)
            return status == 200 and {item['Id'] for item in json.loads(raw)['Items']} == set(expected)
        def denied(actor, claim, pid=mixed):
            status, raw = contents(pid, actor, claim)
            return status in (401, 403, 404) and own['Generation'].encode() not in raw and b'"Items"' not in raw
        def controls(label):
            check(label + ' public members for both users',
                  all(allowed(normal, actor, [public['VideoId']]) for actor in ('a', 'b')))
            check(label + ' owner reads mixed members', allowed(mixed, 'a', [own['VideoId'], public['VideoId']]))
            check(label + ' foreign, forged and anonymous denied',
                  denied('b', 'b') and denied('b', 'a') and denied(None, 'a'))
            check(label + ' owner of imported list cannot read a private source',
                  denied('b', 'b', native_ids[0]) and denied('b', 'a', native_ids[0]))
            if options.membership_probe:
                check(label + ' new membership also protected', denied('b', 'b', native_ids[1]))
            check(label + ' no foreign listing', mixed not in
                  {item['Id'] for item in call(prefix + paths['playlists'], 'b')['Items']})
        controls('Before restart')
        verify_import('Imported classifications persist after owner reads')
        wave('Eight tiles with private lists', rows)
        restart()
        wave('Mixed lists after restart', ['playlists', 'boxsets', 'row'])
        verify_import('Imported classifications persist across restart')
        controls('After restart')
        deleted = call('YouTubePlugin/MyProfile/Delete', 'a', dict(ExpectedRevision=profile['Revision']))
        check('Owner profile revoked', deleted['State'] == 'Deleted')
        check('Mixed playlist revoked for both accounts', denied('a', 'a') and denied('b', 'b'))
        check('Public list still readable after revocation', allowed(normal, 'b', [public['VideoId']]))
        verify_import('Imported lists remain classified after revocation')
        check('No read via revoked source', denied('b', 'b', native_ids[0]))
        wave('Listing after revocation', ['playlists'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--linuxserver-4103', action='store_true', required=True)
    parser.add_argument('--videos', type=int, default=1500)
    parser.add_argument('--people', type=int, default=1000)
    parser.add_argument('--count', type=int, default=1057)
    parser.add_argument('--repeat', type=int, default=3)
    parser.add_argument('--restart', action='store_true')
    parser.add_argument('--privacy', action='store_true')
    parser.add_argument('--native-lists', action='store_true')
    parser.add_argument('--verify-after', action='store_true',
                        help='Check all memberships after timing to avoid priming the query cache')
    parser.add_argument('--heap-mib', type=int, choices=(384, 768), default=384)
    parser.add_argument('--updates', action='store_true',
                        help='Repeat the eight calls while Emby writes public video metadata')
    parser.add_argument('--image-updates', action='store_true',
                        help='Repeat the eight calls during image-only library writes')
    parser.add_argument('--membership-probe', action='store_true',
                        help='Test native playlist invalidation before a source becomes private')
    options = parser.parse_args()
    if options.membership_probe and (not options.privacy or options.count < 2):
        parser.error('Membership probe requires --privacy and two or more lists')
    if options.restart and options.repeat < 2:
        parser.error('Restart needs at least two measurements')
    if options.privacy and not options.count:
        parser.error('Privacy checks require at least one list')
    if not (248 <= options.videos <= 40000 and 0 <= options.people <= 65000
            and 0 <= options.count <= 1100 and options.repeat >= 1):
        parser.error('Invalid fixture size')
    if options.heap_mib != 384:
        run = server.run

        def with_heap(*args, data=None):
            if args[:2] == ('docker', 'create'):
                original = 'DOTNET_GCHeapHardLimit=0x18000000'
                if args.count(original) != 1:
                    raise RuntimeError('Unknown server heap configuration')
                limit = f'DOTNET_GCHeapHardLimit={hex(options.heap_mib * 1024 * 1024)}'
                args = tuple(limit if value == original else value for value in args)
            return run(*args, data=data)

        server.run = with_heap
    server.main(exercise=exercise, local_fixture_storage=True)
