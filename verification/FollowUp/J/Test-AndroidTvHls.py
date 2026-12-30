"""Exercise personal TV playback across devices and users on a local Emby server.

Synthetic catalog, resolver and two indexed MP4 files. No external traffic.
"""
import importlib.util
import json
from pathlib import Path
import re
import socket
import subprocess
import sys
import time
import urllib.parse
import urllib.error
import urllib.request
import uuid
from websockets.sync.client import connect

spec = importlib.util.spec_from_file_location('home', Path(__file__).with_name('Test-HomeInventory.py'))
home = importlib.util.module_from_spec(spec)
spec.loader.exec_module(home)
server, check = home.server, home.check
runtime = 'FollowUpD/RefreshRuntime'


def exercise(fixture, users, call, request, read, restart, backup):
    tools = fixture / 'personal-tools'
    resolver = tools / 'mock-resolver'
    resolver.write_bytes(b'''#!/bin/sh
set -eu
for last in "$@"; do :; done
case "$last" in
    https://www.youtube.com/watch?v=PRemotea002|https://www.youtube.com/watch?v=PRemoteb002|https://www.youtube.com/watch?v=JSharedTv01) ;;
    *) exit 1 ;;
esac
echo called >> /config/personal-tools/count
echo 'https://fixture.googlevideo.com/videoplayback?video'
echo 'https://fixture.googlevideo.com/videoplayback?audio'
''')
    subprocess.run(['docker', 'exec', '-e', 'LD_LIBRARY_PATH=', server.NAME, 'chmod', '755',
                    '/config/personal-tools/mock-resolver'], check=True)
    subprocess.run(['ffmpeg', '-nostdin', '-v', 'error', '-i', str(fixture / 'data/D5Fixture01.mp4'),
        '-map', '0:v', '-c:v', 'libx264', '-g', '50', '-sc_threshold', '0', '-movflags',
        '+empty_moov+default_base_moof+frag_keyframe+global_sidx', str(tools / 'v.mp4'),
        '-map', '0:a', '-c:a', 'copy', '-frag_duration', '2000000', '-movflags',
        '+empty_moov+default_base_moof+global_sidx', str(tools / 'a.mp4')], check=True)

    call(runtime, body=dict(Action='StartRemoteTv', SyntheticServerKey=True))
    saved = call('YouTubePlugin/MyProfile', 'a', dict(ExpectedRevision=0, Channels=['UC' + 'a' * 22]))
    call('YouTubePlugin/MyProfile', 'b', dict(ExpectedRevision=0, Channels=['UC' + 'b' * 22]))
    deadline = time.monotonic() + 20
    while any(call('YouTubePlugin/MyJob', account)['State'] != 'Ready' for account in ('a', 'b')):
        if time.monotonic() >= deadline:
            raise TimeoutError('catalog')
        time.sleep(.1)
    owner = users['a']['Id']
    root = next(v['Id'] for v in call('Channels?UserId=' + owner, 'a')['Items'] if v['Name'] == 'YouTube')
    prefix = 'Users/' + owner + '/Items'
    folder = next(x['Id'] for x in call(prefix + '?ParentId=' + root, 'a')['Items'] if x['Name'] == 'Catalog a')
    video = next(x for x in call(prefix + '?ParentId=' + folder, 'a')['Items'] if x['Name'].endswith('002'))
    vid = video['Id']
    base = f'http://127.0.0.1:{server.PORT}/emby/'
    names = {u['Owner']: u['Name'] for u in json.loads((fixture / 'client-state.json').read_text())['Users']}

    def login(account, app, version):
        headers = {'Authorization': f'MediaBrowser Client="{app}",Device="TV",DeviceId="{uuid.uuid4().hex}",Version="{version}"',
                   'Content-Type': 'application/json'}

        def client(path, body=None):
            data = json.dumps(body).encode() if body is not None else None
            with urllib.request.urlopen(urllib.request.Request(base + path, data, headers), timeout=25) as response:
                return json.loads(response.read() or b'{}')

        headers['X-Emby-Token'] = client('Users/AuthenticateByName', dict(Username=names[account], Pw=''))['AccessToken']
        return client

    tv = login('a', 'AndroidTv', '2.5.14g')
    other = login('a', 'AndroidTv', '2.5.03g')
    lg = login('b', 'Emby for LG', '1.0.51')
    mobile = login('a', 'Emby for Android', '3.5.81')
    check('Mobile keeps standard player', 'youtube.com' in mobile(prefix + '/' + vid)['Path'])
    def selector(label, source):
        streams = source['MediaStreams']
        check('Android TV track titles ' + label, {s['Type'] for s in streams} == {'Video', 'Audio'}
              and all(s.get('DisplayTitle', '').strip() for s in streams)
              and any(s['Type'] == 'Audio' and s['Index'] == source.get('DefaultAudioStreamIndex') for s in streams))

    for label, row in [('list', next(x for x in tv(prefix + '?ParentId=' + folder)['Items'] if x['Id'] == vid)),
                       ('detail', tv(prefix + '/' + vid)), ('queue', tv(prefix + '?Ids=' + vid)['Items'][0])]:
        check('TV native ' + label, row['Path'].endswith('.m3u8') and 'youtube.com' not in row['Path'])
        selector(label, row['MediaSources'][0])
    play = 'Items/' + vid + '/PlaybackInfo?UserId=' + owner
    check('Browser still embeds', 'www.youtube.com' in call(play, 'a')['MediaSources'][0]['Path'])

    def open_tv():
        info = tv(play, dict(IsPlayback=True, EnableDirectStream=True))
        source = info['MediaSources'][0]
        selector('playback', source)
        check('TV direct stream', source['SupportsDirectStream'] and not source.get('SupportsDirectPlay')
              and 'youtube.com' not in source['Path'] and source['DirectStreamUrl'].startswith('/YouTubePlugin/'))
        return info['PlaySessionId'], source['DirectStreamUrl'].lstrip('/')

    def fetch(path):
        code, data = request(path, None)
        if code != 200:
            raise AssertionError(path.split('?')[0].split('/')[-1] + ' HTTP ' + str(code))
        return data

    session, path = open_tv()
    check('Lazy resolver', not (tools / 'count').exists())
    no_auth = path.split('?')[0]
    for actor in ('a', 'b', None):
        check('Other device, user or anonymous rejected ' + str(actor), request(no_auth, actor)[0] in (401, 403, 404))
    master = fetch(path).decode()
    check('Local HLS master', 'avc1.' in master and 'mp4a.40.2' in master and 'googlevideo' not in master)
    parts = {}
    for track in ('v', 'a'):
        ref = re.search(track + r'\.m3u8[^"\n]+', master).group()
        playlist = fetch(urllib.parse.urljoin(path, ref)).decode()
        check('VOD ' + track, '#EXT-X-ENDLIST' in playlist and 'googlevideo' not in playlist)
        parts[track] = [urllib.parse.urljoin(path, s) for s in re.findall(track + r'-[^"\n]+', playlist)]
        check('Seek ' + track, len(parts[track]) >= 5 and b'moof' in fetch(parts[track][3])[:40])
    check('Invalid segment denied', request(parts['v'][1].replace('v-0.', 'v-99999.'), None)[0] == 404)
    def decode(seek, master, no_auth):
        # Feed the local-only URL through stdin, keeping credentials out of process arguments.
        cmd = ['ffmpeg', '-nostdin', '-loglevel', 'error', '-xerror', '-protocol_whitelist', 'pipe,http,tcp,crypto',
               '-f', 'hls', '-i', 'pipe:0', '-ss', str(seek), '-map', '0:v:0', '-map', '0:a:0', '-f', 'null', '-']
        value = master.replace('v.m3u8?', base + no_auth.replace('index.m3u8', 'v.m3u8?')).replace(
            'a.m3u8?', base + no_auth.replace('index.m3u8', 'a.m3u8?'))
        proc = subprocess.run(cmd, input=value.encode(), capture_output=True, timeout=30)
        check('Decode audio and video ' + str(seek), proc.returncode == 0)
    decode(0, master, no_auth)
    check('Single resolution', (tools / 'count').read_text().splitlines() == ['called'])
    public = json.loads((fixture / 'client-state.json').read_text())['Libraries'][0]
    seeded = call(home.load, body=dict(SourceId=int(public['VideoId']), ChannelStage=5))
    shared = seeded['Id']
    detail = prefix + '/' + shared
    shared_play = 'Items/' + shared + '/PlaybackInfo?UserId=' + owner
    for label, row in [('list', next(x for x in tv(prefix + '?ParentId=' + seeded['Parent'] + '&Fields=Path,MediaSources')['Items']
                                     if x['Id'] == shared)),
                       ('detail', tv(detail)), ('queue', tv(prefix + '?Ids=' + shared + '&Fields=Path,MediaSources')['Items'][0])]:
        check('Shared TV ' + label, row['Path'].endswith('.m3u8') and row['MediaSources'][0]['Path'] == row['Path'])
        selector('shared ' + label, row['MediaSources'][0])
    queue_source_id = row['MediaSources'][0]['Id']
    for body in (None, dict(IsPlayback=True, EnableDirectStream=True, MediaSourceId=queue_source_id)):
        info = tv(shared_play, body)
        source = info['MediaSources'][0]
        check('Shared TV playback ' + ('GET' if body is None else 'POST'),
              source['Path'].endswith('.m3u8') and source['SupportsDirectStream'] and not source.get('SupportsDirectPlay'))
        selector('shared playback', source)
    check('Shared web unchanged', 'youtube.com' in call(detail, 'a')['Path'])
    check('Shared mobile unchanged', 'youtube.com' in mobile(detail)['Path'])
    check('Shared LG', lg('Users/' + users['b']['Id'] + '/Items/' + shared)['Path'].endswith('.m3u8'))
    check('Shared lazy resolver', (tools / 'count').read_text().splitlines() == ['called'])
    stream = source['DirectStreamUrl'].lstrip('/')
    shared_master = fetch(stream)
    check('Shared master', shared_master.startswith(b'#EXTM3U'))
    decode(1, shared_master.decode(), stream.split('?')[0])
    for actor in ('a', 'b', None):
        check('Shared rejects unrelated login ' + str(actor), request(stream.split('?')[0], actor)[0] in (401, 403, 404))
    report = dict(ItemId=shared, MediaSourceId=source['Id'], PlaySessionId=info['PlaySessionId'],
                  PositionTicks=1000000, PlayMethod='DirectStream', CanSeek=True)
    def playing(item):
        return [s for s in call('Sessions') if (s.get('NowPlayingItem') or {}).get('Id') == item]
    tv('Sessions/Playing', report)
    check('Shared session playing', len(playing(shared)) == 1 and not playing(shared)[0]['PlayState'].get('IsPaused'))
    check('Native studio present', bool(playing(shared)[0]['NowPlayingItem'].get('Studios')))
    # EMBi authenticates via the request header. The WebSocket snapshot has
    # no personal user grant, so references to studio indexes are restricted.
    with connect(f'ws://127.0.0.1:{server.PORT}/embywebsocket?DeviceId=embi-fixture',
                 additional_headers={'X-Emby-Token': users['a']['Token']}, open_timeout=5) as socket_client:
        socket_client.send(json.dumps(dict(MessageType='SessionsStart', Data='0,1500')))
        while True:
            message = json.loads(socket_client.recv(timeout=6))
            if message.get('MessageType') == 'Sessions':
                break
        observed = [s for s in message['Data'] if (s.get('NowPlayingItem') or {}).get('Id') == shared]
        check('EMBi sees shared playback without studio', len(observed) == 1
              and not observed[0]['PlayState'].get('IsPaused') and not observed[0]['NowPlayingItem'].get('Studios'))
    tv('Sessions/Playing/Progress', dict(report, IsPaused=True, EventName='Pause'))
    check('Shared session paused', playing(shared)[0]['PlayState']['IsPaused'])
    tv('Sessions/Playing/Progress', dict(report, IsPaused=False, EventName='Unpause'))
    check('Shared session resumed', not playing(shared)[0]['PlayState'].get('IsPaused'))
    tv('Sessions/Playing/Stopped', report)
    check('Shared session stopped', not playing(shared) and request(stream, None)[0] in (401, 403, 404))
    check('Personal session independent', fetch(path).startswith(b'#EXTM3U'))
    personal = dict(report, ItemId=vid, MediaSourceId=vid, PlaySessionId=session)
    tv('Sessions/Playing', personal)
    active = playing(vid)
    check('Personal session playing', len(active) == 1 and not active[0]['PlayState'].get('IsPaused'))
    check('Personal title private', active[0]['NowPlayingItem']['Name'] == 'YouTube'
          and 'PRemote' not in json.dumps(active) and 'api_key' not in json.dumps(active))
    tv('Sessions/Playing/Progress', dict(personal, IsPaused=True, EventName='Pause'))
    check('Personal session paused', playing(vid)[0]['PlayState']['IsPaused'])
    tv('Sessions/Playing/Progress', dict(personal, IsPaused=False, EventName='Unpause'))
    check('Personal session resumed', not playing(vid)[0]['PlayState'].get('IsPaused'))
    # Multiple devices can play independently. A fresh login on another
    # terminal cannot re-use the first session, even for the same owner.
    second = other(play, dict(IsPlayback=True))['MediaSources'][0]
    selector('second Android TV', second)
    second_path = second['DirectStreamUrl'].lstrip('/')
    owner_b = users['b']['Id']
    prefix_b = 'Users/' + owner_b + '/Items'
    folders = lg(prefix_b + '?ParentId=' + root)['Items']
    check('Other profile isolated', all(f['Name'] != 'Catalog a' for f in folders))
    folder_b = next(f['Id'] for f in folders if f['Name'] == 'Catalog b')
    video_b = next(v for v in lg(prefix_b + '?ParentId=' + folder_b)['Items'] if v['Name'].endswith('002'))
    check('LG uses native source', video_b['Path'].endswith('.m3u8'))
    lg_play = 'Items/' + video_b['Id'] + '/PlaybackInfo?UserId=' + owner_b
    source_b = lg(lg_play, dict(IsPlayback=True))['MediaSources'][0]
    selector('LG', source_b)
    lg_path = source_b['DirectStreamUrl'].lstrip('/')
    for label, client, stream in [('second TV', other, second_path), ('LG', lg, lg_path)]:
        check('Independent playlist ' + label, fetch(stream).startswith(b'#EXTM3U'))
        try:
            client(no_auth)
        except urllib.error.HTTPError as err:
            check('Reject session reuse ' + label, err.code in (401, 403, 404))
        else:
            raise AssertionError('Unexpected access ' + label)
    for app in ['Emby for Android TV', 'Emby Android TV', 'Emby for webOS', 'Emby for Fire TV']:
        check(app, login('a', app, '1')(prefix + '/' + vid)['Path'].endswith('.m3u8'))
    tv('Sessions/Playing/Stopped', dict(ItemId=vid, MediaSourceId=vid, PlaySessionId=session, PositionTicks=1000000))
    check('Personal session stopped', not playing(vid))
    check('Stop revokes segments', request(parts['v'][1], None)[0] in (401, 403, 404))
    check('Other TV continues', fetch(second_path).startswith(b'#EXTM3U'))
    # A large last fragment and a tiny TCP receive window keep a real server
    # writer blocked while the owner deletes the personal profile.
    file = tools / 'v.mp4'
    original = file.read_bytes()
    data = bytearray(original)
    index = data.index(b'sidx') - 4
    end = index + int.from_bytes(data[index:index+4], 'big')
    size = int.from_bytes(data[end-12:end-8], 'big') + 9 * 1024 * 1024
    data[end-12:end-8] = size.to_bytes(4, 'big')
    file.write_bytes(data + bytes(9 * 1024 * 1024))
    session, path = open_tv()
    fetch(path)
    last = urllib.parse.urljoin(path, parts['v'][-1].split('/')[-1])
    with socket.socket() as client:
        client.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 8192)
        client.settimeout(10)
        client.connect(('127.0.0.1', server.PORT))
        client.sendall(('GET /emby/' + last + ' HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n').encode())
        first = client.recv(4096)
        check('Slow read started', b'200 OK' in first)
        time.sleep(.4)
        start = time.monotonic()
        call('YouTubePlugin/MyProfile/Delete', 'a', dict(ExpectedRevision=saved['Revision']))
        check('Deletion not blocked by reader', time.monotonic() - start < 4)
        time.sleep(.4)
        received = len(first)
        try:
            while chunk := client.recv(65536):
                received += len(chunk)
        except ConnectionResetError:
            pass
        check('Slow read revoked before EOF', received < size)
    check('Profile revokes playback', request(path, None)[0] in (401, 403, 404))
    check('Profile revokes second TV', request(second_path, None)[0] in (401, 403, 404))
    check('LG owner still authorized', fetch(lg_path).startswith(b'#EXTM3U'))
    check('Shared channel without personal profile', fetch(tv(shared_play, dict(IsPlayback=True))[
        'MediaSources'][0]['DirectStreamUrl'].lstrip('/')).startswith(b'#EXTM3U'))
    call(runtime, body=dict(Action='Stop'))


if __name__ == '__main__':
    if sys.argv[1:] != ['--linuxserver-4103']:
        raise SystemExit('Pass --linuxserver-4103 for the isolated Docker fixture')
    server.JOBS = True
    server.main(exercise=exercise, local_fixture_storage=True)
