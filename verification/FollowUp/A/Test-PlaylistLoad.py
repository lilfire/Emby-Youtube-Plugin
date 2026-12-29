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
    call('YouTubePlugin/MyProfile', 'a', dict(ExpectedRevision=0, Channels=['UC' + 'a' * 22]))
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
    wave('Before lists, warmup', ['home','views'])
    wave('Before lists, tiles', rows)
    wave('Before lists, repeat', rows)
    batch = 'FollowUpA/PlaylistLoad'
    n = 0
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
    check('Owner can access own video', request('Users/' + users['a']['Id'] + '/Items/' + own['VideoId'],'a')[0] == 200)
    check('Other account cannot access private video', request(prefix + 'Items/' + own['VideoId'], 'b')[0] in (403,404))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--linuxserver-4103', action='store_true', required=True)
    parser.add_argument('--videos', type=int, default=1500)
    parser.add_argument('--people', type=int, default=1000)
    parser.add_argument('--count', type=int, default=1057)
    parser.add_argument('--repeat', type=int, default=3)
    parser.add_argument('--restart', action='store_true')
    options = parser.parse_args()
    if not 248 <= options.videos <= 40000 or not 0 <= options.count <= 1100 or options.repeat < 1:
        parser.error('Invalid fixture size')
    server.main(exercise=exercise, local_fixture_storage=True)
