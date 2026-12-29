"""Chapter A. Real LinuxServer Emby, synthetic catalog, no production account or media."""
import argparse
import concurrent.futures
import importlib.util
import json
from pathlib import Path
import shutil
import socket
import time
import uuid
import xml.etree.ElementTree as ET

here = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('server', here.parent / 'E/Native-Journal.py')
server = importlib.util.module_from_spec(spec)
spec.loader.exec_module(server)
server.HERE = here
server.NAME = 'emby-a-lists-' + uuid.uuid4().hex[:12]
server.VOLUME = server.NAME + '-private'
with socket.socket() as listener:
    listener.bind(('127.0.0.1', 0))
    server.PORT = listener.getsockname()[1]
check = server.check
prepare = server.prepare


def setup(work, fixture, configure):
    scripts = prepare(work, fixture, configure)
    extension = here / 'Fixture/bin/Release/net6.0/FollowUpBFixture.dll'
    shutil.copyfile(extension, fixture / 'plugins' / extension.name)
    # A configured, empty channel has no setup message and needs no API calls.
    path = fixture / 'plugins/configurations/Emby.YouTubePlugin.xml'
    config = ET.parse(path)
    for key, value in dict(ApiKey='synthetic-unused', SavedItems='', WatchLaterPlaylist='',
                           ShowTrending='false', ShowCategories='false').items():
        item = config.getroot().find(key)
        if item is None:
            item = ET.SubElement(config.getroot(), key)
        item.text = value
    config.write(path, encoding='utf-8', xml_declaration=True)
    return scripts


server.prepare = setup
load = 'FollowUpD/InventoryLoad'
probe = 'FollowUpA/ListProbe'


