"""Validate actual native 64 MiB TCP backpressure and five-minute abort load."""
import argparse, hashlib, json, pathlib
root=pathlib.Path(__file__).resolve().parents[4]
p=argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,required=True); p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args(); fixture=a.fixture.resolve(strict=True)
from FixturePaths import owned as owned_fixture
external=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve()
external_owned=owned_fixture(fixture,'d-closure-pressure-20261027-') and fixture.name.removeprefix('d-closure-pressure-20261027-').isdigit()
assert (fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin') or external_owned) and not a.output.exists()
result=json.loads((fixture/'backpressure.json').read_text(encoding='utf-8-sig'))
assert result['Completed'] and not result['DClosed'] and result['SourcesUnchanged'] and result['RealTCP'] and result['ReaderObservationOnly']
assert result['Platform'] in ('Linux','Windows') and result['FixtureBufferedSource'] and result['SourceBytes']==67108864 and result['RequestedLoadSeconds']>=300
linux=result['Platform']=='Linux'; plugins=fixture/('plugins' if linux else 'data/plugins')
if not linux:
    assert result['ReplacementStats']['WindowsReplaceTimeouts']==0
assert result['NativeCleanup'] and all(value is True for value in result['NativeCleanup'].values())
assert result['Cleanup'] and all(value is True for value in result['Cleanup'].values())
for name,digest in result['SourceSHA256'].items(): assert hashlib.sha256((root/name).read_bytes()).hexdigest().upper()==digest
for name,key in [('Emby.YouTubePlugin.dll','PluginSHA256'),('FollowUpBFixture.dll','FixtureSHA256')]:
    assert hashlib.sha256((plugins/name).read_bytes()).hexdigest().upper()==result[key]
rows=result['Observations']; assert rows and all(row['Passed'] for row in rows)
stalls=[row for row in rows if row['Check']=='Unread native transport demonstrably stalls before EOF']
assert {row['Transport'] for row in stalls}=={'video','audio','download'}
for row in stalls:
    assert row['ReadPositions'] and all(128<=position<67108864 for position in row['ReadPositions'].values())
    assert set(row['NativeStates'])==set(row['ReadPositions']) and all(value=='Ready' for value in row['NativeStates'].values())
for row in [row for row in rows if row['Check']=='Actual unread native body reaches backpressure']:
    assert row['NativeStates'] and all(value=='Ready' for value in row['NativeStates'].values())
aborts=[row for row in rows if row['Check']=='Actual native client abort releases every source binding']
assert len(aborts)==3 and {row['Action'] for row in aborts}=={'Shutdown','Reset'} and all(row['ElapsedSeconds']<10 for row in aborts)
revoked=[row for row in rows if row['Check']=='Revoked native body ends at authorized buffered prefix']
assert {row['Stage'] for row in revoked}=={'Disabled','Credential','Deleted'}
source=fixture/'d-pressure/PrivateNativeVideo_a_large.mp4'; assert source.stat().st_size==67108864
for row in revoked:
    payload=(fixture/'received-backpressure'/(row['Stage']+'.bin')).read_bytes()
    assert 128<=len(payload)==row['ReceivedBytes']<=row['ReadBound']<67108864
    assert hashlib.sha256(payload).hexdigest().upper()==row['SHA256']
    with source.open('rb') as expected: assert payload==expected.read(len(payload))
restored=[row for row in rows if row['Check']=='Restored owner receives exact native range']
assert {row['Stage'] for row in restored}=={'Reenabled','NewCredential'}
assert all(row['Status']==206 and row['Bytes']==1048576 for row in restored)
load=result['Load']; assert load['Workers']==2 and load['ElapsedSeconds']>=300 and len(load['Cycles'])==2 and min(load['Cycles'])>=10
assert len(load['Checkpoints'])>=30 and load['Checkpoints'][-1]['ElapsedSeconds']>=295
controls=[row for row in rows if row['Check']=='B profile persists without waiting for unread A' and row['Stage']=='Load']
assert result['EmbyVersion']=='4.10.1.0' and len(controls)==len(load['Checkpoints'])
bindings=set()
for index,point in enumerate(load['Checkpoints']):
    assert point['Cycles']==[index+1,index+1] and point['ResetWorker']==index%2 and point['Purged']
    assert not point['Held'] and point['Waiting']==0
    assert len(point['ReadPositions'])==2 and set(point['NativeStates'])==set(point['ReadPositions'])
    assert all(x=='Ready' for x in point['NativeStates'].values())
    assert all(128<=x<result['SourceBytes'] for x in point['ReadPositions'].values())
    assert point['ReadPositions'].keys()==point['DuringControl'].keys()==point['EndPositions'].keys()
    assert all(value<=point['DuringControl'][k]<=point['EndPositions'][k]<result['SourceBytes']
        for k,value in point['ReadPositions'].items())
    assert not bindings.intersection(point['ReadPositions'])
    bindings.update(point['ReadPositions'])
assert len(bindings)==sum(load['Cycles'])
assert len(controls)>=30 and all(row['ElapsedSeconds']<3 for row in controls)
for name in ('Private B remains exact during native backpressure','Ordinary native source remains exact during backpressure'):
    assert len([row for row in rows if row['Check']==name and row['Stage']=='Load'])==len(controls)
personal=fixture/'terminal-private' if linux else fixture/'data/data/youtube-personal'
if linux:
    exported=json.loads((fixture/'private-export.json').read_text()); assert exported['Filesystem']=='tmpfs' and exported['FilesSHA256']
    for name,digest in exported['FilesSHA256'].items(): assert hashlib.sha256((personal/name).read_bytes()).hexdigest().upper()==digest
entries=json.loads((personal/'video-provenance/sync-provenance.json').read_text())['Entries']
assert entries and all(entry['State']=='Purged' for entry in entries)
assert bindings<={str(e['Identity']['JobItemId']) for e in entries if e['Identity']['SourceId']==int(result['Published']['a'])}
assert sum(entry['Identity']['SourceId']==int(result['Published']['a']) for entry in entries)>=sum(load['Cycles'])+8
for entry in entries:
    if linux: assert entry['Directory'].startswith('/config/') and not (fixture/entry['Directory'][8:]).exists()
    else:
        target=pathlib.Path(entry['Directory']).resolve(); assert target.is_relative_to(fixture/'data/private-live/static-video') and not target.exists()
result['Scope']=result['Platform']+' 4.10.1.0; actual native static video/audio/download TCP bodies; real 64 MiB original with MP4 prefix and zero padding; actual shutdown/reset and authority revocation; observed production read position; five-minute two-client abort workload'
result['RawSHA256']=hashlib.sha256((fixture/'backpressure.json').read_bytes()).hexdigest().upper()
result['FixtureName']=fixture.name
a.output.write_text(json.dumps(result,indent=2)+'\n')
print('Verified native backpressure, revocation and',sum(load['Cycles']),'load aborts')
