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

    same = ('a',) * 6
    mixed = ('a', 'b') * 6
    wave('Prime', mixed)
    warm_same = wave('Warm, one user', same)
    warm_mixed = wave('Warm, two users', mixed)

    latency_checks = []

    def near_warm(label, elapsed, warm):
        threshold = max(2 * warm, warm + 2)
        passed = elapsed <= threshold
        latency_checks.append(passed)
        server.ROWS.append(dict(Check=label + ' duration near warm', Passed=passed,
                                Seconds=round(elapsed, 3), ThresholdSeconds=round(threshold, 3)))
        print(label, 'duration near warm', passed, flush=True)
        if not passed:
            log = fixture / 'data' / 'youtube-plugin.log'
            if log.exists():
                for row in log.read_text(encoding='utf-8', errors='replace').splitlines()[-1500:]:
                    if '[YT] Item-list gate ' in row and 'dto=GetHomeSections ' in row:
                        print(row.split('[YT] ', 1)[1], flush=True)

    call(load, body=dict(SourceId=source, WriteIntervalMs=1000))
    before = wait(lambda s: s['Writes'] >= 2, 'Concurrent native writes')
    check('Native writes active', before['Running'])
    try:
        near_warm('Writes, one user', wave('Writes, one user', same), warm_same)
        near_warm('Writes, two users', wave('Writes, two users', mixed), warm_mixed)
        after = wait(lambda s: s['Writes'] > before['Writes'], 'Writer progress after concurrent home calls', seconds=3)
        print('Writes', before['Writes'], after['Writes'], 'barrier', after['Barrier'], flush=True)
        check('Native writes continue during home calls', after['Writes'] > before['Writes'])
    finally:
        call(load, body={'Stop': True})
        wait(lambda s: not s['Running'], 'Mutation cleanup')

    restart()
    near_warm('Restart, two users', wave('Restart, two users', mixed), warm_mixed)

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
    revision = call('YouTubePlugin/MyProfile', 'a')['Revision']
    call('YouTubePlugin/MyProfile/Delete', 'a', dict(ExpectedRevision=revision))
    check('Revoked collection absent on next home call', home('a', revoked=True) and home('b', revoked=True))
    check('Revoked media denied on next call', request('Videos/' + published['a']['VideoId'] + '/stream.mp4?Static=true', 'a')[0] == 404)
    check('All timing controls near warm', all(latency_checks))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--linuxserver-4103', action='store_true', required=True)
    parser.add_argument('--people', type=int, default=60000, metavar='0..65000')
    parser.add_argument('--videos', type=int, default=40000, metavar='1..40000')
    parser.add_argument('--skip-scan', action='store_true')
    options = parser.parse_args()
    if not 0 <= options.people <= 65000 or not 1 <= options.videos <= 40000:
        parser.error('Video or person count outside the fixture limits.')
    if options.videos < (options.people + 999) // 1000:
        parser.error('Need one ordinary video per 1000 people.')
    server.main(exercise=exercise)
