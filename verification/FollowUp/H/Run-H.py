"""Exercise the bundled Emby web app, native routes and B client in disposable servers."""
import base64
import hashlib
import http.client
import importlib.util
import json
import os
from pathlib import Path
import shutil
import socket
import subprocess
import sys
import time
import urllib.parse
from urllib.request import Request, urlopen
import uuid

from playwright.sync_api import sync_playwright

sys.stdout.reconfigure(encoding='utf-8')
HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('server', HERE.parent / 'E/Native-Journal.py')
server = importlib.util.module_from_spec(spec)
spec.loader.exec_module(server)
server.HERE = HERE
server.NAME = 'emby-h-' + uuid.uuid4().hex[:12]
server.VOLUME = server.NAME + '-private'
server.JOBS = True
GOOGLE = '--google' in sys.argv
server.PORT = 18307 if GOOGLE else 18305 if server.WINDOWS else 18303
BASE = f'http://127.0.0.1:{server.PORT}/emby/'
check = server.check
PROFILE = 'YouTubePlugin/MyProfile'
JOB = 'YouTubePlugin/MyJob'
MEASUREMENTS = {}


def prepare(work, fixture, configure):
    scripts = prepare_server(work, fixture, configure)
    config = fixture / ('data/plugins' if server.WINDOWS else 'plugins') / 'configurations/Emby.YouTubePlugin.xml'
    settings = server.ET.parse(config)
    root = settings.getroot()
    tools = '/config/personal-tools/'
    if server.WINDOWS:
        common = Path(server.run('git', 'rev-parse', '--path-format=absolute', '--git-common-dir').decode().strip()).parent
        tools = str(common / 'verification/PersonalChannels/bin/media-tools') + '/'
    ffmpeg = shutil.which('ffmpeg') if server.WINDOWS else tools + 'ffmpeg'
    for key, value in dict(PersonalYouTubeAlphaEnabled='true',
                           PersonalYouTubeDownloaderPath=tools + ('yt-dlp.exe' if server.WINDOWS else 'yt-dlp'),
                           PersonalYouTubeNodePath='C:/Program Files/nodejs/node.exe' if server.WINDOWS else tools + 'node',
                           PersonalYouTubeFfmpegPath=ffmpeg,
                           PersonalYouTubeMaxVideos=1, PersonalYouTubeMaxVideoBytes=160 << 20,
                           PersonalYouTubeMaxCollectionBytes=160 << 20,
                           PersonalYouTubeMaxStorageBytes=512 << 20).items():
        root.find(key).text = str(value)
    settings.write(config, encoding='utf-8', xml_declaration=True)
    return scripts


def wait(fn, label, seconds=45):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        result = fn()
        if result:
            return result
        time.sleep(.25)
    raise AssertionError(label)


def web_login(page, info, owner):
    page.goto(BASE + 'web/index.html#!/startup/manuallogin.html?serverId=' + info['Id'])
    name = page.locator('form input[type=text]:visible').first
    name.fill('native-privacy-fixture-' + owner)
    name.locator('xpath=ancestor::form').locator('button[type=submit]').click()
    page.wait_for_function('''id => window.ApiClient && ApiClient.getCurrentUserId() === id
                           && !location.hash.includes('login')''', arg=info['uid'])


