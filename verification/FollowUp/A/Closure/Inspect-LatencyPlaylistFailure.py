"""Inspect only the stopped, task-owned synthetic SQLite snapshot."""
import json,sqlite3,pathlib,hashlib
HERE=pathlib.Path(__file__).resolve().parent
failed=HERE/'LATENCY-PLAYLIST-CONTRACT-FIRST-FAILURE.json'
e=json.loads(failed.read_text())
assert e['Isolation']['ProductionMounts'] is False and all(e['Cleanup'].values())
snapshot=HERE/'bin/LATENCY-PLAYLIST-CONTRACT-first-library.db'
db=sqlite3.connect('file:'+str(snapshot.resolve())+'?mode=ro',uri=True)
schema={name:[r[1] for r in db.execute('pragma table_info('+name+')')] for name in ('MediaItems','ListItems')}
playlists=list(db.execute('select Id,Name from MediaItems where Name like ?',('A-closure-contract-%',)))
rows=list(db.execute('select * from ListItems'))
b=[identifier for identifier,name in playlists if name=='A-closure-contract-b'];assert len(b)==1
count=db.execute('select count(*) from ListItems where ListId=?',b).fetchone()[0]
replay=json.loads((HERE/'LATENCY-PLAYLIST-CONTRACT.json').read_text())
assert replay['Completed'] and all(o['Pass'] for o in replay['Observations'])
result=dict(OriginalRunPassed=False,OriginalFailure=e['Observations'][-1],OriginalEvidenceSHA256=hashlib.sha256(failed.read_bytes()).hexdigest().upper(),StoppedSQLiteSHA256=hashlib.sha256(snapshot.read_bytes()).hexdigest().upper(),FailedPlaylistRowsAfterStop=count,OriginalAssertionFieldValuesRecorded=False,OriginalCombinedPredicateFields=['Total','Items','Bound','Derived'],OriginalBindingFilesCaptured=False,CauseProven=False,ReplayPassed=True,ReplayControls=len(replay['Observations']),ReplayEvidenceSHA256=hashlib.sha256((HERE/'LATENCY-PLAYLIST-CONTRACT.json').read_bytes()).hexdigest().upper(),ReplayEmptyReadbacks=[o['NativeRows'] for o in replay['Observations'] if 'removal empties rows' in o['Label']],SameDLL=e['ArtifactReadback']['Before']['Plugin']==replay['ArtifactReadback']['Before']['Plugin'],ProductionChangeBetweenRuns=False,OriginalCleanupVerified=all(e['Cleanup'].values()),ReplayCleanupVerified=all(replay['Cleanup'].values()),Interpretation='First immediate native readback failed one combined condition; later stopped SQLite was empty. Expanded-state replay passed. No cause or universal native immediate-consistency guarantee is established.')
(HERE/'LATENCY-PLAYLIST-CONSISTENCY-DIAGNOSTIC.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(result))
