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
    check('Synthetic catalog', loaded['People'] == options.people and loaded['Videos'] == options.videos)
    prefix = 'Users/' + users['b']['Id'] + '/'
    fields = '&Fields=BasicSyncInfo,CanDelete,CanDownload,PrimaryImageAspectRatio'
    page = 'Sections/latestmedia_' + public['LibraryId'] + '/Items?Limit=12' + fields
    paths = dict(home='HomeSections?displayMode=mobile,desktop', views='Views',
        playlists='Items?Fields=PrimaryImageAspectRatio&Recursive=true&IncludeItemTypes=Playlist',
        boxsets='Items?Fields=PrimaryImageAspectRatio&Recursive=true&IncludeItemTypes=BoxSet',
        items='Items?Limit=12&Recursive=true' + fields, row=page)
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
                visible = sum(item.get('Name','').startswith('List bench ') for item in items)
                print('Synthetic playlists visible to second account', visible, flush=True)
                valid &= visible == n - restricted
            valid = not ids.intersection([own['VideoId'], own['RootId'], 'latestmedia_' + own['RootId']])
            if route == 'home':
                valid &= 'latestmedia_' + public['LibraryId'] in ids
            if route in ('views', 'items', 'row'):
                valid &= bool(ids)
        return route, status, ms, valid

    def wave(label, routes):
        call(lists.probe, body={})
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

    rows = ['playlists', 'boxsets', 'items', 'items', 'row', 'row', 'row', 'row']
    n = restricted = 0
    wave('Before lists, warmup', ['home','views'])
    wave('Before lists, tiles', rows)
    wave('Before lists, repeat', rows)
    batch = 'FollowUpA/PlaylistLoad'
    while n < options.count:
        size = min(options.count - n, 80)
        stored = call(batch, body=dict(Source=source, Count=size))
        n += size
        if stored['Count'] != n:
            raise AssertionError(('Stored count', stored['Count'], n))
        print('Stored', n, flush=True)
    report = call(batch, body=dict(Source=source))
    print('Native membership', report, flush=True)
    check('Playlist scale', report['Count'] == n and report['Links'] == min(n,851)+2*n)
    check('All fixture members returned in groups', report['GroupMatches'])
    if n == 1057:
        check('Full membership sample', report['UniqueSources'] == 248 and report['Links'] == 2965)
    for index in range(options.repeat):
        if index > 0 and options.restart and index == options.repeat-1:
            restart()
        wave('Home and views ' + str(index+1), ['home','views'])
        wave('Eight tiles ' + str(index+1), rows)
    final = call(batch, body=dict(Source=source))
    print('After load', final, flush=True)
    check('All synthetic lists and memberships still present', report == final)
    check('Owner can access own video', request('Users/' + users['a']['Id'] + '/Items/' + own['VideoId'],'a')[0] == 200)
    check('Other account cannot access private video', request(prefix + 'Items/' + own['VideoId'], 'b')[0] in (403,404))
    if options.privacy:
        marked = call(batch, body=dict(Source=source, MarkForOwner=users['a']['Id']))
        print('First classification', marked, flush=True)
        check('Only the imported source starts classified', marked['MemberClassified']
              and marked['Affected'] > 0 and marked['TotalClassified'] == 0)
        restricted = marked['Affected']
        # Trigger discovery via a list request before any direct item lookups.
        wave('Classify imported lists', ['playlists'])
        def verify_import(label):
            observed = call(batch, body=dict(Source=source))
            print('Imported lists', label, observed, 'target count', marked['Affected'], flush=True)
            check(label, observed['MemberClassified'] and observed['GroupMatches']
                  and observed['Count'] == n and observed['Links'] == report['Links']
                  and observed['Classified'] == observed['TotalClassified'] == marked['Affected'])
        verify_import('Exactly the affected imported lists are classified')
        def create(name, ids):
            return call('Playlists', 'a', dict(Name=name, UserId=users['a']['Id'],
                Ids=','.join(ids), MediaType='Video', IsPublic=True))['Id']
        normal = create('Ordinary control', [public['VideoId']])
        mixed = create('Personal control', [own['VideoId'], public['VideoId']])
        time.sleep(1)
        def contents(pid, actor, claim):
            return request('Playlists/' + pid + '/Items?UserId=' + users[claim]['Id'], actor)
        def allowed(pid, actor, expected):
            status, raw = contents(pid, actor, actor)
            return status == 200 and {item['Id'] for item in json.loads(raw)['Items']} == set(expected)
        def denied(actor, claim):
            status, raw = contents(mixed, actor, claim)
            return status in (401, 403, 404) and own['Generation'].encode() not in raw and b'"Items"' not in raw
        def controls(label):
            check(label + ' public members for both users',
                  all(allowed(normal, actor, [public['VideoId']]) for actor in ('a', 'b')))
            check(label + ' owner reads mixed members', allowed(mixed, 'a', [own['VideoId'], public['VideoId']]))
            check(label + ' foreign, forged and anonymous denied',
                  denied('b', 'b') and denied('b', 'a') and denied(None, 'a'))
            check(label + ' no foreign listing', mixed not in
                  {item['Id'] for item in call(prefix + paths['playlists'], 'b')['Items']})
        controls('Before restart')
        verify_import('Imported classifications persist after creating playlists')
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
    options = parser.parse_args()
    if options.privacy and not options.count:
        parser.error('Privacy checks require at least one list')
    if not 248 <= options.videos <= 40000 or not 0 <= options.count <= 1100 or options.repeat < 1:
        parser.error('Invalid fixture size')
    server.main(exercise=exercise, local_fixture_storage=True)