def sections(users, call, request, ids, roots, titles, phase):
    for owner, actor in users.items():
        visible = owner in ids and (owner == 'b' or phase == 'Active')
        forbidden = {key for key in ids if key != owner or not visible}
        prefix = 'Users/' + actor['Id'] + '/'
        def home_ready():
            status, body = request(prefix + 'HomeSections?displayMode=mobile,desktop', owner)
            if status == 404 and phase != 'Active':
                name = phase + 'Home404'
                MEASUREMENTS[name] = MEASUREMENTS.get(name, 0) + 1
                return None
            check(phase + ' ' + owner + ' home available', status == 200)
            return json.loads(body)
        home = wait(home_ready, 'Home after ' + phase)
        keys = {section['Id'] for section in home}
        check(phase + ' ' + owner + ' home sources', all(
            ('latestmedia_' + root in keys) == (key == owner and visible) for key, root in roots.items()))
        if not GOOGLE:
            for key in forbidden:
                check(phase + ' ' + owner + ' home excludes private name ' + key,
                      'YouTube ' + users[key]['generation'] not in json.dumps(home))
        for section in ('smalllibrarytiles', 'resume', 'resumeaudio', 'onnow'):
            path = prefix + 'Sections/' + section + '/Items'
            result = call(path + '?Limit=100', owner)
            items = result['Items']
            check(phase + ' ' + owner + ' ' + section + ' filtered count and references',
                  result['TotalRecordCount'] == len(items) and all(
                    str(item['Id']) not in (ids[key], roots[key]) and item['Name'] != titles[key]
                    for item in items for key in forbidden))
            if section == 'smalllibrarytiles':
                tiles = [str(item['Id']) for item in items]
                check(phase + ' ' + owner + ' tiles', (roots.get(owner) in tiles) == visible)
                if phase == 'Active':
                    for index in (0, 1, len(tiles)):
                        page = call(path + f'?StartIndex={index}&Limit=1', owner)
                        check(owner + ' tile page ' + str(index), page['TotalRecordCount'] == len(tiles)
                              and [str(x['Id']) for x in page['Items']] == tiles)
                    MEASUREMENTS[owner + 'Tiles'] = len(tiles)
        for key, root in roots.items():
            path = prefix + 'Sections/latestmedia_' + root + '/Items?Limit=12'
            status, data = request(path, owner)
            if key == owner and visible:
                result = json.loads(data)
                check(owner + ' latest own', status == 200 and result['TotalRecordCount'] == 1
                      and [str(x['Id']) for x in result['Items']] == [ids[owner]])
                page = call(path + '&StartIndex=1', owner)
                check(owner + ' latest next page', page['TotalRecordCount'] == 0 and not page['Items'])
            else:
                check(phase + ' ' + owner + ' latest denied ' + key, status == 404)


def download(fixture, users, call, request, video):
    client = HERE.parent / 'B/DownloadClient.py'
    cache = fixture.parent / 'client-cache'
    cmd = [sys.executable, str(client), '--cache', str(cache)]
    device = 'h-sync-' + uuid.uuid4().hex
    process = subprocess.Popen(cmd + ['--server', BASE, '--username', 'native-privacy-fixture-a',
                               '--source', video, '--device-id', device], stdout=subprocess.PIPE,
                               env=dict(os.environ, EMBY_DOWNLOAD_PASSWORD=''))
    try:
        wait(lambda: (cache / 'download.json').exists() or process.poll() is not None, 'Sync queue')
        if process.poll() is None:
            task = next(t for t in call('ScheduledTasks') if t['Key'] == 'SyncPrepare')
            if task['State'] != 'Running':
                call('ScheduledTasks/Running/' + task['Id'], body={})
        result = json.loads(process.communicate(timeout=135)[0])
        print('Sync', result, flush=True)
        check('B client original and acknowledgement', process.returncode == 0 and result['ReportedTransferred']
              and result['SHA256'] == hashlib.sha256(users['a']['bytes']).hexdigest().upper())
        MEASUREMENTS['SyncBytes'] = result['Bytes']
        item = json.loads((cache / 'download.json').read_text())['ItemId']
        check('Foreign Sync file denied', request('Sync/JobItems/' + item + '/File', 'b')[0] in (401,403,404))
        check('Foreign Sync acknowledgement denied', request('Sync/JobItems/' + item + '/Transferred', 'b', {})[0] in (401,403,404))
        return cmd, item
    finally:
        if process.poll() is None:
            process.kill()
            process.wait()


