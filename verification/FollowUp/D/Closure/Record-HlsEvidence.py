"""Verify native HLS chain evidence, keeping all untested D requirements open."""
import argparse, hashlib, json, pathlib

p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
p.add_argument('--require-same-length',action='store_true')
a = p.parse_args(); fixture = a.fixture.resolve(strict=True)
assert not a.output.exists(), 'Preserve previous evidence'
native = fixture/'transport-baseline.json'
result = json.loads(native.read_text(encoding='utf-8-sig'))
assert result['Completed'] and not result['DClosed'] and result['ArtifactMatched'] and result['HarnessStable']
version = result['EmbyVersion']
assert version in ('4.10.1.0', '4.10.0.40')
if version == '4.10.0.40':
    from NativeVersions import OLD_IMAGE
    assert result['ExpectedEmbyVersion'] == version and result['Platform'] == 'Linux'
    assert result['NativeImage']['RequestedImage'] == OLD_IMAGE
    audit = result['NativeContractAudit']
    assert audit['AssemblyPinsMatched'] and audit['AllAliasesMatched'] and audit['ExpectedMethods'] == audit['FoundMethods'] == 72
    assert len(audit['Methods']) == 72 and all(row['Found'] and row['Matched']
        and row['ActualSHA256'] == row['ExpectedActualSHA256']
        and row['CanonicalSHA256'] == row['ExpectedCanonicalSHA256'] for row in audit['Methods'])
    reference = json.loads((pathlib.Path(__file__).resolve().parent/'NATIVE-4100040-COMPATIBILITY-AUDIT-20261226.json').read_text())
    contracts = {row['Assembly']+'|'+row['Method']: row for row in reference['Contracts']
        if row['BaselineSHA256'] != row['CandidateSHA256']}
    assert {row['Signature'] for row in audit['Methods']} == contracts.keys()
    assert audit['Assemblies'] == {name: reference['CandidateAssemblySHA256'][name]
        for name in {row['Assembly'] for row in contracts.values()}}
    for row in audit['Methods']:
        contract = contracts[row['Signature']]
        assert row['ActualSHA256'] == contract['CandidateSHA256'] and row['CanonicalSHA256'] == contract['BaselineSHA256']
linux = result['Platform'] == 'Linux'
other = result.get('OtherHls', False)
metadata = result.get('MetadataTransports', False)
if metadata: assert other
assert result['Platform'] in ('Windows','Linux') and result['SourceBoundaries']
assert all(value is True for value in result['Cleanup'].values())
assert all(value is True for value in result['NativeCleanup'].values())
observations = result['Observations']; routes = [r for r in observations if 'Route' in r and 'Actor' in r]
same_length=[r for r in observations if r.get('Label')=='Foreign replacement has the exact A length but different content']
if a.require_same_length: assert len(same_length)==1
if same_length:
    assert len(same_length)==1 and same_length[0]['Pass'] and same_length[0]['OriginalLength']==same_length[0]['ReplacementLength']>0
    assert same_length[0]['AttestedSHA256']!=same_length[0]['ReplacementSHA256']
root=pathlib.Path(__file__).resolve().parents[4]
assert all(hashlib.sha256((root/k).read_bytes()).hexdigest().upper()==v for k,v in result['CandidateBuild']['SourceSHA256'].items())
assert result.get('ControlSourcesStable',True)
assert all(hashlib.sha256((root/k).read_bytes()).hexdigest().upper()==v for k,v in result.get('ControlSourceSHA256',{}).items())
assert len(routes) == (72 if metadata else 68 if other else 48)
assert len(observations) == (((238 if linux else 234) if metadata else (194 if linux else 190) if other else (124 if linux else 120))+len(same_length))
assert all(r['ForeignIsolation'] for r in routes if r['Actor'] != 'a')
for row in routes:
    if row['Actor'] == 'a':
        absent = 'subtitles.m3u8' in row['Route'] or '/hls/missing/' in row['Route']
        assert row['Status'] == (404 if absent else 200)
        if absent: assert not row['Playlist'] and not row['EntityHeaders']
assert all(r['Pass'] for r in observations if 'Pass' in r)
for row in routes:
    if row['Actor'] == 'a' and ('Static=false' in row['Route'] or 'universal' in row['Route']):
        decoded = row['DecodedResponse']
        expected = [('video','mpeg4'),('audio','aac')] if 'Static=false' in row['Route'] else [('audio','mp3')]
        assert decoded['Decoded'] and decoded['DecodeExit'] == decoded['ProbeExit'] == 0
        assert [(s['Type'],s['Codec']) for s in decoded['Streams']] == expected
        received = (fixture/decoded['Artifact']).resolve()
        assert received.is_relative_to(fixture/'received-transports')
        assert decoded['SHA256'] == hashlib.sha256(received.read_bytes()).hexdigest().upper()
