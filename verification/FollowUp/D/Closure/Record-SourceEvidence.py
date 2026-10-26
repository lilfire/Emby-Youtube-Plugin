"""Record the passing static/source subset; do not promote HLS gaps to passes."""
import argparse, hashlib, json, pathlib

p = argparse.ArgumentParser(); p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args(); fixture = a.fixture.resolve(strict=True)
assert not a.output.exists(), 'Preserve previous evidence'
native = fixture/'transport-baseline.json'; result = json.loads(native.read_text(encoding='utf-8-sig'))
assert result['Completed'] and not result['DClosed'] and result['ArtifactMatched'] and result['HarnessStable']
assert all(value is True for value in result['Cleanup'].values())
assert all(value is True for value in result['NativeCleanup'].values())
controls = [row for row in result['Observations'] if 'Pass' in row]
assert all(row['Pass'] for row in controls)
linux = result['Platform'] == 'Linux'
assert len(controls) == (28 if linux else 24)
required = ['A path containing B bytes before request is denied without foreign content',
    'File replacement after authorization before frozen native input is denied',
    'File replacement after frozen input yields attested A bytes or denial, never B',
    'Exact active A credential is revoked with account and native session retained',
    'Already prepared source reader sends no bytes after credential revocation before read',
    'Production profile deletion completes while its actual native reader is paused',
    'Already prepared native reader sends no bytes after profile deletion before read',
    'Old private source is denied after completed production profile deletion']
if linux:
    required += ['Actual Linux rename replaces the original inode after frozen input',
        'Actual Linux symlink to B at attested A path is denied without B bytes']
assert all(any(row['Label'] == label and row['Pass'] for row in controls) for label in required)
static = [row for row in result['Observations'] if 'Route' in row and ('Static=true' in row['Route'] or row['Route'].endswith('/original'))]
assert len(static) == 24
assert all(row['Status'] == 200 and row['MatchesOriginal'] if row['Actor'] == 'a' else row['ForeignIsolation'] for row in static)
private = fixture/'terminal-private' if linux else fixture/'data/data/youtube-personal'
path = private/'video-provenance/sync-provenance.json'; ledger = json.loads(path.read_text())['Entries']
assert ledger and all(row['State'] == 'Purged' for row in ledger)
for entry in ledger:
    target = pathlib.Path(entry['Directory']) if not linux else fixture/pathlib.PurePosixPath(entry['Directory']).relative_to('/config')
    assert target.resolve().is_relative_to(fixture) and not target.exists()
if linux:
    assert json.loads((fixture/'private-export.json').read_text())['Filesystem'] == 'tmpfs'
else:
    assert all(not pathlib.Path(output['Path']).exists() for entry in ledger for output in entry['Outputs'])
result.update(StageOnly=True, ValidatedStaticRouteControls=24, ValidatedSourceBoundaryControls=len(controls),
    SourceDenialSemantics='No private media bytes. Generic denial/error bodies may be nonempty; ResponseBytes records their size.',
    PrivateVideoInputsPurged=len(ledger), NativeResultSHA256=hashlib.sha256(native.read_bytes()).hexdigest().upper(),
    TerminalVideoLedgerSHA256=hashlib.sha256(path.read_bytes()).hexdigest().upper(),
    PrivateOriginalsFilesystem='Linux tmpfs; no crash-durability claim' if linux else 'Windows native files',
    Remaining=['Native HLS playlists still disclose foreign references',
        'Complete dynamic/audio/live, HEAD/conditional, journal/race/recovery/publication/load/client/build matrices'])
a.output.write_text(json.dumps(result, indent=2)+'\n')
print('Recorded verified static/source controls:', 24+len(controls), '; D remains open.')
