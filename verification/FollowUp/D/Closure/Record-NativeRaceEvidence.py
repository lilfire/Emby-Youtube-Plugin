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
assert len(rows) == 72 and all(row['Pass'] is True for row in rows)
for action in ('Path', 'VideoParent', 'PhysicalParent'):
    for label in (action+' denies old A source to owner', action+' denies A source to B',
                  'Actual reader pauses before '+action, 'Prepared native body rechecks '+action+' before later I/O'):
        assert sum(row['Label'] == label for row in rows) == 1
for name in ('native-reference-bindings.json', 'publication-journal.json', 'original-content-attestations.json'):
    assert all(any(row['Label'] == name+' corruption denies '+owner for row in rows) for owner in ('A', 'B'))
assert sum(row['Label'] == 'Ordinary native library remains exact' for row in rows) == 13
if data['Platform'] == 'Linux':
    export = json.loads((fixture/'private-export.json').read_text())
    assert export['Filesystem'] == 'tmpfs' and export['FilesSHA256']
    for name, expected in export['FilesSHA256'].items():
        path = (fixture/'terminal-private'/name).resolve(strict=True)
        assert path.is_relative_to(fixture/'terminal-private') and hashlib.sha256(path.read_bytes()).hexdigest().upper() == expected
data.update(ValidatedObservations=len(rows), NativeResultSHA256=hashlib.sha256(native.read_bytes()).hexdigest().upper(),
    Remaining=['Whole configured library move', 'Native restart/crash with persisted corrupt documents',
               'Broader original/link/inode and active publication/recovery matrix'])
a.output.write_text(json.dumps(data, indent=2)+'\n', encoding='utf-8')
print('Verified', len(rows), 'native race/store controls; D4 remains open.')
