"""Owner-only metadata on the actual Emby YouTube root, simulated Google transport."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
import importlib.util
import json
from pathlib import Path
import sys
import time
import urllib.error
import urllib.request
import uuid

spec = importlib.util.spec_from_file_location('home', Path(__file__).with_name('Test-HomeInventory.py'))
home = importlib.util.module_from_spec(spec)
spec.loader.exec_module(home)
check = home.check
runtime = 'FollowUpD/RefreshRuntime'


def browser(fixture, root, video):
    # Only the local Emby fixture is reachable. Stop at the iframe API call.
    from urllib.parse import urlparse
    from playwright.sync_api import sync_playwright
    origin = 'http://127.0.0.1:' + str(home.server.PORT)
    user = next(account['Name'] for account in json.loads((fixture / 'client-state.json').read_text())['Users']
                if account['Owner'] == 'a')
    images, play, iframe = [], [], []

    def local_only(route):
        url = route.request.url
        if url.startswith(origin + '/'):
            return route.continue_()
        if urlparse(url).hostname == 'www.youtube.com' and urlparse(url).path == '/iframe_api':
            iframe.append(True)
        route.abort()

    def observe(response):
        path = urlparse(response.url).path
        if path.endswith('/Items/' + video + '/Images/Primary'):
            images.append(response.status)
        if path.endswith('/Items/' + video + '/PlaybackInfo'):
            play.append(response.status)

    with sync_playwright() as runner:
        edge = runner.chromium.launch(channel='msedge', headless=True,
            args=['--host-resolver-rules=MAP * ~NOTFOUND,EXCLUDE 127.0.0.1'])
        try:
            context = edge.new_context()
            context.route('**/*', local_only)
            page = context.new_page()
            page.set_default_timeout(15000)
            page.on('response', observe)
            page.goto(origin + '/web/index.html#!/home')
            page.get_by_text(user, exact=True).first.click()
            page.wait_for_url('**/index.html#!/home**')
            page.get_by_text('My Media', exact=True).first.wait_for()
            page.goto(origin + '/web/index.html#!/list/list.html?parentId=' + root)
            page.get_by_text('Catalog a', exact=True).first.click()
            page.get_by_text('Remote PRemotea002', exact=True).first.click()
            for expected in (False, True):
                with page.expect_response(lambda r: '/PlayedItems/' + video in r.url) as change:
                    page.locator('.btnPlaystate:visible').first.click()
                check('Web toggles played to ' + str(expected), change.value.status == 200
                      and change.value.json()['Played'] == expected)
            page.locator('button.btnMainPlay:visible').first.click()
            deadline = time.monotonic() + 10
            while not iframe and time.monotonic() < deadline:
                page.wait_for_timeout(100)
            check('Web thumbnail loads in owner session', bool(images) and set(images) == {200})
            check('Web plays through YouTube', bool(play) and set(play) == {200} and bool(iframe))
        finally:
            edge.close()


def image_path(item, tag):
    return (f'Items/{item}/Images/Primary?Accept=webp&Quality=100'
            f'&EnableImageEnhancers=true&MaxHeight=960&Tag={tag}')


def tv_image(path):
    # Separate image loader. No Emby headers, no browser cookies.
    try:
        with urllib.request.urlopen(f'http://127.0.0.1:{home.server.PORT}/emby/' + path, timeout=15) as response:
            check('Private PNG', response.headers.get_content_type() == 'image/png'
                  and 'no-store' in response.headers.get('Cache-Control', '') and response.read().startswith(b'\x89PNG'))
            return response.status
    except urllib.error.HTTPError as error:
        return error.code


def android_tv(fixture, root, folder, vid, owner, request, call):
    # AndroidTv 2.5.14g passes everything after "v=" in BaseItemDto.Path
    # to loadVideo. The media source alone cannot correct a malformed ID.
    base = f'http://127.0.0.1:{home.server.PORT}/emby/'
    headers = {'Authorization': f'MediaBrowser Client="AndroidTv",Device="TV",DeviceId="{uuid.uuid4().hex}",Version="2.5.14g"',
               'Content-Type': 'application/json'}

    def tv(path, body=None):
        data = json.dumps(body).encode() if body is not None else None
        with urllib.request.urlopen(urllib.request.Request(base + path, data, headers), timeout=25) as response:
            return json.load(response)

    user = next(u['Name'] for u in json.loads((fixture / 'client-state.json').read_text())['Users'] if u['Owner'] == 'a')
    headers['X-Emby-Token'] = tv('Users/AuthenticateByName', dict(Username=user, Pw=''))['AccessToken']
    items = f'Users/{owner}/Items'
    public = json.loads((fixture / 'client-state.json').read_text())['Libraries'][0]
    legacy = call(home.load, body=dict(SourceId=int(public['VideoId']), ChannelStage=4))
    shared = legacy['Id']
    clean = 'https://www.youtube.com/watch?v=JSharedTv01'
    original = clean + '&playsinline=1&enablejsapi=1'
    detail = items + '/' + shared
    check('Pre-existing shared path', call(detail, 'a')['Path'] == original)
    for label, query in [('list', 'ParentId=' + legacy['Parent']), ('queue', 'Ids=' + shared)]:
        rows = tv(items + '?' + query + '&Fields=Path,MediaSources')['Items']
        row = next(x for x in rows if x['Id'] == shared)
        check('Shared TV ' + label, row['Path'] == clean and
              all(s['Path'] == clean and not s.get('IsRemote') for s in row.get('MediaSources', [])))
    row = tv(detail)
    check('Shared TV detail', row['Path'] == clean and
          all(s['Path'] == clean and not s.get('IsRemote') for s in row.get('MediaSources', [])))
    for body in (None, dict(StartTimeTicks=120000000, IsPlayback=True)):
        info = tv(f'Items/{shared}/PlaybackInfo?UserId={owner}', body)
        check('Shared TV playback ' + ('GET' if body is None else 'POST'),
              info['MediaSources'][0]['Path'] == clean and not info['MediaSources'][0].get('IsRemote'))
    check('Shared Web path unchanged', call(detail, 'a')['Path'] == original)
    channel = next(x for x in tv(items + '?ParentId=' + root)['Items'] if x['Id'] == folder)
    tag = channel['ImageTags']['Primary']
    path = image_path(folder, tag)
    check('TV folder image without cookie', tag != folder and headers['X-Emby-Token'] not in tag and tv_image(path) == 200)
    check('Foreign credentials cannot use TV tag', request(path, 'b')[0] == 404)
    check('TV image tag cannot select another image', tv_image(image_path(vid, tag)) == 404)
    check('TV image tag cannot select another type', tv_image(path.replace('/Primary', '/Thumb')) == 404)
    check('Tampered TV image tag', tv_image(image_path(folder, tag[:-1] + ('0' if tag[-1] != '0' else '1'))) == 404)
    check('Bare folder ID is not a grant', tv_image(image_path(folder, folder)) == 404)
    row = next(v for v in tv(items + '?ParentId=' + folder)['Items'] if v['Id'] == vid)
    expected = 'https://www.youtube.com/watch?v=PRemotea002'
    for name, item in [('list', row), ('detail', tv(items + '/' + vid)), ('queue', tv(items + '?Ids=' + vid)['Items'][0])]:
        check('Android TV video ID in ' + name, item['Path'] == expected and item['MediaSources'][0]['Path'] == expected)
        check('TV video image in ' + name, tv_image(image_path(vid, item['ImageTags']['Primary'])) == 200)
    for body in (None, dict(StartTimeTicks=120000000, IsPlayback=True)):
        source = tv(f'Items/{vid}/PlaybackInfo?UserId={owner}', body)['MediaSources'][0]
        check('Android TV direct play ' + ('GET' if body is None else 'POST'),
              source['Path'] == expected and source['Protocol'] == 'Http' and source['SupportsDirectPlay']
              and not source.get('IsRemote') and not source.get('RequiredHttpHeaders')
              and not source.get('SupportsDirectStream') and not source.get('SupportsTranscoding'))
    return path


def exercise(fixture, users, call, request, read, restart, backup):
    def start(server, extra=False):
        call(runtime, body=dict(Action='StartRemote', SyntheticServerKey=server, IncludeExtraVideo=extra))

    def wait(owner, state='Ready'):
        deadline = time.monotonic() + 15
        while time.monotonic() < deadline:
            job = call('YouTubePlugin/MyJob', owner)
            if job['State'] == state:
                return job
            if job['State'] == 'Failed':
                raise AssertionError(job.get('ErrorCode'))
            time.sleep(.1)
        raise TimeoutError(state)

    def save(owner, **extra):
        return call('YouTubePlugin/MyProfile', owner, dict(
            ExpectedRevision=call('YouTubePlugin/MyProfile', owner)['Revision'],
            Channels=['UC' + owner * 22], **extra))

    def prefix(owner):
        return 'Users/' + users[owner]['Id'] + '/Items'

    def browse(owner, parent, start=0, size=100):
        return call(prefix(owner) + '?ParentId=' + str(parent) +
                    '&SortBy=SortName&SortOrder=Ascending&Limit=' + str(size) + '&StartIndex=' + str(start), owner)

    def root(owner):
        result = call('Channels?UserId=' + users[owner]['Id'], owner)
        return next(item['Id'] for item in result['Items'] if item['Name'] == 'YouTube')

    start(False)
    saved = save('a')
    check('Waiting for a key', wait('a', 'WaitingForSettings')['TotalVideos'] == 0)
    call(runtime, body=dict(Action='Stop'))
    restart()
    start(True)
    job = wait('a')
    check('Fifty remote videos, no library', job['TotalVideos'] == 50 and not job.get('LibraryId'))
    a, b = root('a'), root('b')
    profile = call('YouTubePlugin/MyProfile', 'a')
    check('Per-channel limit without video budget', profile['Limits']['VideosPerChannel'] == 50
          and set(profile['Limits']) == {'VideosPerChannel', 'ShortsDisabled'})
    check('No key copied into profile', profile['HasServerApiKey'] and not profile['HasApiKey'])
    rows = browse('a', a)
    check('Owner sees their folder', any(f['Name'] == 'Catalog a' for f in rows['Items']))
    folder = next(f['Id'] for f in rows['Items'] if f['Name'] == 'Catalog a')
    check('Foreign view clean', 'Catalog a' not in json.dumps(browse('b', b)))
    videos = browse('a', folder)
    check('50 distinct after privacy and embed filters', videos['TotalRecordCount'] == 50 and
          len({item['Id'] for item in videos['Items']}) == 50)
    page = browse('a', folder, 47, 3)
    check('Paging', page['TotalRecordCount'] == 50 and len(page['Items']) == 3
          and page['Items'][-1]['Name'].endswith('051'))
    video = videos['Items'][0]
    vid = video['Id']
    check('Folder detail', call(prefix('a') + '/' + folder, 'a')['ChildCount'] == 50)
    detail = call(prefix('a') + '/' + vid, 'a')
    check('Detail and duration', detail['RunTimeTicks'] == 3193 * 10000000 and
          detail['Path'].startswith('https://www.youtube.com/watch?v=PRemotea002&'))

    def mark(item, method='POST', viewer='a', subject='a', denied=False):
        path = 'Users/' + users[subject]['Id'] + '/PlayedItems/' + item
        expected = method == 'POST'
        if method == 'alias':
            path, method = path + '/Delete', 'POST'
        code, body = request(path, viewer, method=method)
        if denied:
            check('Reject invalid mark', code in (401, 403, 404) and b'PRemote' not in body)
            return
        check('PlayedItems ' + method + ' HTTP ' + str(code), code == 200)
        data = json.loads(body)
        check('Mark returns user data', data['ItemId'] == item and data['Played'] == expected)

    def played(item):
        return call(prefix('a') + '/' + item, 'a')['UserData']['Played']

    def filtered(parent, query):
        return call(prefix('a') + '?ParentId=' + parent + '&' + query, 'a')

    mark(vid)
    check('Single mark leaves channel open', played(vid) and not played(folder))
    check('Filter before paging', filtered(folder, 'IsPlayed=false&Limit=1')['TotalRecordCount'] == 49
          and [v['Id'] for v in filtered(folder, 'Filters=IsPlayed')['Items']] == [vid])
    mark(vid, 'DELETE', 'b', 'b', True)
    mark(vid, 'DELETE', 'a', 'b', True)
    mark(folder, viewer=None, denied=True)
    check('No changes on denied writes', played(vid) and not played(folder))
    batch = {item['Id'] for item in videos['Items'][1:7]}
    with ThreadPoolExecutor(max_workers=6) as pool:
        list(pool.map(mark, batch))
    check('Simultaneous marks preserved', {v['Id'] for v in filtered(folder, 'IsPlayed=true')['Items']}
          == batch | {vid})
    mark(folder)
    check('Channel marks all displayed videos', played(folder) and
          all(item['UserData']['Played'] for item in browse('a', folder)['Items']))
    check('Hide watched channel', folder not in {f['Id'] for f in filtered(a, 'IsPlayed=false')['Items']}
          and folder in {f['Id'] for f in filtered(a, 'Filters=IsPlayed')['Items']})
    mark(vid, 'alias')
    check('Unwatch reopens channel', not played(vid) and not played(folder) and
          folder in {f['Id'] for f in filtered(a, 'Filters=IsUnplayed')['Items']})
    mark(vid)
    check('Last video closes channel', played(folder))
    call(runtime, body=dict(Action='Stop'))
    restart()
    start(True, extra=True)
    wait('a')
    browse('a', a)
    check('Personal marks survive restart', played(vid) and
          filtered(folder, 'IsPlayed=true')['TotalRecordCount'] == 50)
    check('New video reopens channel', not played(folder) and
          filtered(folder, 'IsPlayed=false')['TotalRecordCount'] == 1)
    mark(folder, 'DELETE')
    check('Channel clears all videos', not played(folder) and
          not any(item['UserData']['Played'] for item in browse('a', folder)['Items']))
    mark(vid)
    image = 'Items/' + vid + '/Images/Primary?tag=' + vid
    check('Owner image', request(image, 'a')[0] == 200)
    play = 'Items/' + vid + '/PlaybackInfo'
    tv_path = android_tv(fixture, a, folder, vid, users['a']['Id'], request, call)
    check('TV did not mutate browser item', call(prefix('a') + '/' + vid, 'a')['Path'] == detail['Path'])
    for body in (None, {}):
        info = call(play + '?UserId=' + users['a']['Id'], 'a', body)
        source = info['MediaSources'][0]
        check('Direct remote playback ' + str(body is None), source['Path'] == detail['Path'] and
              source['SupportsDirectPlay'] and not source.get('SupportsTranscoding') and source['IsRemote'])
    for name, path, viewer in [
            ('wrong subject', prefix('a') + '?ParentId=' + folder, 'b'),
            ('foreign folder', prefix('b') + '?ParentId=' + folder, 'b'),
            ('foreign item', prefix('b') + '/' + vid, 'b'),
            ('foreign image', image, 'b'), ('anonymous image', image, None),
            ('foreign playback', play, 'b'), ('anonymous playback', play, None)]:
        status, data = request(path, viewer)
        check(name, status in (401, 403, 404) and b'PRemote' not in data)
    if '--web' in sys.argv:
        browser(fixture, a, vid)
    save('b', ApiKey='fixture-personal')
    wait('b')
    check('B has own channel', 'Catalog b' in json.dumps(browse('b', b)) and 'Catalog b' not in json.dumps(browse('a', a)))
    for owner, key in [('a', 'fixture-server-key'), ('b', 'fixture-personal')]:
        calls = [row for row in call(runtime)['CatalogCalls'] if row['Channel'] == 'UC' + owner * 22]
        check('Only selected key ' + owner, len(calls) > 0 and
              all(c['KeySHA256'] == hashlib.sha256(key.encode()).hexdigest().upper() for c in calls))
    cleared = save('b', ClearApiKey=True)
    check('Personal key cleared', not cleared['HasApiKey'] and cleared['HasServerApiKey'])
    wait('b')
    check('Server key after clear', call(runtime)['CatalogCalls'][-1]['KeySHA256'] ==
          hashlib.sha256(b'fixture-server-key').hexdigest().upper())
    call('YouTubePlugin/MyProfile/Delete', 'a', dict(ExpectedRevision=saved['Revision']))
    check('Retired TV image tag rejected', tv_image(tv_path) == 404)
    mark(vid, denied=True)
    check('Retired links rejected', request(play, 'a')[0] in (401, 403, 404))
    check('Removed immediately', 'Catalog a' not in json.dumps(browse('a', a)))
    call(runtime, body=dict(Action='Stop'))


if __name__ == '__main__':
    if sys.argv[1:] not in (['--linuxserver-4103'], ['--linuxserver-4103', '--web']):
        raise SystemExit('Pass --linuxserver-4103 for the isolated Docker fixture')
    home.server.JOBS = True
    home.server.main(exercise=exercise, local_fixture_storage=True)
