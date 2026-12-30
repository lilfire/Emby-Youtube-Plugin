"""Run F in disposable Emby servers using the E setup and D media adapter."""
import importlib.util
import json
import pathlib
import sys
import time
import uuid
import xml.etree.ElementTree as ET

HERE = pathlib.Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('server', HERE.parent / 'E/Native-Journal.py')
server = importlib.util.module_from_spec(spec)
spec.loader.exec_module(server)
server.HERE = HERE
server.JOBS = True
server.NAME = 'emby-f-' + uuid.uuid4().hex[:12]
server.VOLUME = server.NAME + '-private'
server.PORT = 18285 if server.WINDOWS else 18283
check, run = server.check, server.run
profile = 'YouTubePlugin/MyProfile'
delete = profile + '/Delete'
job = 'YouTubePlugin/MyJob'
diagnostic = 'YouTubePlugin/PersonalServerStatus'
runtime = 'FollowUpD/RefreshRuntime'
timing = 'FollowUpF/Timing'


def configure(root):
    ET.SubElement(root, 'PersonalYouTubeProfileSessionMaxAgeDays').text = '30'


def wait(predicate, label, seconds=35):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        if predicate():
            check(label, True)
            return
        time.sleep(.15)
    check(label, False)


def exercise(fixture, users, call, request, read, restart, backup):
    def run_checks(private, start_worker, save, ready, media, entries):
        start_worker()
        a = uuid.UUID(users['a']['Id']).hex
        b = uuid.UUID(users['b']['Id']).hex
        file_a, file_b = private + '/' + a + '.json', private + '/' + b + '.json'
        policy = call('Users/' + a)['Policy']

        def matrix(label, owner, authenticated):
            for path in (profile, job, diagnostic, profile + '?UserId=' + b, job + '?UserId=' + b):
                status, payload = request(path, owner)
                expected = 401 if not authenticated else 403 if path == diagnostic else 200
                check(label + ' GET ' + path.split('?')[0] + ' HTTP ' + str(status), status == expected and
                      (status != 200 or uuid.UUID(json.loads(payload)['OwnerUserId']).hex == a))
                if '?' not in path:
                    for body, expected_status in [(b'{', 400), (b' ' * 32769, 413)]:
                        status, _ = request(path, owner, body, method='GET')
                        expected = expected_status if authenticated else 401
                        check(label + ' GET ' + path + ' raw body HTTP ' + str(status), status == expected)
            for path in (profile, delete):
                for name, body in [('malformed', b'{"ExpectedRevision":'), ('oversize', b' ' * 32769),
                                   ('duplicate', b'{"ExpectedRevision":0,"expectedrevision":1}'),
                                   ('foreign', dict(ExpectedRevision=0, Channels=[], OwnerUserId=b)),
                                   ('valid', dict(ExpectedRevision=999999, **({'Channels': []} if path == profile else {})))]:
                    status, data = request(path, owner, body)
                    expected = 401 if not authenticated else {'oversize': 413, 'valid': 409}.get(name, 400)
                    check(label + ' POST ' + path + ' ' + name + ' HTTP ' + str(status), status == expected)

        def login():
            result = call('Users/AuthenticateByName', None, dict(Username='native-privacy-fixture-a', Pw=''))
            users['a']['Token'] = result['AccessToken']

        def set_disabled(disabled):
            policy['IsDisabled'] = disabled
            call('Users/' + a + '/Policy', body=policy)
            check('Policy readback ' + str(disabled), call('Users/' + a)['Policy']['IsDisabled'] == disabled)

        def pause(action, channel):
            return call(timing, body=dict(Action=action, Channel='UC' + channel * 22))

        def arm(owner, channel):
            pause('Arm', channel)
            save(owner, channel)
            wait(lambda: pause('Status', channel)['Reached'], owner + ' catalog held')

        def revoke_account():
            check('Account deleted', request('Users/' + a, method='DELETE')[0] in (200, 204))
            check('Native absence', all(uuid.UUID(u['Id']).hex != a for u in call('Users')))

        def cleaned():
            current = json.loads(read(file_a))['Current']
            if current['State'] != 'Deleted' or current['EncryptedApiKey'] or current['Channels']:
                return False
            if server.WINDOWS:
                return all(not any((pathlib.Path(private) / kind / a).rglob('*.mp4')) for kind in ('media', 'buffer'))
            return not run('docker', 'exec', server.NAME, 'sh', '-c',
                           'for p in "$1/media/$2" "$1/buffer/$2"; do if test -d "$p"; then find "$p" -type f; fi; done',
                           'check', private, a)

        if '--matrix' in sys.argv:
            matrix('anonymous', None, False)
            matrix('owner', 'a', True)
            check('Administrator diagnostic', call(diagnostic)['WorkerRunning'])
            check('Aged native credential', call(timing, body=dict(Action='Age', OwnerUserId=a))['Aged'])
            matrix('expired', 'a', False)
            login()
            matrix('fresh', 'a', True)
            set_disabled(True)
            matrix('disabled', 'a', False)
            set_disabled(False)
            login()
            check('Token revoked', request('Auth/Keys/' + users['a']['Token'], method='DELETE')[0] in (200, 204))
            matrix('revoked', 'a', False)
            login()
            check('Fresh owner after revocation', call(profile, 'a')['State'] == 'Absent')
            revoke_account()
            matrix('deleted', 'a', False)
            check('B still authorized', call(profile, 'b')['State'] == 'Absent')
            return

        save('b', 'b')
        video_b = ready('b')
        original = media(video_b, 'b')
        check('B positive', original[0] == 200 and len(original[1]) > 1024)
        save('a', 'a')
        video_a = ready('a')
        check('A positive and foreign denied', media(video_a, 'a') == original and media(video_a, 'b')[0] == 404)
        root_a = call(job, 'a')['LibraryId']
        saved_b = read(file_b)
        if not server.WINDOWS:
            check('Container server account', run('docker', 'exec', server.NAME, 'id', '-u').strip() == b'1001')
            modes = run('docker', 'exec', server.NAME, 'sh', '-c',
                r'find "$1" /history -mindepth 1 \( -type d ! -perm 700 -o -type f ! -perm 600 \) -print', 'check', private)
            if modes:
                print('Unexpected modes:', [path.split('/')[4:5] for path in modes.decode().splitlines()], flush=True)
            check('Private modes on disk', not modes)
            run('docker', 'exec', '--user', '2000:2000', server.NAME, 'sh', '-c',
                'test "$(id -u)" = 2000 && test ! -x "$1" && test ! -r "$1/encryption.key" && test ! -r "$2" && test ! -x "$3"',
                'check', private, file_a, private + '/media/' + a)
            check('Foreign OS account cannot traverse or read key, profile and media', True)
        if '--rotate' in sys.argv:
            key = read(private + '/encryption.key')
            def rotate():
                if server.WINDOWS:
                    (pathlib.Path(private) / 'rotate-encryption-key.request').touch()
                else:
                    run('docker', 'run', '--rm', '--user', '1001:1001', '--network', 'none', '--mount',
                        f'type=volume,source={server.VOLUME},target=/private', '--entrypoint', '/bin/touch',
                        server.IMAGE, '/private/rotate-encryption-key.request')
            restart(offline=rotate)
            start_worker()
            check('Rotation changes server key and ciphertext', read(private + '/encryption.key') != key and read(file_b) != saved_b)
            check('Rotated A and B ready', ready('a') == video_a and ready('b') == video_b)
            check('Rotated owners can refresh', all(call(profile, owner)['HasApiKey'] for owner in users))
            save('b', 'g')
            check('New job with re-encrypted B key', media(ready('b'), 'b') == original)
            return
        if '--offline' in sys.argv:
            call(runtime, body=dict(Action='Stop'))
            check('Refresh disabled', not call(diagnostic)['WorkerRunning'])
            revoke_account()
            wait(cleaned, 'Account cleanup without refresh worker')
            restart()
            start_worker()
        elif '--backup' in sys.argv:
            backup(False)
            start_worker()
            check('Coherent restore', ready('a') == video_a and ready('b') == video_b)
            revoke_account()
            wait(cleaned, 'A removed before restore')
            backup(True)
            # The disabled-feature startup still runs recovery. The service
            # gate can be ready before that worker consumes the restore request.
            # Let it verify the restored directories before starting D's worker.
            marker = private + '/restore-media.request'
            if server.WINDOWS:
                wait(lambda: not pathlib.Path(marker).exists(), 'Startup verified restored media')
            else:
                wait(lambda: run('docker', 'exec', server.NAME, 'sh', '-c',
                                 'if test ! -e "$1"; then echo verified; fi', 'check', marker).strip() == b'verified',
                     'Startup verified restored media')
            start_worker()
            check('Same native GUID restored', uuid.UUID(call('Users/' + a)['Id']).hex == a)
            wait(cleaned, 'A restored credential scrubbed')
            check('Restored A denied', call(profile, 'a')['State'] == 'Deleted' and media(video_a, 'a')[0] == 404)
            restart()
            start_worker()
            check('A still deleted after restart', call(profile, 'a')['State'] == 'Deleted')
        else:
            arm('a', 'c')
            set_disabled(True)
            wait(lambda: pause('Status', 'c')['Cancelled'], 'Disabled account cancels transport')
            pause('Release', 'c')
            set_disabled(False)
            login()
            wait(lambda: call(job, 'a')['State'] == 'Cancelled', 'Disabled work cannot publish')
            check('No publication after disable', all(row['GenerationId'] != call(profile, 'a')['GenerationId'] for row in entries()))
            save('a', 'd')
            video_a = ready('a')
            root_a = call(job, 'a')['LibraryId']
            arm('b', 'e')
            arm('a', 'f')
            draft = call(profile, 'a')
            staging = private + '/buffer/' + a + '/' + uuid.UUID(draft['CollectionId']).hex + '/' + uuid.UUID(draft['GenerationId']).hex
            staged = staging + '/' + uuid.uuid4().hex + '/D5Fixture01.mp4.part'
            if server.WINDOWS:
                pathlib.Path(staged).parent.mkdir(parents=True)
                pathlib.Path(staged).write_bytes(b'fixture')
            else:
                run('docker', 'exec', server.NAME, 'sh', '-c', 'umask 077 && mkdir -p "$(dirname "$1")" && touch "$1"', 'check', staged)
            revoke_account()
            wait(lambda: pause('Status', 'f')['Cancelled'], 'Deleted account cancels transport')
            check('B in flight unaffected', not pause('Status', 'e')['Cancelled'])
            pause('Release', 'f')
            pause('Release', 'e')
            video_b = ready('b')
            saved_b = read(file_b)
            wait(cleaned, 'A key, media and staging removed')
            check('Staging directory removed', not pathlib.Path(staging).exists() if server.WINDOWS else
                  not run('docker', 'exec', server.NAME, 'sh', '-c', 'if test -d "$1"; then echo present; fi', 'check', staging))
            check('Deleted owner denied', media(video_a, 'a')[0] in (401, 403, 404))
            restart()
            start_worker()
            wait(cleaned, 'A remains scrubbed')
        check('Native root physically removed', all(str(item['ItemId']) != str(root_a) for item in call('Library/VirtualFolders/Query')['Items']))
        check('B survives with original bytes', ready('b') == video_b and media(video_b, 'b') == original and read(file_b) == saved_b)
        check('B cannot read old A', media(video_a, 'b')[0] in (401, 403, 404))
        if '--backup' not in sys.argv:
            replacement = call('Users/New', body=dict(Name='native-privacy-fixture-a'))
            check('New GUID with same name', uuid.UUID(replacement['Id']).hex != a)
            users['a']['Id'] = replacement['Id']
            login()
            check('No inherited profile or playback', call(profile, 'a')['State'] == 'Absent' and media(video_a, 'a')[0] == 404)

    try:
        server.exercise_jobs(fixture, users, call, request, read, restart, run_checks)
    finally:
        call(runtime, body=dict(Action='Stop'))


if __name__ == '__main__':
    server.main(configure, exercise)
