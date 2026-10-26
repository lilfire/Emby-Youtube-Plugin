"""Verify actual Linux native event/session/controller assertions and teardown."""
import argparse, hashlib, io, json, pathlib, sqlite3, subprocess, tarfile

root = pathlib.Path(__file__).resolve().parents[3]
p = argparse.ArgumentParser()
for name in ('fixture', 'native', 'output'):
    p.add_argument('--'+name, type=pathlib.Path, required=True)
p.add_argument('--container', required=True)
a = p.parse_args()
fixture = a.fixture.resolve(strict=True)
assert fixture.is_relative_to(pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve())
assert a.container.startswith('codex-emby-b-linux-final-') and not a.output.exists()
native = json.loads(a.native.read_text(encoding='utf-8-sig'))
assert native['Completed'] and native['ArtifactMatched']
assert native['Observations'] and all(x['Pass'] for x in native['Observations'])
assert native['Cleanup'] and all(x is True for x in native['Cleanup'].values())
assert native['FinalGate']['Installed']
digest = lambda path: hashlib.sha256(path.read_bytes()).hexdigest().upper()
build = json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert digest(fixture/'plugins/Emby.YouTubePlugin.dll') == build['PluginSHA256']
assert digest(fixture/'plugins/FollowUpBFixture.dll') == build['FixtureDLLSHA256']
assert all(digest(root/path) == value for key in ('SourceSHA256', 'FixtureSourceSHA256') for path, value in build[key].items())

def local(path):
    target = (fixture/pathlib.PurePosixPath(path).relative_to('/config')).resolve()
    assert target.is_relative_to(fixture)
    return target

proof = json.loads((fixture/'data/youtube-personal/original-content-attestations.json').read_text())['Entries']
assert len(proof) >= 2 and all(not local(x['Path']).exists() for x in proof)
with sqlite3.connect((fixture/'data/library.db').as_uri()+'?mode=ro', uri=True) as db:
    assert all(db.execute('SELECT count(*) FROM MediaItems WHERE Id=?', (x['SourceId'],)).fetchone()[0] == 0 for x in proof)
if native.get('Jobs'):
    ledger = json.loads((fixture/'data/youtube-personal/sync-provenance.json').read_text())['Entries']
    assert len(ledger) == 4 and all(x['State'] == 'Purged' for x in ledger)
    assert all(not local(o['Path']).exists() for x in ledger for o in x['Outputs'])
if native.get('Revoke'):
    assert native['FinalSessionGate']['RetiredStopWritesSkipped'] == 1
if native.get('Forwarders'):
    assert native['FinalGate']['ForwardersEntered'] >= 4
if 'ListenerStopped' in native['Cleanup']:
    assert native['FinalGate']['NativePushDenied'] >= 7
runtime = {}
for name in ('Emby.Server.Implementations.dll', 'MediaBrowser.Controller.dll', 'MediaBrowser.Model.dll', 'Emby.Server.Sync.dll'):
    data = subprocess.check_output(['docker', 'cp', a.container+':/system/'+name, '-'])
    with tarfile.open(fileobj=io.BytesIO(data)) as tar:
        runtime[name] = hashlib.sha256(tar.extractfile(tar.getmembers()[0]).read()).hexdigest().upper()
paths = ['Run-EventsCore.ps1', 'Run-PushTransports.ps1', 'LinuxClientFixture.py', 'LinuxClientHelpers.ps1',
         'Run-FinalLinuxEvents.ps1', 'Record-LinuxEventsEvidence.py', 'Prepare-Linux.py',
         'SessionWriterControls.ps1', 'ReadyNotificationControls.ps1']
result = dict(native, Platform='Linux', CandidateBuild=build, NativeControls=len(native['Observations']),
    PrivateOriginalsAndNativeRowsAbsent=True, RuntimeSHA256=runtime, NativeResultSHA256=digest(a.native),
    HarnessSHA256={name:digest(root/'verification/FollowUp/B'/name) for name in paths},
    ImageID=subprocess.check_output(['docker', 'inspect', a.container, '--format', '{{.Image}}'], text=True).strip())
result['Scope'] = ('Actual isolated Linux production event/session boundaries; shared Windows assertions, '
    'native WebSocket/HTTP/controller delivery, synthetic published files and clients; '
    'push vendors redirected to owned loopback; no physical-device or production installation claim')
a.output.write_text(json.dumps(result, indent=2)+'\n')
print('Verified native Linux event/session/controller controls:', result['NativeControls'])