def revoke_transfer(users, call, video):
    # D's observer reads the production position while the client's TCP window is full.
    observer = 'FollowUpD/TransferProgress'
    call(observer, body={'ItemId': int(video)})
    source = users['a']['bytes']
    conn = http.client.HTTPConnection('127.0.0.1', server.PORT, timeout=30)
    conn.connect()
    conn.sock.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 4096)
    try:
        conn.request('GET', '/emby/Videos/' + video + '/original.mp4',
                     headers={'X-Emby-Token': users['a']['Token']})
        response = conn.getresponse()
        prefix = response.read(128)
        check('Active owner stream', response.status == 200 and prefix == source[:128])
        def position():
            readers = call(observer)['Readers']
            return next((r['Position'] for r in readers if r['Alive'] and r['Position']), None)
        offset = wait(position, 'Active D reader')
        check('Reader inside source', 0 < offset < len(source))
        revision = call(PROFILE, 'a')['Revision']
        call(PROFILE + '/Delete', 'a', dict(ExpectedRevision=revision))
        received = bytearray(prefix)
        try:
            while data := response.read(65536):
                received.extend(data)
        except (ConnectionResetError, http.client.IncompleteRead) as error:
            received.extend(getattr(error, 'partial', b''))
        check('Revoked stream stops at valid prefix', 128 <= len(received) < len(source)
              and received == source[:len(received)])
        MEASUREMENTS['Transfer'] = dict(AtRevocation=offset, Received=len(received), Source=len(source))
    finally:
        conn.close()


