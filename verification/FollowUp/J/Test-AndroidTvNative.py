"""Probe native MP4 delivery and HLS packaging on isolated Emby 4.10.3.

Only uses the generated fixture video. No YouTube traffic or physical client.
"""
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import time
import urllib.parse
import urllib.request
import uuid

spec = importlib.util.spec_from_file_location('home', Path(__file__).with_name('Test-HomeInventory.py'))
home = importlib.util.module_from_spec(spec)
spec.loader.exec_module(home)
server = home.server
check = home.check


def segments():
    # Separate media experiment. Run the pinned server's FFmpeg without
    # network access. Throttle the source to simulate real-time delivery.
    script = """
set -eu
ff() {
    LD_LIBRARY_PATH=/app/emby/lib:/app/emby/extra/lib bin/ffmpeg -nostdin -hide_banner -v error -xerror "$@"
}
ff -f lavfi -i testsrc2=size=1920x1080:rate=25:duration=10 -f lavfi -i anullsrc=r=48000:cl=stereo \
   -t 10 -c:v libx264 -threads 2 -preset ultrafast -g 50 -sc_threshold 0 -pix_fmt yuv420p \
   -c:a aac -movflags +faststart /tmp/sample.mp4
echo begin
ff -re -i /tmp/sample.mp4 -c copy -f hls -hls_time 2 -hls_list_size 0 -hls_flags temp_file \
   -hls_segment_filename /tmp/part%d.ts /tmp/index.m3u8 &
pid=$!
until test -s /tmp/index.m3u8; do kill -0 "$pid"; sleep 0.05; done
grep -q 'part0.ts' /tmp/index.m3u8
ff -i /tmp/part0.ts -map 0:v -map 0:a -f null -
test ! -e /tmp/part4.ts
echo decoded
wait "$pid"
grep -q '#EXT-X-ENDLIST' /tmp/index.m3u8
test "$(grep -c '^#EXTINF' /tmp/index.m3u8)" = 5
ff -i /tmp/index.m3u8 -map 0:v -map 0:a -f null -
echo complete
"""
    with subprocess.Popen(['docker', 'run', '--rm', '--network', 'none', '--cpus', '2',
                           '--tmpfs', '/tmp:size=192m', '--workdir', '/app/emby', '--entrypoint', '/bin/sh',
                           server.IMAGE, '-ec', script], stdout=subprocess.PIPE, text=True) as proc:
        events = {line.strip(): time.monotonic() for line in proc.stdout}
        check('Five HLS segments and full decode', proc.wait() == 0 and 'complete' in events)
    check('First 1080p segment decoded before end', events['begin'] < events['decoded'] < events['complete'])
    print('First segment decoded (s)', round(events['decoded'] - events['begin'], 2))
    print('All segments decoded (s)', round(events['complete'] - events['begin'], 2))


def exercise(fixture, users, call, request, read, restart, backup):
    base = f'http://127.0.0.1:{server.PORT}/emby/'
    headers = {'Authorization': f'MediaBrowser Client="AndroidTv",Device="TV",DeviceId="{uuid.uuid4().hex}",Version="2.5.14g"'}
    user = next(u for u in json.loads((fixture / 'client-state.json').read_text())['Users'] if u['Owner'] == 'a')

    def tv(path, body=None, **extra):
        data = json.dumps(body).encode() if body is not None else None
        h = {**headers, **extra}
        if body is not None:
            h['Content-Type'] = 'application/json'
        return urllib.request.urlopen(urllib.request.Request(base + path, data, h), timeout=25)

    with tv('Users/AuthenticateByName', dict(Username=user['Name'], Pw='')) as login:
        headers['X-Emby-Token'] = json.load(login)['AccessToken']

    def test(private, start_worker, save, ready, media, entries):
        start_worker()
        start = time.monotonic()
        save('a', 'a')
        video = ready('a')
        print('Synthetic upload to native item (s)', round(time.monotonic() - start, 3))
        with tv('Users/' + user['UserId'] + '/Items/' + video) as detail:
            item = json.load(detail)
        with tv('Items/' + video + '/PlaybackInfo?UserId=' + user['UserId'], dict(
                IsPlayback=True, EnableDirectPlay=True, EnableDirectStream=True, EnableTranscoding=False,
                DeviceProfile=dict(Name='AndroidTv', DirectPlayProfiles=[
                    dict(Type='Video', Container='mp4', VideoCodec='h264', AudioCodec='aac')]))) as info:
            source = json.load(info)['MediaSources'][0]
        check('No WebView handoff', not any('youtube.com' in (v.get('Path') or '').lower() for v in (item, source)))
        check('MP4 source', source['Container'] == 'mp4')
        check('Direct streaming offered', source.get('SupportsDirectStream') and not source.get('TranscodingUrl'))
        # AndroidTv uses the server offer, or builds the static URL itself.
        # Never print, persist or replay a session URL as another account.
        prefix = 'Videos/' + video + '/'
        query = urllib.parse.urlencode(dict(MediaSourceId=source['Id']))
        path = source.get('DirectStreamUrl') or prefix + 'stream.mp4?Static=true&' + query
        path = path.lstrip('/').removeprefix('emby/')
        check('Local video route', path.lower().startswith(prefix.lower()))
        start = time.monotonic()
        with tv(path) as response:
            data = response.read(4096)
            print('Ready item to first 4 KiB (ms)', round(1000 * (time.monotonic() - start)))
            data += response.read()
            check('Native media delivered', response.status == 200 and data[4:8] == b'ftyp')
        check('Unmodified fixture MP4', data == read('/config/data/D5Fixture01.mp4'))
        codecs = json.loads(subprocess.run(['ffprobe', '-v', 'error', '-show_entries', 'stream=codec_name',
            '-of', 'json', 'pipe:0'], input=data, capture_output=True, timeout=20, check=True).stdout)
        check('H.264 and AAC', {s['codec_name'] for s in codecs['streams']} == {'h264', 'aac'})
        subprocess.run(['ffmpeg', '-v', 'error', '-xerror', '-i', 'pipe:0', '-f', 'null', '-'],
                       input=data, timeout=20, check=True)
        with tv(prefix + 'original.mp4?' + query, Range='bytes=0-4095') as response:
            check('Original route', response.status == 206 and response.read() == data[:4096])
        with tv(path, Range='bytes=8192-12287') as response:
            check('Seek', response.status == 206 and response.read() == data[8192:12288])
        for actor in ('b', None):
            code, content = request(prefix + 'stream.mp4?Static=true&' + query, actor)
            check('Denied ' + str(actor), code in (401, 403, 404) and data[:1024] not in content)
        call('FollowUpD/RefreshRuntime', body=dict(Action='Stop'))

    server.exercise_jobs(fixture, users, call, request, read, restart, exercise=test)


if __name__ == '__main__':
    if sys.argv[1:] == ['--linuxserver-4103', '--segments']:
        segments()
        sys.exit(0)
    if sys.argv[1:] != ['--linuxserver-4103']:
        raise SystemExit('Pass --linuxserver-4103 for the isolated Docker fixture')
    server.JOBS = True
    server.main(exercise=exercise, local_fixture_storage=True)
