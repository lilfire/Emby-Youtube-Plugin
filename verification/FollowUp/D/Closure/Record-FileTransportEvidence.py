"""Record decoded native VOD/audio evidence without declaring the D goal closed."""
import argparse, hashlib, json, pathlib

p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args(); fixture = a.fixture.resolve(strict=True)
assert not a.output.exists(), 'Preserve previous evidence'
native = fixture/'transport-baseline.json'
result = json.loads(native.read_text(encoding='utf-8-sig'))
assert result['Completed'] and not result['DClosed'] and result['ArtifactMatched'] and result['HarnessStable']
assert result['Platform'] == 'Windows'
assert all(value is True for value in result['Cleanup'].values())
assert all(value is True for value in result['NativeCleanup'].values())
rows = [r for r in result['Observations'] if 'Route' in r and ('Static=false' in r['Route'] or 'universal' in r['Route'])]
assert len(rows) == 12
for row in rows:
    if row['Actor'] == 'a':
        decoded = row['DecodedResponse']
        assert row['Status'] == 200 and decoded['Decoded'] and decoded['ProbeExit'] == decoded['DecodeExit'] == 0
        assert decoded['Bytes'] == row['Bytes'] and row['Bytes'] > 0
        expected = [('video','mpeg4'),('audio','aac')] if 'Static=false' in row['Route'] else [('audio','mp3')]
        assert [(s['Type'],s['Codec']) for s in decoded['Streams']] == expected
        index = result['Observations'].index(row)+1
        received = fixture/'received-transports'/f'{index}.media'
        assert hashlib.sha256(received.read_bytes()).hexdigest().upper() == decoded['SHA256']
    else: assert row['ForeignIsolation']
ledgers = {}
for kind, count in [('video',25),('live',6)]:
    path = fixture/f'data/data/youtube-personal/{kind}-provenance/sync-provenance.json'
    entries = json.loads(path.read_text())['Entries']
    assert len(entries) == count and all(e['State'] == 'Purged' for e in entries)
    for entry in entries:
        directory = pathlib.Path(entry['Directory']).resolve()
        assert directory.is_relative_to(fixture) and not directory.exists()
    ledgers[kind] = dict(Purged=len(entries), SHA256=hashlib.sha256(path.read_bytes()).hexdigest().upper())
result.update(StageOnly=True, ValidatedNativeFileTransportControls=12,
    Scope='Native progressive MPEG4/AAC and universal MP3 HTTP responses, decoded on Windows 4.10.1.0; foreign/anonym/server-key denials.',
    NativeResultSHA256=hashlib.sha256(native.read_bytes()).hexdigest().upper(), TerminalLedgers=ledgers,
    DecoderSHA256={name:hashlib.sha256((fixture/'server/system'/name).read_bytes()).hexdigest().upper()
        for name in ('ffmpeg.exe','ffprobe.exe')},
    Remaining=['HLS references and native segment transport', 'File conversion lifecycle/race/load, more codecs/clients/builds',
        'All seven original TODO/D requirements remain open until the full matrices pass'])
a.output.write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
print('Recorded 12 native file transport observations; D remains open.')
