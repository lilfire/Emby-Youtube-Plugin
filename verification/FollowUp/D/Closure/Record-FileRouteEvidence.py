"""Verify completed raw-file route matrices, native cleanup and retained ledgers."""
import argparse, hashlib, json, pathlib

p=argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,required=True); p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args(); root=pathlib.Path(__file__).resolve().parents[4]; fixture=a.fixture.resolve(strict=True)
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
from FixturePaths import owned
assert owned(fixture,'d-closure-file-20261027-','d-closure-linux-derived-20261027-')
source=fixture/'file-route.json'; result=json.loads(source.read_text(encoding='utf-8-sig')); linux=result['Platform']=='Linux'
assert result['Completed'] and result['IsolationPassed'] and result['SourcesUnchanged'] and all(result['Cleanup'].values())
assert all(hashlib.sha256((root/k).read_bytes()).hexdigest().upper()==v for k,v in result['SourceSHA256'].items())
cleanup=json.loads((fixture/('client-cleanup.json' if linux else 'native-cleanup.json')).read_text(encoding='utf-8-sig'))
assert cleanup and all(cleanup.values()) and cleanup['ServerStopped']
variants={'Canonical','Extended','DotSegment'} if result['Aliases'] else {'Canonical'}
assert result['FixtureStable'] and result['PluginSHA256']==result['CandidateBuild']['PluginSHA256']
assert result['TestFixtureDLLSHA256']==hashlib.sha256((pathlib.Path(__file__).parent/'Fixture/bin/Release/net6.0/FollowUpBFixture.dll').read_bytes()).hexdigest().upper()
origin=fixture
if result['Aliases'] and any(row['PathVariant']=='ShortName' for row in result['Observations']):
    import tempfile
    origin=pathlib.Path(tempfile.gettempdir()).resolve()/('Emby-D-ShortNames-'+fixture.name[-2:])/'bin/d'/fixture.name
    assert pathlib.Path(json.loads((fixture/'preparation.json').read_text())['Destination'])==origin
    variants.add('ShortName')
rows=result['Observations']; assert rows and all(row['Passed'] for row in rows)
for kind in ('PrivateOriginal','PrivateSidecar','PublicSidecar'):
    for variant in variants:
        selected=[r for r in rows if r['PathKind']==kind and r['PathVariant']==variant]
        assert len(selected)==4 and {r['Actor'] for r in selected}=={'a','b','serverkey','anonymous'}
for row in rows:
    deny=row['PathKind']=='PrivateSidecar' or row['PathKind']=='PrivateOriginal' and row['Actor']!='a'
    assert (row['Status'] in (401,403,404) and not row['EntityHeaders'] and not row['MatchesExpected']) if deny else (
        row['Status']==200 and row['MatchesExpected'] and row['SHA256']==row['ExpectedSHA256'] and row['Bytes']>0)
private=fixture/('terminal-private' if linux else 'data/data/youtube-personal')
export_count=None
if linux:
    export=json.loads((fixture/'private-export.json').read_text()); assert export['Filesystem']=='tmpfs' and export['FilesSHA256']
    for name,sha in export['FilesSHA256'].items():
        path=(private/name).resolve(strict=True); assert path.is_relative_to(private) and hashlib.sha256(path.read_bytes()).hexdigest().upper()==sha
    export_count=len(export['FilesSHA256'])
ledgers=[]
for path in private.rglob('sync-provenance.json'):
    entries=json.loads(path.read_text())['Entries']; assert all(row['State']=='Purged' for row in entries)
    for entry in entries:
        directory=(fixture/pathlib.PurePosixPath(entry['Directory']).relative_to('/config')).resolve() if linux else pathlib.Path(entry['Directory']).resolve()
        assert directory.is_relative_to(origin) and not directory.exists() and not (fixture/directory.relative_to(origin)).exists()
    ledgers.append(dict(Path=path.relative_to(private).as_posix(),PurgedEntries=len(entries)))
assert ledgers and sum(x['PurgedEntries'] for x in ledgers)>0
evidence=dict(Completed=True,DClosed=False,Scope=result['Platform']+' native raw-file original authority and synthetic private sidecar rejection; public controls; tested path variants explicit. Full D route/verb/revocation/race/IO/client/build scope remains open.',
    Fixture=fixture.name,SourceResultSHA256=hashlib.sha256(source.read_bytes()).hexdigest().upper(),Evidence=result,NativeCleanup=cleanup,
    Ledgers=ledgers,VerifiedExportFiles=export_count,TestedVariants=sorted({r['PathVariant'] for r in rows}),
    ShortNameExercised=any(r['PathVariant']=='ShortName' for r in rows))
assert a.output.resolve().parent==pathlib.Path(__file__).resolve().parent and not a.output.exists()
a.output.write_text(json.dumps(evidence,indent=2)+'\n')
print(json.dumps(dict(Completed=True,Observations=len(rows),TestedVariants=evidence['TestedVariants'],ShortNameExercised=evidence['ShortNameExercised'])))