segments = [r for r in observations if r.get('Label') == 'Owner receives and decodes actual native HLS segment']
video = [('video','h264'),('audio','aac')]; audio = [('audio','aac')]
expected_segments = [video,audio,audio,video,audio,audio,video,video] if other else [video,audio,audio,video]
assert len(segments) == len(expected_segments)
for row, expected in zip(segments, expected_segments):
    decoded = row['DecodedResponse']
    assert row['Status'] == 200 and decoded['Decoded'] and decoded['DecodeExit'] == decoded['ProbeExit'] == 0
    assert [(s['Type'],s['Codec']) for s in decoded['Streams']] == expected
    received = (fixture/decoded['Artifact']).resolve()
    assert received.is_relative_to(fixture/'received-transports')
    assert decoded['SHA256'] == hashlib.sha256(received.read_bytes()).hexdigest().upper()
for label, count in [('Issued HLS reference is denied after exact credential revocation',8 if other else 5),
    ('Issued HLS reference is denied after completed production profile deletion',3 if other else 2)]:
    assert sum(r.get('Label') == label and r['Pass'] for r in observations) == count
for label in ['Raw HLS segment reference requires its issued generation binding']:
    assert sum(r.get('Label') == label and r['Pass'] for r in observations) == (8 if other else 4)
if other:
    for label, count in [('Published fixture has no subtitle media stream',1),
        ('Issued HLS reference rejects changed encoder/query options',11),
        ('New active credential cannot reuse old credential HLS reference',8)]:
        assert sum(r.get('Label') == label and r['Pass'] for r in observations) == count
    assert sum(r.get('Transport') == 'LiveLegacyVideo' for r in segments) == 2
    assert sum(r.get('Transport') == 'LiveLegacyAudio' for r in segments) == 2
if metadata:
    for label, count in [('Verified metadata route returns exact original and validator',7),
        ('Verified original conditional request returns empty 304',7),
        ('Foreign conditional request cannot disclose original validators',7),
        ('Verified HEAD has no body and retains original length and ETag',6),
        ('Changed original is denied before HEAD or conditional metadata is returned',13)]:
        assert sum(r.get('Label') == label and r['Pass'] for r in observations) == count
ledgers = {}
private = fixture/'terminal-private' if linux else fixture/'data/data/youtube-personal'
if linux:
    export=json.loads((fixture/'private-export.json').read_text()); assert export['Filesystem']=='tmpfs' and export['FilesSHA256']
    for name,value in export['FilesSHA256'].items():
        file=(private/name).resolve(strict=True)
        assert file.is_relative_to(private) and hashlib.sha256(file.read_bytes()).hexdigest().upper()==value
for kind, count in [('video',(62 if linux else 59) if metadata else 28 if linux else 25),('live',23 if other else 13)]:
    path = private/f'{kind}-provenance/sync-provenance.json'
    entries = json.loads(path.read_text())['Entries']
    assert len(entries) == count and all(e['State'] == 'Purged' for e in entries)
    for entry in entries:
        directory = (fixture/pathlib.PurePosixPath(entry['Directory']).relative_to('/config')).resolve() if linux else pathlib.Path(entry['Directory']).resolve()
        assert directory.is_relative_to(fixture) and not directory.exists()
    ledgers[kind] = dict(Purged=len(entries), SHA256=hashlib.sha256(path.read_bytes()).hexdigest().upper())
result.update(StageOnly=True, ValidatedObservations=len(observations), TerminalLedgers=ledgers,
    SameLengthContentReplacementVerified=bool(same_length),
    NativeResultSHA256=hashlib.sha256(native.read_bytes()).hexdigest().upper(),
    Scope=result['Platform']+' '+version+': '+str(len(routes)//4)+' routes/four actors; decoded native progressive/universal/adaptive HLS'+('/live+legacy HLS; controlled absent subtitles' if other else '')+'; static source boundaries; HLS reference credential/profile revocation.',
    MetadataSnapshotControls=40 if metadata else 0,
    Remaining=['Full route/verb/options and provider inventory', 'Conversion I/O race/revocation/load across Windows/Linux',
        'Publication/journal/recovery and full original-content completion audit',
        'Bounded cancellation/load, client/range/codec/build compatibility', 'This matrix alone does not close any TODO/D requirement'])
a.output.write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
print('Recorded',len(observations),'verified observations; D remains open.')
