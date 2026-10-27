"""Verify actual wire HEAD/OPTIONS on issued native HLS references."""
import argparse, hashlib, json, pathlib
p=argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True); a=p.parse_args()
root=pathlib.Path(__file__).resolve().parents[4]; fixture=a.fixture.resolve(strict=True)
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
assert fixture.parent==storage and fixture.name.startswith('d-closure-verbs-20261027-')
source=fixture/'transport-baseline.json'; result=json.loads(source.read_text(encoding='utf-8-sig'))
assert all(result[name] for name in ('Completed','HlsVerbsOnly','OtherHls','VerbMatrix','ArtifactMatched','HarnessStable'))
assert result['Platform']=='Windows' and all(result['Cleanup'].values()) and all(result['NativeCleanup'].values())
assert result['NativeCleanup']['ServerStopped']
harness=root/'verification/FollowUp/D/Closure/Probe-Transport.py'
assert hashlib.sha256(harness.read_bytes()).hexdigest().upper()==result['HarnessSHA256']
assert all(hashlib.sha256((root/name).read_bytes()).hexdigest().upper()==value for name,value in result['CandidateBuild']['SourceSHA256'].items())
rows=result['Observations']; assert len(rows)==149 and all(row['Pass'] for row in rows)
verbs=[row for row in rows if row['Label']=='Issued HLS verb preserves authority and native HEAD semantics']
assert len(verbs)==64 and all(row['Bytes']==0 for row in verbs)
assert {row['Transport'] for row in verbs}=={'Adaptive','LiveLegacyVideo','LiveLegacyAudio'}
assert all(not row['EntityHeaders'] and not row['MediaContentType'] for row in verbs if row['Actor']!='a' or row['Verb']=='OPTIONS')
heads=[row for row in verbs if row['DeclaredHEAD'] and row['Verb']=='HEAD' and row['Actor']=='a']
assert len(heads)==3 and all(row['Status']==200 and int(row['ContentLength'])==row['ExpectedSegmentLength']>0 for row in heads)
segments=[row for row in rows if row['Label']=='Owner receives and decodes actual native HLS segment']
assert len(segments)==6
for row in segments:
    decoded=row['DecodedResponse']; assert row['Status']==200 and decoded['Decoded'] and decoded['ProbeExit']==decoded['DecodeExit']==0
    artifact=fixture/'received-transports'/('hls-'+str(rows.index(row))+'.media')
    assert artifact.stat().st_size==decoded['Bytes'] and hashlib.sha256(artifact.read_bytes()).hexdigest().upper()==decoded['SHA256']
assert {tuple(s['Codec'] for s in row['DecodedResponse']['Streams']) for row in segments if row['Transport']=='Adaptive'}=={('h264','aac'),('aac',)}
old=[row for row in rows if row['Label']=='Old issued HLS verb reveals no media or validators after deletion']
assert len(old)==24 and {row['Verb'] for row in old}=={'GET','HEAD','OPTIONS'}
assert all(row['Bytes']==0 for row in old if row['Verb'] in ('HEAD','OPTIONS'))
for label in ('Profile deletion completes after issued HLS verb matrix','b retains exact native owner bytes','Ordinary native source stays exact after HLS owner deletion'):
    assert any(row['Label']==label for row in rows)
for kind in ('video','live'):
    entries=json.loads((fixture/f'data/data/youtube-personal/{kind}-provenance/sync-provenance.json').read_text())['Entries']
    assert entries and all(row['State']=='Purged' for row in entries)
    for row in entries:
        directory=pathlib.Path(row['Directory']).resolve()
        assert directory.is_relative_to(fixture) and not directory.exists()
proof=dict(Completed=True,DClosed=False,Scope='Windows adaptive and legacy video/audio HLS issued references; wire HEAD, OPTIONS and profile revocation',
    Observations=149,IssuedVerbChecks=64,DecodedSegments=6,PostDeleteVerbChecks=24,HEADObservedOnActualTCP=True,
    DeclaredSegmentHEAD='Three native hls1 HEAD responses: exact segment lengths and no wire body',
    UndeclaredHEAD='Legacy/variant HEAD can retain native 404/405; no owner HEAD support inferred from rejection',
    NativeResultSHA256=hashlib.sha256(source.read_bytes()).hexdigest().upper(),SourceResult=result,
    Remaining='Remaining D route/provider/race/IO/client/build requirements and Linux derived matrix')
assert a.output.resolve().parent==pathlib.Path(__file__).resolve().parent and not a.output.exists()
a.output.write_text(json.dumps(proof,indent=2)+'\n'); print('Verified 149 native HLS observations including actual TCP HEAD and old-reference denial; D remains open')
