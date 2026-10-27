"""Verify concrete HEAD/OPTIONS coverage without claiming all D routes closed."""
import argparse, hashlib, json, pathlib
p=argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True); a=p.parse_args()
root=pathlib.Path(__file__).resolve().parents[4]; fixture=a.fixture.resolve(strict=True)
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
assert fixture.parent==storage and fixture.name.startswith('d-closure-verbs-20261027-')
native=fixture/'transport-baseline.json'; result=json.loads(native.read_text(encoding='utf-8-sig'))
assert result['Completed'] and result['VerbMatrix'] and result['Platform']=='Windows' and result['ArtifactMatched'] and result['HarnessStable']
assert all(result['Cleanup'].values()) and all(result['NativeCleanup'].values()) and result['NativeCleanup']['ServerStopped']
assert all(hashlib.sha256((root/name).read_bytes()).hexdigest().upper()==value for name,value in result['CandidateBuild']['SourceSHA256'].items())
rows=result['Observations']; verbs=[row for row in rows if row.get('Label')=='Native alternative-entry verb preserves authority']
routes={row['Route'] for row in verbs}; assert len(routes)==13 and len(verbs)==104
assert all(row['Pass'] for row in rows if 'Pass' in row)
for route in routes:
    selected=[row for row in verbs if row['Route']==route]
    assert {(row['Verb'],row['Actor']) for row in selected}=={(verb,actor) for verb in ('HEAD','OPTIONS') for actor in ('a','b','anonymous','serverkey')}
    assert all(row['Status'] in (401,403,404) and row['Bytes']==0 and not row['EntityHeaders'] and not row['MediaContentType']
        for row in selected if row['Verb']=='HEAD' and row['Actor']!='a')
    assert all(row['Bytes']==0 for row in selected if row['Verb']=='OPTIONS'), 'Only empty native OPTIONS responses support this scope'
get_rows=[row for row in rows if 'ForeignIsolation' in row]
assert len(get_rows)==52 and all(row['ForeignIsolation'] for row in get_rows if row['Actor']!='a')
decoded=[row['DecodedResponse'] for row in get_rows if row['Actor']=='a' and 'DecodedResponse' in row]
assert len(decoded)==4 and all(row['Decoded'] and row['ProbeExit']==row['DecodeExit']==0 for row in decoded)
for row in get_rows:
    if 'DecodedResponse' in row:
        artifact=fixture/'received-transports'/(str(rows.index(row)+1)+'.media')
        assert hashlib.sha256(artifact.read_bytes()).hexdigest().upper()==row['DecodedResponse']['SHA256']
purged=[row for row in rows if row.get('Label')=='Finite native HEAD immediately purges its temporary leases']
assert len(purged)==4 and all(row['NewEntries']==2 and set(row['States'])=={'Purged'} for row in purged)
ledger=json.loads((fixture/'data/data/youtube-personal/live-provenance/sync-provenance.json').read_text())['Entries']
assert ledger and all(row['State']=='Purged' for row in ledger)
for row in ledger:
    directory=pathlib.Path(row['Directory']).resolve()
    assert directory.is_relative_to(fixture) and not directory.exists()
evidence=dict(Completed=True,DClosed=False,Scope='13 concrete Windows route/query variants: GET, HEAD and OPTIONS actor matrix; not all declared D routes',
    NativeResultSHA256=hashlib.sha256(native.read_bytes()).hexdigest().upper(),RouteVariants=13,VerbActorChecks=104,
    NativeHEADContentLength='Native dynamic HEAD retains its estimate; this is not exact converted GET length evidence',
    SourceResult=result,Remaining='Issued HLS segment verbs, provider/discovery/control routes, route/options inventory, Linux and remaining D requirements')
assert a.output.resolve().parent==pathlib.Path(__file__).resolve().parent and not a.output.exists()
a.output.write_text(json.dumps(evidence,indent=2)+'\n')
print('Verified 13 route/query variants, 104 HEAD/OPTIONS actor checks, 4 decoded GET responses and immediate HEAD lease cleanup; D remains open')
