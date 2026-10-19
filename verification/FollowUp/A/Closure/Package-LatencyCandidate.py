"""Portable review package, explicit evidence and source allowlist; no private bin state."""
import pathlib,json,hashlib,zipfile
HERE=pathlib.Path(__file__).resolve().parent
WORK=pathlib.Path('C:/git/.codex-worktrees/emby-A-latency-20261019')
def digest(b):return hashlib.sha256(b).hexdigest().upper()
manifest=json.loads((HERE/'LATENCY-RELEASE-MANIFEST.json').read_text(encoding='utf-8'))
files={'Emby.YouTubePlugin.dll':(WORK/'bin/Release/net6.0/Emby.YouTubePlugin.dll').read_bytes(),'review/LATENCY-RELEASE-MANIFEST.json':(HERE/'LATENCY-RELEASE-MANIFEST.json').read_bytes()}
assert digest(files['Emby.YouTubePlugin.dll'])==manifest['CandidateSHA256']
for row in manifest['Evidence']+manifest['ComponentEvidence']+manifest['Diagnostics']+manifest['ReviewFiles']:
 data=(HERE/row['File']).read_bytes();assert digest(data)==row['SHA256']
 files['review/'+row['File']]=data
for name,value in manifest['ProductionInputs'].items():
 data=(WORK/name).read_bytes();assert digest(data)==value
 files['source/'+name]=data
for name in ('NATIVE-TRANSITIVE-ROUTES.json.gz','Build-LatencyManifest.py','Package-LatencyCandidate.py','Test-AudioInitialized.py','Test-PlaylistContract.py','LATENCY-PLAYLIST-CONSISTENCY-DIAGNOSTIC.json','LATENCY-WINDOWS-REMOVAL-DIAGNOSTIC.json'):
 files['review/'+name]=(HERE/name).read_bytes()
files['review/PACKAGE.json']=json.dumps(dict(Status='F62-local-review-production-approval-pending',ProductionDLLSHA256=manifest['CandidateSHA256'],ChapterAClosed=False,Files={name:digest(data) for name,data in files.items()}),indent=2).encode()
target=HERE/'bin/review-candidate/Emby.YouTubePlugin-A-F62C10A8-review.zip'
assert not target.exists(),'Preserve already-issued review package'
target.parent.mkdir(parents=True,exist_ok=True)
with zipfile.ZipFile(target,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as z:
 for name,data in sorted(files.items()):
  info=zipfile.ZipInfo(name,date_time=(2026,10,19,0,0,0));info.compress_type=zipfile.ZIP_DEFLATED;info.external_attr=0o600<<16;z.writestr(info,data)
with zipfile.ZipFile(target) as z:
 assert z.testzip() is None and set(z.namelist())==set(files)
 for name,data in files.items():assert z.read(name)==data
result=dict(Archive=str(target.resolve()),ArchiveSHA256=digest(target.read_bytes()),ProductionDLLSHA256=manifest['CandidateSHA256'],Bytes=target.stat().st_size,Files=len(files),ReadbackMatched=True,Deployed=False,ChapterAClosed=False)
(HERE/'LATENCY-REVIEW-PACKAGE-EVIDENCE.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(result))
