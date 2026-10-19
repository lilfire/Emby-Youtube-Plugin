"""Package one already-tested DLL for review; never builds or deploys."""
import pathlib,json,hashlib,zipfile,datetime
HERE=pathlib.Path(__file__).resolve().parent
WORK=pathlib.Path('C:/git/.codex-worktrees/emby-A-closure-20261016')
def digest(data):return hashlib.sha256(data).hexdigest().upper()
manifest=json.loads((HERE/'RELEASE-MANIFEST.json').read_text())
candidate=(WORK/'bin/Release/net6.0/Emby.YouTubePlugin.dll').read_bytes()
assert digest(candidate)==manifest['CandidateSHA256']
files={'Emby.YouTubePlugin.dll':candidate}
for name in ('RELEASE-MANIFEST.json','REPORT.md','SUPPORT-CONTRACT.md','LILFLIX-CANDIDATE-PLAN.md','ROUTE-CLOSURE.csv','NATIVE-TRANSITIVE-ROUTES.json.gz','ROUTE-GRAPH-EVIDENCE.json','WINDOWS-RELEASE-CLEANUP.json','LILFLIX-CURRENT-READBACK.json'):
    files['review/'+name]=(HERE/name).read_bytes()
for row in manifest['Evidence']+manifest['ComponentEvidence']:
    data=(HERE/row['File']).read_bytes();assert digest(data)==row['SHA256']
    files['review/evidence/'+row['File']]=data
files['review/PACKAGE.json']=json.dumps(dict(Status='candidate-for-review-not-broad-alpha-approval',ProductionDLLSHA256=manifest['CandidateSHA256'],SourceCommit=manifest['GitHead'],WorkingTreeDirty=manifest['WorkingTreeDirty'],Files={name:digest(data) for name,data in files.items()},Scope='Local chapter A review artifact. Not deployed. Native observations and SDK controls are separate. Read support contract and concrete Lilflix plan.'),indent=2).encode()
target=HERE/'bin/review-candidate';target.mkdir(parents=True,exist_ok=True)
archive=target/'Emby.YouTubePlugin-A-353EDCC7-review.zip'
with zipfile.ZipFile(archive,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as z:
    for name,data in sorted(files.items()):
        info=zipfile.ZipInfo(name,date_time=(2026,10,19,0,0,0));info.compress_type=zipfile.ZIP_DEFLATED;info.external_attr=0o600<<16
        z.writestr(info,data)
with zipfile.ZipFile(archive) as z:
    assert z.testzip() is None
    assert set(z.namelist())==set(files)
    for name,data in files.items():assert z.read(name)==data
evidence=dict(Archive=str(archive.resolve()),ArchiveSHA256=digest(archive.read_bytes()),ProductionDLLSHA256=manifest['CandidateSHA256'],Bytes=archive.stat().st_size,Files=len(files),ReadbackMatched=True,Deployed=False,Status='candidate-for-review-not-broad-alpha-approval')
(HERE/'REVIEW-PACKAGE-EVIDENCE.json').write_text(json.dumps(evidence,indent=2),encoding='utf-8')
print(json.dumps(evidence))
