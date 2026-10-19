"""Offline numeric playlist-state inspection in the stopped owned fixture."""
import pathlib,json,sqlite3,re,hashlib,datetime
HERE=pathlib.Path(__file__).resolve().parent
native=pathlib.Path('C:/git/.codex-worktrees/emby-A-latency-20261019/verification/WatchState/bin/emby-isolated')
assert (native/'.A-latency-owner').read_text(encoding='utf-8-sig').strip()=='Private native Windows A latency fixture 2026-10-19'
assert not (native/'server.pid').exists()
path=HERE/'LATENCY-WINDOWS-PLAYLISTS.json';e=json.loads(path.read_text())
failed=[o for o in e['Observations'] if not o['Pass']];assert len(failed)==1
item=failed[0]['NativeRows'];dbpath=native/'data/data/library.db'
db=sqlite3.connect('file:'+str(dbpath)+'?mode=ro',uri=True)
rows=list(db.execute('select ListItemEntryId,ListItemId,ListItemOrder from ListItems where ListId=?',(int(item['Id']),)));db.close()
logged=[]
started=datetime.datetime.fromisoformat(json.loads((HERE/'LATENCY-WINDOWS-RUN.json').read_text())['StartedUTC']).timestamp()
for log in (native/'data/logs').glob('embyserver*.txt'):
 if log.stat().st_mtime < started-5:continue
 for line in log.read_text(encoding='utf-8-sig',errors='replace').splitlines():
  if '/Playlists/'+item['Id']+'/' not in line:continue
  match=re.search(r'EntryIds=([0-9,]+)',line,re.I)
  if match:logged.append(match.group(1))
result=dict(OriginalRunPassed=False,OriginalFailure=failed[0],OriginalEvidenceSHA256=hashlib.sha256(path.read_bytes()).hexdigest().upper(),StoppedSQLiteSHA256=hashlib.sha256(dbpath.read_bytes()).hexdigest().upper(),FailedPlaylistRowsAfterStop=rows,NumericEntryIdsFromExistingLocalLogs=logged,PrivateBindingPreserved=item['Bound'] and item['Derived'],CauseProven=False,Scope='Stopped isolated Windows synthetic fixture only; no request retry or production change')
(HERE/'LATENCY-WINDOWS-REMOVAL-DIAGNOSTIC.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(result))