def exercise(fixture, users, call, request, read, restart, backup):
    state = json.loads((fixture / 'client-state.json').read_text())
    info = call('System/Info/Public')
    check('Native version', info['Version'] == server.version_for_image(server.IMAGE))
    ids, roots, titles = {}, {}, {}
    for owner in users:
        uid = users[owner]['Id']
        policy = call('Users/' + uid)['Policy']
        policy['EnableContentDownloading'] = policy['EnableAllFolders'] = True
        call('Users/' + uid + '/Policy', body=policy)
        policy = call('Users/' + uid)['Policy']
        check(owner + ' native folders and download enabled', policy['EnableAllFolders'] and policy['EnableContentDownloading'])
    check('Live catalog worker', call('YouTubePlugin/PersonalServerStatus')['WorkerRunning'])
    if GOOGLE:
        call(PROFILE, 'a', dict(ExpectedRevision=0, Channels=['UCVHFbqXqoYvEWM1Ddxl0QDg'],
                                ApiKey=os.environ['G_GOOGLE_KEY_A']))
        def published():
            job = call(JOB, 'a')
            if job['State'] in ('Failed', 'Cancelled'):
                raise RuntimeError('Live job: ' + str(job.get('ErrorCode')))
            return job if job['State'] == 'Ready' else None
        job = wait(published, 'Google publication', 180)
        roots['a'] = str(job['LibraryId'])
        items = call('Items?Recursive=true&IncludeItemTypes=Video&ParentId=' + roots['a'], 'a')['Items']
        check('Real Google publication', len(items) == 1)
        ids['a'] = str(items[0]['Id'])
        titles['a'] = items[0]['Name']
        MEASUREMENTS['GoogleDurationTicks'] = items[0]['RunTimeTicks']
    else:
        for lib in state['Libraries']:
            owner = lib['Owner']
            call(PROFILE, owner, dict(ExpectedRevision=0, Channels=['UC' + owner*22]))
            wait(lambda: call(JOB, owner)['State'] == 'WaitingForSettings', 'Empty worker settled', 25)
            source = str(fixture / 'data/data') if server.WINDOWS else '/config/data'
            source += '/PrivateNativeVideo_' + owner + '_client.mp4'
            args = ['-hide_banner', '-loglevel', 'error', '-f', 'lavfi', '-i',
                    'color=c=' + ('blue' if owner == 'a' else 'red') + ':s=320x180:r=15:d=120', '-f', 'lavfi', '-i',
                    'sine=frequency=440:duration=120', '-f', 'lavfi', '-i', 'sine=frequency=660:duration=120',
                    '-map', '0:v', '-map', '1:a', '-map', '2:a', '-metadata:s:a:0', 'language=eng',
                    '-metadata:s:a:1', 'language=nor', '-c:v', 'libx264', '-preset', 'ultrafast',
                    '-threads', '2', '-c:a', 'aac', '-movflags', '+faststart', source]
            native_ffmpeg = '/app/emby/bin/ffmpeg' if server.LINUXSERVER else '/bin/ffmpeg'
            server.run(*(['ffmpeg'] if server.WINDOWS else ['docker', 'exec', server.NAME, native_ffmpeg]), *args)
            published = call('FollowUpB/Publish', body=dict(OwnerUserId=users[owner]['Id'],
                Source=source, VideoId='HFixture' + owner.upper() + '01'))
            ids[owner], roots[owner] = published['VideoId'], published['RootId']
            titles[owner] = published['Name']
            users[owner]['generation'] = published['Generation']
            users[owner]['bytes'] = read(published['VideoPath'])
            check(owner + ' private binding', published['ContentProofRecorded'])
    for owner, video in ids.items():
        foreign = 'b' if owner == 'a' else 'a'
        path = 'Users/' + users[owner]['Id'] + '/Items/' + video
        detail = call(path, owner)
        check(owner + ' own detail and foreign denial', detail['Name'] == titles[owner] and request(path, foreign)[0] == 404)
        media = 'Videos/' + video + '/stream.mp4?Static=true'
        check(owner + ' foreign media', request(media, foreign)[0] == 404)
        if not GOOGLE:
            check(owner + ' published bytes', len(users[owner]['bytes']) > 1000)
        if not GOOGLE:
            png = server.run('ffmpeg', '-hide_banner', '-loglevel', 'error', '-f', 'lavfi', '-i',
                             'color=c=' + ('blue' if owner == 'a' else 'red') + ':s=160x90',
                             '-frames:v', '1', '-f', 'image2pipe', '-vcodec', 'png', '-')
            # The native image upload uses a base64 body, not a JSON object.
            admin = json.loads((fixture / 'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
            image = 'Items/' + video + '/Images/Primary'
            upload = Request(BASE + image, data=base64.b64encode(png), headers={
                'X-Emby-Token': admin, 'Content-Type': 'image/png',
                'Authorization': 'MediaBrowser Client="H",Device="Isolated",DeviceId="h-image",Version="1"'})
            with urlopen(upload, timeout=30) as response:
                check(owner + ' native upload', response.status in (200, 204))
            for query in ('', '?MaxWidth=80&MaxHeight=45&Format=png'):
                status, imagebytes = request(image + query, owner)
                check(owner + ' image ' + (query or 'original'), status == 200 and imagebytes.startswith(b'\x89PNG')
                      and request(image + query, foreign)[0] == request(image + query, None)[0] == 404)
    sections(users, call, request, ids, roots, titles, 'Active')
    with sync_playwright() as p:
        browser = p.chromium.launch(channel='msedge', headless=True)
        MEASUREMENTS['Edge'] = browser.version
        page = browser.new_page(viewport={'width':1280,'height':900})
        page.set_default_timeout(30000)
        images, streams = {}, []
        def response(r):
            url = urllib.parse.urlsplit(r.url)
            if '/Images/Primary' in url.path:
                for owner, video in ids.items():
                    if '/Items/' + video + '/' in url.path:
                        images[owner] = r
            if url.path.lower().endswith('/original.mp4'):
                streams.append(r.status)
        page.on('response', response)

        def open_detail(owner):
            page.goto(BASE + 'web/index.html#!/item?id=' + ids[owner] + '&serverId=' + info['Id'])

        def login(owner):
            web_login(page, dict(info, uid=users[owner]['Id']), owner)
            page.wait_for_function('title => document.body.innerText.includes(title)', arg=titles[owner])
            text = page.locator('body').inner_text()
            other = 'b' if owner == 'a' else 'a'
            check(owner + ' web home', titles[owner] in text and (other not in titles or titles[other] not in text))
            if not GOOGLE:
                check(owner + ' web tiles', users[owner]['generation'] in text and users[other]['generation'] not in text)
            open_detail(owner)
            page.locator('.btnMainPlay:visible').first.wait_for()
            check(owner + ' web detail', titles[owner] in page.locator('body').inner_text())

        def play(owner):
            previous = len(streams)
            start = time.monotonic()
            page.locator('.btnMainPlay:visible').first.click()
            page.wait_for_function('''() => {
                const v = document.querySelector("video");
                return v && v.currentTime > 0.5 && v.readyState >= 2 && v.videoWidth > 0 && !v.error;
            }''', timeout=150000)
            frame = page.evaluate('''() => {
                const v = document.querySelector("video");
                return {Time: v.currentTime, Frames: v.getVideoPlaybackQuality().totalVideoFrames,
                        Width: v.videoWidth, Height: v.videoHeight, Duration: v.duration};
            }''')
            check(owner + ' web playback', frame['Frames'] > 0 and 206 in streams[previous:])
            frame['StartupSeconds'] = round(time.monotonic() - start, 2)
            MEASUREMENTS[owner + 'Playback'] = frame
            print('Frame', frame, flush=True)

        login('a')
        if GOOGLE:
            play('a')
            browser.close()
            return
        check('Two audio tracks', all(s in page.locator('body').inner_text() for s in ('English AAC', 'Norwegian AAC')))
        page.wait_for_timeout(1200)
        image = images['a']
        headers = image.request.all_headers()
        query = urllib.parse.parse_qs(urllib.parse.urlsplit(image.url).query)
        check('Unauthenticated web thumbnail 404', image.status == 404 and 'authorization' not in headers
              and 'x-emby-token' not in headers and 'cookie' not in headers
              and not any(k.lower() in ('api_key','x-emby-token') for k in query))
        rendered = page.evaluate('''async url => {
            const response = await fetch(url, {headers: {'X-Emby-Token': ApiClient.accessToken()}});
            const image = new Image();
            image.src = URL.createObjectURL(await response.blob());
            document.body.append(image);
            await image.decode();
            const canvas = document.createElement('canvas');
            const ctx = canvas.getContext('2d');
            ctx.drawImage(image, 0, 0, 1, 1);
            const pixel = [...ctx.getImageData(0, 0, 1, 1).data];
            URL.revokeObjectURL(image.src);
            image.remove();
            return [response.status, image.naturalWidth, image.naturalHeight, ...pixel];
        }''', image.url)
        MEASUREMENTS['AuthenticatedImage'] = rendered
        check('Same URL authenticated and rendered blue', rendered[0] == 200 and rendered[1] > 0 and rendered[3] < rendered[5])
        play('a')
        page.keyboard.press('Space')
        page.wait_for_function('document.querySelector("video").paused')
        before = page.evaluate('document.querySelector("video").currentTime')
        page.keyboard.press('ArrowRight')
        page.wait_for_function('t => document.querySelector("video").currentTime > t + 1', arg=before)
        page.keyboard.press('Space')
        page.wait_for_function('!document.querySelector("video").paused')
        page.wait_for_timeout(1300)
        position = page.evaluate('document.querySelector("video").currentTime')
        check('Pause seek resume', position > before + 2)
        MEASUREMENTS['Seek'] = [before, position]
        page.mouse.move(620, 680)
        page.locator('.headerBackButton:visible').first.click()
        path = 'Users/' + users['a']['Id'] + '/Items/' + ids['a']
        def saved():
            ticks = call(path, 'a')['UserData'].get('PlaybackPositionTicks', 0)
            return ticks if ticks > 50000000 else None
        wait(saved, 'Playback saved', 25)
        browser.close()
        time.sleep(3)
        saved_ticks = saved()
        MEASUREMENTS['SavedTicks'] = saved_ticks
        restart()
        restored = saved()
        print('Position', saved_ticks, restored, flush=True)
        check('Position persisted across server restart', restored == saved_ticks and restored is not None)
        resume = call('Users/' + users['a']['Id'] + '/Sections/resume/Items?Limit=12', 'a')
        check('Resume contains A', any(str(i['Id']) == ids['a'] for i in resume['Items']))
        browser = p.chromium.launch(channel='msedge', headless=True)
        page = browser.new_page(viewport={'width':1280,'height':900})
        page.set_default_timeout(30000)
        page.on('response', response)
        login('a')
        page.goto(BASE + 'web/index.html#!/configurationpage?name=YouTubePersonalSettings-alpha1')
        page.locator('.ytPersonalSave:visible:enabled').wait_for()
        check('Web personal settings', page.locator('#ytPersonalChannels:visible').input_value() == 'UC' + 22*'a'
              and not page.locator('#ytPersonalApiKey:visible').input_value())
        open_detail('a')
        page.locator('.btnResume:visible').first.click()
        page.wait_for_function('t => document.querySelector("video")?.currentTime >= t - 1', arg=saved_ticks / 10000000)
        MEASUREMENTS['RestartPosition'] = page.evaluate('document.querySelector("video").currentTime')
        check('Web resumed after browser and server restart', abs(MEASUREMENTS['RestartPosition'] - saved_ticks / 10000000) < 4)
        page.mouse.move(620, 680)
        page.locator('.headerBackButton:visible').first.click()
        old_page = page
        page = browser.new_page(viewport={'width':1280,'height':900})
        page.set_default_timeout(30000)
        page.on('response', response)
        login('b')
        play('b')
        page.mouse.move(620, 680)
        page.locator('.headerBackButton:visible').first.click()
        open_detail('a')
        page.get_by_text('Item not found.', exact=True).first.wait_for()
        check('Web rejected A detail for B', not page.locator('.btnMainPlay:visible').count())
        cmd, item = download(fixture, users, call, request, ids['a'])
        revoke_transfer(users, call, ids['a'])
        check('Profile deletion persisted', call(PROFILE, 'a')['State'] == 'Deleted')
        wait(lambda: call(JOB, 'a')['State'] == 'Deleted', 'Cleanup worker settled', 30)
        page = old_page
        open_detail('a')
        page.reload()
        page.get_by_text('Item not found.', exact=True).first.wait_for()
        check('Web rejected old detail for A', not page.locator('.btnMainPlay:visible').count())
        browser.close()
    for owner in users:
        for route in (path, 'Videos/' + ids['a'] + '/original.mp4', 'Items/' + ids['a'] + '/Images/Primary',
                      'Sync/JobItems/' + item + '/File'):
            check(owner + ' old ' + route.split('/')[-1], request(route, owner)[0] in (401,403,404))
    check('B still plays', request('Videos/' + ids['b'] + '/original.mp4', 'b')[0] == 200)
    sections(users, call, request, ids, roots, titles, 'Deleted')
    offline = json.loads(server.run(*cmd, '--offline'))
    check('Offline client retained own copy', offline['Verified'] and offline['Bytes'] == MEASUREMENTS['SyncBytes'])
    restart()
    sections(users, call, request, ids, roots, titles, 'Restarted')
    check('Sync still denied after restart', request('Sync/JobItems/' + item + '/File', 'a')[0] in (401,403,404))


if __name__ == '__main__':
    if GOOGLE and (server.WINDOWS or not os.environ.get('G_GOOGLE_KEY_A')):
        sys.exit('The Google run needs Docker and G_GOOGLE_KEY_A.')
    prepare_server = server.prepare
    server.prepare = prepare
    server.main(exercise=exercise)
    result = json.loads((HERE / 'bin' / (server.NAME + '.json')).read_text())
    result['Measurements'] = MEASUREMENTS
    result['Google'] = GOOGLE
    result['SourceBase'] = server.run('git', 'rev-parse', 'HEAD').decode().strip()
    result['Changes'] = {name: server.digest(server.ROOT / name)
                         for name in ('src/Emby/Discovery/PersonalYouTubeItemListGate.cs', 'src/Plugin/PluginEntryPoint.cs')}
    result['RunnerSHA256'] = server.digest(Path(__file__))
    assert result['Completed'] and result['FixtureGone'] and result['ContainerGone'] and result['PluginUnchanged']
    assert result.get('VolumeGone', True) and all(r['Passed'] for r in result['Observations'])
    result.pop('Container')
    name = 'GOOGLE' if GOOGLE else result['Platform'].upper()
    if server.LINUXSERVER:
        name += '-4103'
    (HERE / 'bin' / (name + '.json')).write_text(json.dumps(result, indent=2) + '\n')
