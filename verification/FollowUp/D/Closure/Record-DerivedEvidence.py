"""Verify and preserve successful native derived subsets, including failed matrices."""
import argparse, hashlib, json, pathlib

p=argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,action='append',required=True)
p.add_argument('--output',type=pathlib.Path,required=True); a=p.parse_args()
root=pathlib.Path(__file__).resolve().parents[4]
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
runs=[]; candidates=set(); platforms=set(); covered=set(); revoked=set()
for supplied in a.fixture:
    fixture=supplied.resolve(strict=True)
    source=fixture/'derived-backpressure.json'; result=json.loads(source.read_text(encoding='utf-8-sig'))
    linux=result['Platform']=='Linux'; platforms.add(result['Platform'])
    assert ((fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin') and fixture.name.startswith('linux-source-derived-'))
        or fixture.parent==storage and fixture.name.startswith('d-closure-linux-derived-20261027-')) if linux else (fixture.parent==storage and fixture.name.startswith('d-closure-derived-20261027-'))
    assert result['SourcesUnchanged'] and all(result['Cleanup'].values()) and all(result['NativeCleanup'].values())
    assert result['Cleanup']['AllLiveBindingsPurged'] and result['NativeCleanup']['ServerStopped']
    if linux:
        export=json.loads((fixture/'private-export.json').read_text()); assert export['Filesystem']=='tmpfs' and export['FilesSHA256']
        for name,value in export['FilesSHA256'].items():
            file=(fixture/'terminal-private'/name).resolve(strict=True)
            assert file.is_relative_to(fixture/'terminal-private') and hashlib.sha256(file.read_bytes()).hexdigest().upper()==value
    entries=json.loads((fixture/('terminal-private' if linux else 'data/data/youtube-personal')/'live-provenance/sync-provenance.json').read_text())['Entries']
    assert entries and all(row['State']=='Purged' for row in entries)
    for entry in entries:
        directory=(fixture/pathlib.PurePosixPath(entry['Directory']).relative_to('/config')).resolve() if linux else pathlib.Path(entry['Directory']).resolve()
        assert directory.is_relative_to(fixture) and not directory.exists()
    production={k:v for k,v in result['SourceSHA256'].items() if '/' not in k}
    assert production and all(hashlib.sha256((root/k).read_bytes()).hexdigest().upper()==v for k,v in production.items())
    candidates.add(result['PluginSHA256'])
    successful=[]
    for transport in ('dynamic','universal','adaptive','legacy'):
        rows=[row for row in result['Observations'] if row.get('Transport') in (transport,transport+'-retry',transport+'-after-delete')]
        if not rows or not all(row['Passed'] for row in rows): continue
        names={row['Check'] for row in rows}
        common={'Actual derived reader stalls with Ready output before EOF',
                'B retains exact private bytes during derived IO',
                'Ordinary source retains exact bytes during derived IO',
                'B profile saves during unread derived body'}
        assert common<=names
        if result.get('RevocationOnly'):
            assert {'Profile deletion completes during unread derived body',
                    'Revoked derived body ends at exact authorized buffered prefix',
                    'Deleted owner cannot restart derived transport'}<=names
            revoked.add(transport)
        else:
            required={'Owner receives complete native derived output','Actual owner derived response decodes','Derived output denies another actor'}
            required.add('Aborted finite derived writer releases conversion and source' if transport in ('dynamic','universal') else 'Owner can retry HLS reference after client abort')
            assert required<=names
            assert {row.get('Actor') for row in rows if row['Check']=='Derived output denies another actor'}=={'foreign','serverkey'}
            if transport=='dynamic':
                assert all(any(row['Check']==name and row['Passed'] for row in result['Observations']) for name in
                    ('Unrelated native metadata changes during the active derived body','Large owner body remains valid after unrelated native mutation'))
            covered.add(transport)
        for row in rows:
            decoded=row.get('Decoded')
            if decoded:
                artifact=(fixture/decoded['Artifact']).resolve(strict=True)
                assert artifact.is_relative_to(fixture) and decoded['ProbeExit']==decoded['DecodeExit']==0
                assert artifact.stat().st_size==decoded['Bytes'] and hashlib.sha256(artifact.read_bytes()).hexdigest().upper()==decoded['SHA256']
            elif row['Check']=='Revoked derived body ends at exact authorized buffered prefix':
                artifact=(fixture/row['Artifact']).resolve(strict=True)
                assert artifact.is_relative_to(fixture) and hashlib.sha256(artifact.read_bytes()).hexdigest().upper()==row['SHA256']
        successful.append(transport)
    assert successful
    runs.append(dict(Fixture=fixture.name,SourceResultSHA256=hashlib.sha256(source.read_bytes()).hexdigest().upper(),
        SourceMatrixCompleted=result['Completed'],SuccessfulTransportSubsets=successful,RevocationOnly=result.get('RevocationOnly',False),
        SourceFailures=[row for row in result['Observations'] if not row['Passed']],Evidence=result))
assert len(candidates)==len(platforms)==1 and covered=={'dynamic','universal','adaptive','legacy'} and revoked
evidence=dict(Completed=True,DClosed=False,Scope=next(iter(platforms))+' finite derived TCP backpressure, client abort and selected profile revocation',
    PluginSHA256=next(iter(candidates)),PositiveTransports=sorted(covered),ProfileRevocationTransports=sorted(revoked),Runs=runs,
    Remaining='Remaining D route/provider/IO/race/client/build requirements; platform scope is explicit above')
assert a.output.resolve().parent==pathlib.Path(__file__).resolve().parent and not a.output.exists()
a.output.write_text(json.dumps(evidence,indent=2)+'\n')
print(json.dumps(dict(Completed=True,DClosed=False,PositiveTransports=sorted(covered),ProfileRevocationTransports=sorted(revoked))))
