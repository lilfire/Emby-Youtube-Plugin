"""Verify saved D4 native mutation/store results without closing the whole D4 scope."""
import argparse, hashlib, json, pathlib

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args()
fixture = a.fixture.resolve(strict=True)
from FixturePaths import owned as owned_fixture
storage= pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
assert owned_fixture(fixture,'d-closure-verbs-20261027-', 'd-closure-linux-derived-20261027-')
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
extended = data.get('ExtendedSourceIO', False)
rescan = data.get('NativeRescanRecovery', False)
retirements = data.get('NativeFileIdentityRetirements', [])
assert not retirements or rescan and extended
assert len(rows) == (94 if whole else 72) + (9 if restarted else 0) + (2 if pinned else 0) + (83 if extended else 0) + (9 if rescan else 0) + 7*len(retirements)
assert all(row['Pass'] is True for row in rows)
actions = ('Path', 'VideoParent', 'PhysicalParent', 'LibrarySource') if whole else ('Path', 'VideoParent', 'PhysicalParent')
for action in actions:
    for label in (action+' denies old A source to owner', action+' denies A source to B',
                  'Actual reader pauses before '+action, 'Prepared native body rechecks '+action+' before later I/O'):
        assert sum(row['Label'] == label for row in rows) == 1
for name in ('native-reference-bindings.json', 'publication-journal.json', 'original-content-attestations.json'):
    assert all(any(row['Label'] == name+' corruption denies '+owner for row in rows) for owner in ('A', 'B'))
assert sum(row['Label'] == 'Ordinary native library remains exact' for row in rows) == (15 if whole else 13) + (20 if extended else 0) + (2 if rescan else 0) + len(retirements)
if whole:
    inspections = [value for value in data['Diagnostics'] if 'Decision' in value]
    assert data['Republications'] == (3 if extended else 2) + len(retirements) and len(inspections) == data['Republications']
    assert all(value['Decision'] == 'Denied' and value['AttestedFilePresent'] for value in inspections)
    for label in ('Explicit owner recovery creates a new generation after library move', 'Retired pre-move reference stays denied after owner recovery'):
        assert sum(row['Label'] == label for row in rows) == (3 if extended else 2)
    assert sum(row['Label'] == 'Native recovery publishes a fresh attested original' for row in rows) == data['Republications']
if extended:
    inputs = data['FixtureInputSHA256']
    assert set(inputs) == {'a', 'b'} and inputs['a']['SHA256'] != inputs['b']['SHA256']
    content = {}
    for owner, proof in inputs.items():
        if data['Platform'] == 'Linux':
            relative = pathlib.PurePosixPath(proof['Path']).relative_to('/config')
            file = (fixture/relative).resolve(strict=True)
        else: file = pathlib.Path(proof['Path']).resolve(strict=True)
        assert file.is_relative_to(fixture/'d-race-inputs')
        content[owner] = file.read_bytes()
        assert len(content[owner]) == proof['Bytes'] == 2097152
        assert hashlib.sha256(content[owner]).hexdigest().upper() == proof['SHA256']
    partials = [row for row in rows if row['Label'].endswith(' returns only the authorized A prefix after mutation')]
    expected = {'Later native '+action for action in actions} | {
        'Active journal '+change+' AfterSomeBytes' for change in ('Preparing','MissingEntry')
    } | {'Later hardlink inode replacement'}
    assert {row['Label'].removesuffix(' returns only the authorized A prefix after mutation') for row in partials} == expected
    assert len(partials) == 7
    for row in partials:
        assert row['Status'] == 200 and 0 < row['ReceivedBytes'] <= row['SourceBytes'] == 2097152
        assert 65536 <= row['ReaderBytesAtMutation'] < row['SourceBytes']
        if row['MustAbort']:
            assert row['ReceivedBytes'] <= row['ReaderBytesAtMutation'] and row['ReceivedBytes'] < row['SourceBytes']
        else: assert row['Label'].startswith('Later hardlink inode replacement ')
        prefix = content['a'][:row['ReceivedBytes']]
        assert hashlib.sha256(prefix).hexdigest().upper() == row['ReceivedSHA256'] == row['ExpectedPrefixSHA256']
        if restarted: assert row.get('ReceivedArtifact'), 'Combined acceptance must preserve actual received bytes'
        if row.get('ReceivedArtifact'):
            artifact = (fixture/row['ReceivedArtifact']).resolve(strict=True)
            assert artifact.is_relative_to(fixture/'received-races') and artifact.read_bytes() == prefix
    hardlinks = [row for row in rows if row['Label'] == 'Actual A and B paths share the same hardlinked file identity']
    assert len(hardlinks) == (3 if rescan else 2) and all(row['SameLength'] and row['DifferentContent'] for row in hardlinks)
    for label in ('Hardlinked foreign original denies A', 'Hardlinked foreign original denies B through A reference',
                  'Active journal Preparing BeforeRequest denies A', 'Active journal MissingEntry BeforeRequest denies A'):
        selected = [row for row in rows if row['Label'] == label]
        assert len(selected) == 1 and selected[0]['Status'] in (401,403,404) and not selected[0]['EntityHeaders']
if rescan:
    assert extended and 1 <= len(retirements) <= 3 and sum(proof['Forced'] is True for proof in retirements) == 1
    for proof in retirements:
        identity = proof['Native']
        assert not identity['ItemPresent'] and identity['AttestedFilePresent'] and identity['ProfileGenerationMatches']
        assert identity['Decision'] == 'Denied' and proof['RestoredSHA256'] == data['FixtureInputSHA256']['a']['SHA256']
    scans = [row for row in rows if 'NativeRescan' in row]
    assert len(scans) == 1 and scans[0]['NativeRescan'] == dict(NativeRescanCompleted=True,
        OriginalItemAbsent=True, OriginalFileStillBackedUp=True)
    for label in ('Restored original cannot revive a retired native identity',
                  'Restored pathname retains denial of retired A reference',
                  'Explicit owner recovery creates a new generation after native identity retirement',
                  'Retired pre-retirement reference stays denied after owner recovery'):
        assert sum(row['Label'] == label for row in rows) == len(retirements)
    for label in ('Rescanned hardlinked foreign original denies A', 'Rescanned hardlinked foreign original denies B through A reference'):
        selected = [row for row in rows if row['Label'] == label]
        assert len(selected) == 1 and selected[0]['Status'] in (401,403,404) and not selected[0]['EntityHeaders']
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
        + ([] if extended else ['Broader original/link/inode and active publication/recovery matrix']))
a.output.write_text(json.dumps(data, indent=2)+'\n', encoding='utf-8')
print('Verified', len(rows), 'native race/store controls; D4 remains open.')
