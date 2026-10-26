"""Verify native HLS chain evidence, keeping all untested D requirements open."""
import argparse, hashlib, json, pathlib

p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args(); fixture = a.fixture.resolve(strict=True)
assert not a.output.exists(), 'Preserve previous evidence'
native = fixture/'transport-baseline.json'
result = json.loads(native.read_text(encoding='utf-8-sig'))
assert result['Completed'] and not result['DClosed'] and result['ArtifactMatched'] and result['HarnessStable']
assert result['Platform'] == 'Windows' and result['SourceBoundaries']
assert all(value is True for value in result['Cleanup'].values())
assert all(value is True for value in result['NativeCleanup'].values())
observations = result['Observations']; routes = [r for r in observations if 'Route' in r]
assert len(routes) == 48 and len(observations) == 120
assert all(r['ForeignIsolation'] for r in routes if r['Actor'] != 'a')
assert all(r['Status'] == 200 for r in routes if r['Actor'] == 'a')
assert all(r['Pass'] for r in observations if 'Pass' in r)
segments = [r for r in observations if r.get('Label') == 'Owner receives and decodes actual native HLS segment']
assert len(segments) == 4
for row, expected in zip(segments, [[('video','h264'),('audio','aac')],[('audio','aac')],[('audio','aac')],[('video','h264'),('audio','aac')]]):
    decoded = row['DecodedResponse']
    assert row['Status'] == 200 and decoded['Decoded'] and decoded['DecodeExit'] == decoded['ProbeExit'] == 0
    assert [(s['Type'],s['Codec']) for s in decoded['Streams']] == expected
    received = (fixture/decoded['Artifact']).resolve()
    assert received.is_relative_to(fixture/'received-transports')
    assert decoded['SHA256'] == hashlib.sha256(received.read_bytes()).hexdigest().upper()
for label, count in [('Issued HLS reference is denied after exact credential revocation',5),
    ('Issued HLS reference is denied after completed production profile deletion',2)]:
    assert sum(r.get('Label') == label and r['Pass'] for r in observations) == count
for label in ['Raw HLS segment reference requires its issued generation binding']:
    assert sum(r.get('Label') == label and r['Pass'] for r in observations) == 4
ledgers = {}
for kind, count in [('video',25),('live',13)]:
    path = fixture/f'data/data/youtube-personal/{kind}-provenance/sync-provenance.json'
    entries = json.loads(path.read_text())['Entries']
    assert len(entries) == count and all(e['State'] == 'Purged' for e in entries)
    for entry in entries:
        directory = pathlib.Path(entry['Directory']).resolve()
        assert directory.is_relative_to(fixture) and not directory.exists()
    ledgers[kind] = dict(Purged=len(entries), SHA256=hashlib.sha256(path.read_bytes()).hexdigest().upper())
result.update(StageOnly=True, ValidatedObservations=len(observations), TerminalLedgers=ledgers,
    NativeResultSHA256=hashlib.sha256(native.read_bytes()).hexdigest().upper(),
    Scope='Windows 4.10.1.0: 12 routes/four actors; decoded native progressive/universal/video-HLS/audio-HLS; static source boundaries; HLS reference credential/profile revocation.',
    Remaining=['Other HLS/live/subtitle/legacy paths, multi-segment and fMP4', 'Conversion I/O race/revocation/load across Windows/Linux',
        'HEAD/conditional/download original trust, publication/journal/recovery matrices',
        'Bounded cancellation/load, client/range/codec/build compatibility', 'All seven TODO/D requirements remain open'])
a.output.write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
print('Recorded',len(observations),'verified observations; D remains open.')
