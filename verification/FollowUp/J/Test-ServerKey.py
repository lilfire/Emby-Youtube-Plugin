"""Personal key selection on isolated Emby, with simulated Google and local test media."""
import hashlib
import importlib.util
import json
from pathlib import Path
import sys
import time

spec = importlib.util.spec_from_file_location('home', Path(__file__).with_name('Test-HomeInventory.py'))
home = importlib.util.module_from_spec(spec)
spec.loader.exec_module(home)
check = home.check
runtime = 'FollowUpD/RefreshRuntime'


def exercise(fixture, users, call, request, read, restart, backup):
    def start(server_key):
        call(runtime, body=dict(Action='Start', SyntheticServerKey=server_key,
             Downloader='/config/personal-tools/yt-dlp', Ffmpeg='/config/personal-tools/ffmpeg',
             Node='/config/personal-tools/node'))

    def save(owner, **extra):
        profile = call('YouTubePlugin/MyProfile', owner)
        return call('YouTubePlugin/MyProfile', owner, dict(ExpectedRevision=profile['Revision'],
                    Channels=['UC' + owner * 22], **extra))

    def wait(owner, state='Ready'):
        deadline = time.monotonic() + 80
        while time.monotonic() < deadline:
            job = call('YouTubePlugin/MyJob', owner)
            if job['State'] == state:
                return job
            if job['State'] == 'Failed':
                raise AssertionError(job.get('ErrorCode'))
            time.sleep(.25)
        raise TimeoutError(state)

    def expect_key(owner, key, count):
        calls = [r for r in call(runtime)['CatalogCalls'] if r['Channel'] == 'UC' + owner * 22]
        digest = hashlib.sha256(key.encode()).hexdigest().upper()
        check('Correct credential for both calls ' + owner, len(calls) == count
              and all(r['KeySHA256'] == digest for r in calls[-2:]))

    def check_video(owner, other):
        job = wait(owner)
        prefix = 'Users/' + users[owner]['Id']
        items = call(prefix + '/Items?ParentId=' + str(job['LibraryId']) + '&Recursive=true&IncludeItemTypes=Video', owner)['Items']
        check(owner + ' has a native video', len(items) == 1 and job['TotalVideos'] == 1)
        foreign, _ = request('Users/' + users[other]['Id'] + '/Items/' + str(items[0]['Id']), other)
        check(other + ' cannot read private video', foreign in (401, 403, 404))

    start(False)
    saved = save('a')
    check('No keys saved', not saved['HasApiKey'] and not saved.get('HasServerApiKey'))
    check('Waiting without either key', wait('a', 'WaitingForSettings')['TotalVideos'] == 0 and not call(runtime)['CatalogCalls'])
    call(runtime, body=dict(Action='Stop'))
    restart()
    start(True)
    check_video('a', 'b')
    expect_key('a', 'fixture-server-key', 2)
    profile = call('YouTubePlugin/MyProfile', 'a')
    check('Startup recovers waiting channel without writing a key', profile['Revision'] == saved['Revision']
          and profile['HasServerApiKey'] and not profile['HasApiKey'] and 'fixture-server-key' not in json.dumps(profile))
    personal = save('b', ApiKey='fixture-personal')
    check('Personal key reported separately', personal['HasApiKey'] and personal['HasServerApiKey'])
    check_video('b', 'a')
    expect_key('b', 'fixture-personal', 2)
    cleared = save('b', ClearApiKey=True)
    check('Clear switches back to server key', not cleared['HasApiKey'] and cleared['HasServerApiKey'])
    check_video('b', 'a')
    expect_key('b', 'fixture-server-key', 4)
    call(runtime, body=dict(Action='Stop'))


if __name__ == '__main__':
    if sys.argv[1:] != ['--linuxserver-4103']:
        raise SystemExit('Pass --linuxserver-4103 for the isolated Docker fixture')
    home.server.JOBS = True
    home.server.main(exercise=exercise, local_fixture_storage=True)
