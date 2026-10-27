"""Verify actual private/public native encoder stop authority and cleanup."""
import argparse, hashlib, json, pathlib

p=argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,required=True); p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args(); root=pathlib.Path(__file__).resolve().parents[4]; fixture=a.fixture.resolve(strict=True)
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
assert fixture.parent==storage and fixture.name.startswith('d-closure-stop-20261027-')
source=fixture/'encoding-stop.json'; result=json.loads(source.read_text(encoding='utf-8-sig'))
inputs=json.loads((fixture/'encoding-stop-inputs.json').read_text(encoding='utf-8-sig'))
assert result['Completed'] and result['ArtifactMatched'] and result['EncodingStopVerified'] and result['ProductionEnabled']
assert result['Cleanup'] and all(result['Cleanup'].values()) and result['Cleanup']['ServerStopped']
rows=result['Observations']; assert rows and all(r['Pass'] for r in rows)
assert {r['OwnerStopVerb'] for r in rows if r['Label']=='Actual owner can request native encoder stop'}=={'Delete','Post'}
assert len([r for r in rows if r['Label']=='Captured private FFmpeg process has actually exited'])==2
for actor in ('b','serverkey','anonymous'):
    for verb in ('Delete','Post'):
        selected=[r for r in rows if r['Label']==actor+' cannot stop A actual encoder through '+verb]
        assert len(selected)==2 and all(r['ActiveNativeEncoders']==1 and not r['PendingCompleted'] and r['Status'] in (401,403,404) for r in selected)
for name in ('Public native owner stop remains supported','Public native stop actually terminates captured FFmpeg process',
             'Public original retains exact bytes after native encoder stop'):
    assert any(r['Label']==name for r in rows)
for group in (inputs['Candidate']['SourceSHA256'],inputs['HarnessSHA256'],inputs['FixtureSourceSHA256']):
    assert group and all(hashlib.sha256((root/k).read_bytes()).hexdigest().upper()==v for k,v in group.items())
assert hashlib.sha256((fixture/'data/plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper()==inputs['Candidate']['PluginSHA256']
assert hashlib.sha256((fixture/'data/plugins/FollowUpBFixture.dll').read_bytes()).hexdigest().upper()==inputs['FixtureSHA256']
ledgers=[]
for path in (fixture/'data/data/youtube-personal').rglob('sync-provenance.json'):
    entries=json.loads(path.read_text())['Entries']; assert all(e['State']=='Purged' for e in entries)
    for entry in entries:
        directory=pathlib.Path(entry['Directory']).resolve(); assert directory.is_relative_to(fixture) and not directory.exists()
    ledgers.append(dict(Path=path.relative_to(fixture).as_posix(),PurgedEntries=len(entries)))
assert ledgers and sum(x['PurgedEntries'] for x in ledgers)>0
evidence=dict(Completed=True,DClosed=False,Scope='Windows actual finite file-backed private live encoders: both stop verbs, foreign/forged/wildcard controls, owner stop; actual public encoder stop and B/public bytes. Other provider/route/race/IO/client/build requirements remain open.',
    Fixture=fixture.name,SourceResultSHA256=hashlib.sha256(source.read_bytes()).hexdigest().upper(),Inputs=inputs,Evidence=result,Ledgers=ledgers)
assert a.output.resolve().parent==pathlib.Path(__file__).resolve().parent and not a.output.exists()
a.output.write_text(json.dumps(evidence,indent=2)+'\n')
print(json.dumps(dict(Completed=True,Observations=len(rows),PurgedBindings=sum(x['PurgedEntries'] for x in ledgers))))