def exercise(fixture, users, call, request, read, restart, backup):
    state = json.loads((fixture / 'client-state.json').read_text())
    public, small = (next(row for row in state['Libraries'] if row['Owner'] == o) for o in 'ab')
    uid = users['b']['Id']
    prefix = 'Users/' + uid + '/'
    source = int(public['VideoId'])
    call('YouTubePlugin/MyProfile', 'a', dict(ExpectedRevision=0, Channels=['UC' + 'a' * 22]))
    own = call('FollowUpB/Publish', body=dict(OwnerUserId=users['a']['Id'],
        Source=public['Folder'] + '/PrivateNativeVideo_a_client.mp4', VideoId='JHomeTestA1'))
    check('Private owner fixture', own['ContentProofRecorded'])
    call(load, body=dict(SourceId=int(own['VideoId']), LinkFixturePerson=True))
    call(probe, body={})

    def sample(label, paths, actor='b', expected=None):
        def fetch(route):
            started = time.monotonic()
            try:
                status, data = request(paths[route], actor)
            except TimeoutError:
                return dict(Route=route, HTTP=0, Ms=round((time.monotonic()-started)*1000), Valid=False)
            elapsed = round((time.monotonic()-started)*1000, 1)
            safe = status == 200 and (actor == 'a' or own['Generation'].encode() not in data)
            parsed = json.loads(data) if safe else {}
            items = parsed.get('Items', []) if isinstance(parsed, dict) else parsed
            total = parsed.get('TotalRecordCount') if isinstance(parsed, dict) else None
            if expected is not None:
                safe = safe and total == expected and len(items) == expected
            if actor == 'b':
                safe = safe and not any(str(i.get('Id')) in [own['RootId'], own['VideoId']]
                                        for i in items if isinstance(i, dict))
            return dict(Route=route, HTTP=status, Ms=elapsed, Count=len(items), Total=total, Valid=safe)

        call(probe, body={})
        with concurrent.futures.ThreadPoolExecutor(max_workers=len(paths)) as pool:
            rows = list(pool.map(fetch, paths))
        timings = call(probe, body={}).get('Rows', [])
        good = all(r['Valid'] for r in rows)
        server.ROWS.append(dict(Check=label, Passed=good, HTTP=rows, Timing=timings))
        print(label, [(r['Route'], r['HTTP'], r['Ms'], r.get('Count')) for r in rows],
              [(t['Route'], t['PrepareMs'], t['NativeMs'], t['FinalMs'], t['Excluded']) for t in timings], flush=True)
        return good

    if options.pages:
        from SectionPages import pages
        return pages(server, users, call, request, own, public, state)
    initial = call('Users/' + uid)['Policy']
    allowed = next(lib['Guid'] for lib in call('Library/VirtualFolders/Query')['Items'] if lib['Name'] == small['Name'])
    root = next(i['Id'] for i in call('Channels?UserId=' + uid, 'b')['Items'] if i['Name'] == 'YouTube')
    url = prefix + 'Items?ParentId=' + root + '&Limit=150'
    check('YouTube root initially empty', call(url, 'b')['TotalRecordCount'] == 0)
    all_ok = [sample('Empty before seeding', {'root': url}, expected=0)]

    def wait(predicate, timeout=1200):
        end = time.monotonic() + timeout
        while time.monotonic() < end:
            status = call(load)
            if status.get('Error'):
                raise RuntimeError(status['Error'])
            if predicate(status):
                return status
            time.sleep(.3)
        raise TimeoutError('native catalog')

    def filters(folder, label):
        paths = {route: route + '?UserId=' + uid + '&ParentId=' + folder +
                 '&Recursive=true&SortBy=SortName&SortOrder=Ascending&EnableImages=false&Limit=1'
                 for route in ('Items/Prefixes', 'Genres', 'Studios', 'Tags', 'OfficialRatings', 'Containers', 'Years')}
        all_ok.append(sample(label, paths))

    def seed(stage):
        return call(load, body=dict(SourceId=source, ChannelStage=stage))['Ids']

    seed(1)
    ids = seed(2)
    call(load, body=dict(SourceId=source, People=options.people, Videos=options.videos))
    started = wait(lambda s: s['Videos'] > 0 or s['People'] > 0 or not s['Running'])
    check('First filter batch overlaps native writes', started['Running'])
    filters(ids['Direct'], 'Channel filters during initial load')
    result = wait(lambda s: not s['Running'])
    check('Native scale', result['People'] == options.people and result['Videos'] == options.videos)
    seed(3)
    filters(ids['Direct'], 'Channel filters after initial load')
    for folders, tags in [(False, False), (True, False), (False, True), (True, True)]:
        label = 'Folders=' + str(folders) + ', tags=' + str(tags)
        policy = dict(initial, EnableAllFolders=not folders, EnabledFolders=[allowed] if folders else [],
                      BlockedTags=['A blocked'] if tags else [])
        call('Users/' + uid + '/Policy', body=policy)
        actual = call('Users/' + uid)['Policy']
        check(label + ' policy persisted', actual['EnableAllFolders'] == (not folders)
              and (not folders or actual.get('EnabledFolders') == [allowed])
              and bool(actual.get('BlockedTags')) == tags)
        all_ok.append(sample(label + ' channel index', {'channels': 'Channels?UserId=' + uid}))
        for i in range(3):
            all_ok.append(sample(label + ' empty root ' + str(i+1), {'root': url}, expected=0))
        if folders:
            result = call(prefix + 'Items?ParentId=' + small['LibraryId'] + '&Recursive=true&Limit=5', 'b')
            check(label + ' allowed folder', small['VideoId'] in {i['Id'] for i in result['Items']})
    call('Users/' + uid + '/Policy', body=initial)
    check('Owner still sees private collection', request('Users/' + users['a']['Id'] +
          '/Items/' + own['VideoId'], 'a')[0] == 200)
    check('Foreign user cannot read private item', request(prefix + 'Items/' + own['VideoId'], 'b')[0] in (403, 404))
    check('All measured responses valid', all(all_ok))
    roots = [row for row in server.ROWS if ' empty root ' in row['Check']]
    samples = [[t for t in row['Timing'] if t['Route'] == 'GetItems'] for row in roots]
    check('Timing split for every policy and repetition', len(samples) == 12
          and all(len(ts) == 1 and ts[0]['DeliveryMs'] >= 0 for ts in samples))
    if options.people >= 1000:
        check('Empty channel does not expand the person index into SQL IDs',
              all(ts[0]['Excluded'] < options.people for ts in samples))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--linuxserver-4103', action='store_true', required=True)
    parser.add_argument('--people', type=int, default=1000)
    parser.add_argument('--videos', type=int, default=1500)
    parser.add_argument('--pages', action='store_true')
    options = parser.parse_args()
    server.main(exercise=exercise, local_fixture_storage=True)
