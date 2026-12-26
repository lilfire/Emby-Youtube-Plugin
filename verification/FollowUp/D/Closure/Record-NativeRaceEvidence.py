"""Verify saved D4 native mutation/store results without closing the whole D4 scope."""
import argparse, hashlib, json, pathlib

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args()
fixture = a.fixture.resolve(strict=True)
storage = pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
assert fixture.parent == storage and fixture.name.startswith(('d-closure-verbs-20261027-', 'd-closure-linux-derived-20261027-'))
assert a.output.resolve().parent == pathlib.Path(__file__).resolve().parent and not a.output.exists()
native = fixture/'native-races.json'
data = json.loads(native.read_text(encoding='utf-8-sig'))
assert data['Completed'] and not data['DClosed'] and data['FailureType'] is None and data['SourcesUnchanged']
assert data['Cleanup'] == {'aRetired': True, 'bRetired': True}
assert data['NativeCleanup'] and all(value is True for value in data['NativeCleanup'].values())
for name, expected in data['SourceSHA256'].items():
    assert hashlib.sha256((root/name).read_bytes()).hexdigest().upper() == expected
plugins = fixture/('plugins' if data['Platform'] == 'Linux' else 'data/plugins')
for name, field in [('Emby.YouTubePlugin.dll', 'PluginSHA256'), ('FollowUpBFixture.dll', 'FixtureSHA256')]:
    assert hashlib.sha256((plugins/name).read_bytes()).hexdigest().upper() == data[field]
rows = data['Observations']
whole = data.get('WholeConfiguredLibraryMove', False)
restarted = data.get('NativeRestartChecks', False)
pinned = 'NativePluginFilesSHA256' in data
assert len(rows) == (94 if whole else 72) + (9 if restarted else 0) + (2 if pinned else 0)
assert all(row['Pass'] is True for row in rows)
actions = ('Path', 'VideoParent', 'PhysicalParent', 'LibrarySource') if whole else ('Path', 'VideoParent', 'PhysicalParent')
for action in actions:
    for label in (action+' denies old A source to owner', action+' denies A source to B',
                  'Actual reader pauses before '+action, 'Prepared native body rechecks '+action+' before later I/O'):
        assert sum(row['Label'] == label for row in rows) == 1
for name in ('native-reference-bindings.json', 'publication-journal.json', 'original-content-attestations.json'):
    assert all(any(row['Label'] == name+' corruption denies '+owner for row in rows) for owner in ('A', 'B'))
assert sum(row['Label'] == 'Ordinary native library remains exact' for row in rows) == (15 if whole else 13)
if whole:
    inspections = [value for value in data['Diagnostics'] if 'Decision' in value]
    assert data['Republications'] == 2 and len(inspections) == 2
    assert all(value['Decision'] == 'Denied' and value['AttestedFilePresent'] for value in inspections)
    for label in ('Explicit owner recovery creates a new generation after library move',
                  'Native recovery publishes a fresh attested original', 'Retired pre-move reference stays denied after owner recovery'):
        assert sum(row['Label'] == label for row in rows) == 2
if restarted:
    restarts = [row for row in rows if 'Restart' in row]
    assert len(restarts) == 6 and all(row['Restart']['NativeProcessReplaced'] for row in restarts)
    readiness = [value for value in data['Diagnostics'] if value.get('Stage') == 'NativeRestartReadiness']
    assert readiness and readiness[-1]['ServiceInstalled']
    assert all(not value['PrototypeEnabled'] and (value['ServiceInstalled'] and not value['ServiceError']
        or not value['ServiceInstalled'] and value['ServiceError'] == 'NotInitialized') for value in readiness)
    for name in ('native-reference-bindings.json', 'publication-journal.json', 'original-content-attestations.json'):
        for label in (name+' corrupt document survives actual native restart', name+' remains corrupt after native restart',
                      name+' exact store restore survives actual native restart'):
            assert sum(row['Label'] == label for row in rows) == 1
    if data['Platform'] == 'Linux':
        assert all(row['Restart']['PersistentVolume'] == data['PersistentPrivateVolume']
            and row['Restart']['SameOwnedContainer'] for row in restarts)
if pinned:
    assert data['NativePluginFilesUnchanged']
    for name, expected in data['NativePluginFilesSHA256'].items():
        file = plugins/name
        if not file.exists():
            assert data['Platform'] == 'Windows' and name == 'PersonalChannelsFixture.dll' and data['NativeCleanup']['FixtureGone']
        else:
            assert hashlib.sha256(file.read_bytes()).hexdigest().upper() == expected
if data['Platform'] == 'Linux':
    export = json.loads((fixture/'private-export.json').read_text())
    assert export['FilesSHA256']
    if restarted:
        assert export['Filesystem'] in ('ext2/ext3', 'ext4', 'xfs') and export['PersistentPrivateVolume'] == data['PersistentPrivateVolume']
    else: assert export['Filesystem'] == 'tmpfs'
    for name, expected in export['FilesSHA256'].items():
        path = (fixture/'terminal-private'/name).resolve(strict=True)
        assert path.is_relative_to(fixture/'terminal-private') and hashlib.sha256(path.read_bytes()).hexdigest().upper() == expected
data.update(ValidatedObservations=len(rows), NativeResultSHA256=hashlib.sha256(native.read_bytes()).hexdigest().upper(),
    Remaining=([] if whole else ['Whole configured library move']) + ([] if restarted else ['Native restart/crash with persisted corrupt documents'])
        + ['Broader original/link/inode and active publication/recovery matrix'])
a.output.write_text(json.dumps(data, indent=2)+'\n', encoding='utf-8')
print('Verified', len(rows), 'native race/store controls; D4 remains open.')
