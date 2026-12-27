"""Validate the real HTTP admission matrix; do not claim native body/load coverage."""
import argparse, hashlib, json, pathlib

root=pathlib.Path(__file__).resolve().parents[4]
p=argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,required=True); p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args(); fixture=a.fixture.resolve(strict=True)
assert fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin') and not a.output.exists()
result=json.loads((fixture/'owner-wait.json').read_text(encoding='utf-8-sig'))
assert result['Completed'] and not result['DClosed'] and result['FixtureHeldOwnerGate'] and result['SourcesUnchanged']
assert result['Platform'] in ('Windows','Linux')
assert result['NativeCleanup'] and all(value is True for value in result['NativeCleanup'].values())
assert all(hashlib.sha256((root/name).read_bytes()).hexdigest().upper()==digest for name,digest in result['SourceSHA256'].items())
plugins=fixture/('plugins' if result['Platform']=='Linux' else 'data/plugins')
assert hashlib.sha256((plugins/'Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper()==result['PluginSHA256']
assert hashlib.sha256((plugins/'FollowUpBFixture.dll').read_bytes()).hexdigest().upper()==result['FixtureSHA256']
rows=result['Observations']; assert len(rows)==16 and all(row['Passed'] for row in rows)
timeout=next(row for row in rows if row['Check']=='Actual HTTP mutation returns ProfileBusy at production timeout')
assert timeout['Status']==503 and 29<=timeout['ElapsedSeconds']<35
cancel=next(row for row in rows if row['Check']=='TCP reset cancels queued mutation while original holder remains')
assert 0<=cancel['ElapsedSeconds']<5
if result['Platform']=='Linux':
    exported=json.loads((fixture/'private-export.json').read_text()); assert exported['Filesystem']=='tmpfs' and exported['FilesSHA256']
    for name,digest in exported['FilesSHA256'].items(): assert hashlib.sha256((fixture/'terminal-private'/name).read_bytes()).hexdigest().upper()==digest
result['NativeResultSHA256']=hashlib.sha256((fixture/'owner-wait.json').read_bytes()).hexdigest().upper()
result['FixtureName']=fixture.name
result['Scope']='Actual native 4.10.1.0 HTTP profile mutation admission and TCP reset while queued; fixture holds real owner gate; private B and ordinary media controls'
result['Remaining']=['Native writer/body backpressure and abort variants','Sustained concurrency/load','Other lock/source/IO boundaries','Full D1-D4/D6-D7 verification']
a.output.write_text(json.dumps(result,indent=2)+'\n')
print('Verified 16 native owner-wait controls; D6 remains open')
