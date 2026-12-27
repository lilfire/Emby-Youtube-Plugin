"""Independently verify received native suffix/multiple-range bytes and headers."""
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
assert not a.output.exists() and a.output.resolve().parent == pathlib.Path(__file__).resolve().parent
native = fixture/'transport-baseline.json'
result = json.loads(native.read_text(encoding='utf-8-sig'))
assert result['Completed'] and not result['DClosed'] and result['RangeMatrix'] and result['ProductionPublisher']
assert result['ArtifactMatched'] and result['HarnessStable'] and result['ControlSourcesStable']
assert all(result['Cleanup'].values()) and all(result['NativeCleanup'].values())

def sha(path): return hashlib.sha256(path.read_bytes()).hexdigest().upper()

for field in ('FixtureSourceSHA256', 'ControlSourceSHA256'):
    assert all(sha(root/name) == digest for name, digest in result[field].items())
assert all(sha(root/name) == digest for name, digest in result['CandidateBuild']['SourceSHA256'].items())
assert sha(pathlib.Path(__file__).with_name('Probe-Transport.py')) == result['HarnessSHA256']
linux = result['Platform'] == 'Linux'
plugins = fixture/('plugins' if linux else 'data/plugins')
assert sha(plugins/'Emby.YouTubePlugin.dll') == result['InstalledPluginSHA256'] == result['CandidateBuild']['PluginSHA256']
assert sha(plugins/'FollowUpBFixture.dll') == result['TestFixtureDLLSHA256']
private = fixture/('terminal-private' if linux else 'data/data/youtube-personal')
attestations = private/'original-content-attestations.json'
proofs = json.loads(attestations.read_text())['Entries']
proof = next(row for row in proofs if pathlib.PurePosixPath(row['Path'].replace('\\','/')).name == 'DNativeA001.mp4')
complete = [row for row in result['Observations'] if row.get('Label') == 'Native byte range SuffixBeyondLength' and row['Actor'] == 'a']
assert len(complete) == 7 and all(row['ReceivedSHA256'] == proof['Sha256'] and row['Bytes'] == proof['Length'] for row in complete)
source = (fixture/complete[0]['ReceivedArtifact']).resolve(strict=True)
assert source.is_relative_to(fixture/'received-ranges')
original = source.read_bytes()
assert sha(source) == proof['Sha256'] and len(original) == proof['Length']
length = len(original)
assert length > 4096 and original[4:8] == b'ftyp'
expected = {
    'SuffixOne': ('bytes=-1', length-1, length-1),
    'SuffixSeventeen': ('bytes=-17', length-17, length-1),
    'Suffix128': ('bytes=-128',length-128,length-1),
    'InitialByte': ('bytes=0-0',0,0),
    'ClippedEnd': ('bytes=128-'+str(length+17),128,length-1),
    'MultipleBeyondFirst': ('bytes='+str(length)+'-,32-47',32,47),
    'MultipleEmptySuffixFirst': ('bytes=-0,64-79',64,79),
    'Suffix4096': ('bytes=-4096', length-4096, length-1),
    'SuffixBeyondLength': ('bytes=-'+str(length+4096), 0, length-1),
    'MultipleDisjoint': ('bytes=0-15,32-47', 0, 15),
    'MultipleReversed': ('bytes=32-47,0-15', 32, 47),
    'MultipleSuffixFirst': ('bytes=-17,0-15', length-17, length-1),
    'OpenEnded': ('bytes=32-', 32, length-1)}
templates = {family+'/{id}/'+ending for family in ('Videos','Audio')
    for ending in ('stream.mp4?Static=true','stream?Static=true','original')} | {'Items/{id}/Download'}
rows = result['Observations']
assert len(rows) == 397 and all(row['Pass'] for row in rows if 'Pass' in row)
baseline = [row for row in rows if 'Route' in row and 'Actor' in row and 'Label' not in row]
assert len(baseline) == 28 and {row['Route'] for row in baseline} == templates
for row in baseline:
    if row['Actor'] == 'a': assert row['Status'] == 200 and row['MatchesOriginal']
    else: assert row['ForeignIsolation'] and row['Status'] in (401,403,404) and not row['EntityHeaders']
ranges = [row for row in rows if row.get('Label', '').startswith('Native byte range ')]
assert len(ranges) == 364
seen = set()
for row in ranges:
    label = row['Label'].removeprefix('Native byte range ')
    key = (label, row['Route'], row['Actor'])
    assert key not in seen and row['Route'] in templates and row['Actor'] in ('a','b','anonymous','serverkey')
    seen.add(key)
    header, start, end = expected[label]
    assert row['RequestedRange'] == header and row['ExpectedStart'] == start and row['ExpectedEnd'] == end and row['SourceBytes'] == length
    file = (fixture/row['ReceivedArtifact']).resolve(strict=True)
    assert file.is_relative_to(fixture/'received-ranges')
    payload = file.read_bytes()
    assert len(payload) == row['Bytes'] and sha(file) == row['ReceivedSHA256']
    assert hashlib.sha256(original[start:end+1]).hexdigest().upper() == row['ExpectedSHA256']
    if row['Actor'] == 'a':
        assert row['Status'] == 206 and payload == original[start:end+1]
        assert row['Headers']['content-length'] == str(len(payload))
        assert row['Headers']['content-range'] == 'bytes '+str(start)+'-'+str(end)+'/'+str(length)
        assert row['Headers']['accept-ranges'] == 'bytes'
    else:
        assert row['Status'] in (401,403,404) and not set(row['Headers']) & {
            'etag','last-modified','content-range','content-disposition','accept-ranges'}
        assert not (len(payload) >= 8 and payload[4:8] == b'ftyp')
    if label.startswith('Multiple'): assert row['MultiplePolicy'] == 'First requested satisfiable range'
assert len(seen) == len(expected)*len(templates)*4
public = [r for r in rows if r.get('Label')=='Public native range control']
assert len(public)==3 and {r['Case'] for r in public}=={'suffix','multiple','bounded'}
for row in public:
    path=(fixture/row['ReceivedArtifact']).resolve(strict=True)
    assert path.is_relative_to(fixture/'received-ranges') and sha(path)==row['ReceivedSHA256']
    expected_ranges={'suffix':('bytes=-128',[(0,128),(length-128,length-1)]),
                     'multiple':('bytes=32-47,0-15',[(32,47)]),'bounded':('bytes=64-79',[(64,79)])}
    query,allowed=expected_ranges[row['Case']]
    start,end=row['ExpectedStart'],row['ExpectedEnd']
    assert (start,end) in allowed and row['RequestedRange']==query and row['Status']==206
    assert row['Bytes']==end-start+1 and path.read_bytes()==original[start:end+1]
    assert row['Headers']=={'accept-ranges':'bytes','content-range':f'bytes {start}-{end}/{length}','content-length':str(end-start+1)}
assert sum(row.get('Label') == 'Ordinary native public source remains exact after ranges' for row in rows) == 1
if linux:
    export = json.loads((fixture/'private-export.json').read_text())
    assert export['Filesystem'] == 'tmpfs' and export['FilesSHA256']
    for name, digest in export['FilesSHA256'].items():
        path = (fixture/'terminal-private'/name).resolve(strict=True)
        assert path.is_relative_to(fixture/'terminal-private') and sha(path) == digest
if result['EmbyVersion'] == '4.10.0.40':
    from NativeVersions import OLD_IMAGE
    assert linux and result['NativeImage']['RequestedImage'] == OLD_IMAGE
    audit = result['NativeContractAudit']
    from VerifyContracts import verify_contracts
    verify_contracts(audit)
else: assert result['EmbyVersion'] == '4.10.1.0'
result.update(ValidatedObservations=len(rows), NativeResultSHA256=sha(native), RangeOriginalSHA256=sha(source),
    RangeOriginalBytes=length, RangeOriginalArtifact=source.relative_to(fixture).as_posix(),
    PublisherOriginalAttestationsSHA256=sha(attestations), VerifiedRangeResponses=len(ranges),
    MultipleRangePolicy='One satisfiable requested range is returned with its exact single-part Content-Range; no multipart claim.',
    Remaining=['Actual client playback and additional codecs', 'All remaining D1-D7 requirements and consolidated final regression'])
a.output.write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
print('Verified 397 range and authority controls, covering 364 private and three public range responses.')
