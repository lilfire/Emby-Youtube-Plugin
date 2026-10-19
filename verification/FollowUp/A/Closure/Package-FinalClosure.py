"""Portable final evidence, preserving the original frozen local review archive."""
import pathlib,json,hashlib,zipfile
HERE=pathlib.Path(__file__).resolve().parent
def digest(b):return hashlib.sha256(b).hexdigest().upper()
def read(name):return json.loads((HERE/name).read_text(encoding='utf-8'))
final=read('A-CLOSURE-FINAL-MANIFEST.json');assert final['ChapterAClosed']
review=read('LATENCY-REVIEW-PACKAGE-EVIDENCE.json');original=pathlib.Path(review['Archive']).read_bytes();assert digest(original)==review['ArchiveSHA256']
files={'local-review/Emby.YouTubePlugin-A-F62C10A8-review.zip':original}
with zipfile.ZipFile(pathlib.Path(review['Archive'])) as z:files['Emby.YouTubePlugin.dll']=z.read('Emby.YouTubePlugin.dll')
assert digest(files['Emby.YouTubePlugin.dll'])==final['CandidateSHA256']
names={'REPORT.md','A-CLOSURE-FINAL-MANIFEST.json','A-CLOSURE-DOCUMENTATION.json','LATENCY-REVIEW-PACKAGE-EVIDENCE.json','Build-LatencyClosure.py','Finalize-LatencyDocs.py','Package-FinalClosure.py','LILFLIX-LATENCY-FIRST-OUTCOME.json','Lilflix-LatencyStaged.py','Run-LatencyStaged.py','Lilflix-LatencyQuiet.py','LILFLIX-LATENCY-STAGED-QUIET-POST-PUBLICATION-BUSY.json'}
def collect(value):
 if isinstance(value,dict):
  if 'File' in value and 'SHA256' in value:
   name=value['File'];assert pathlib.Path(name).name==name and pathlib.Path(name).suffix in ('.json','.md','.py')
   assert digest((HERE/name).read_bytes())==value['SHA256'];names.add(name)
  for x in value.values():collect(x)
 elif isinstance(value,list):
  for x in value:collect(x)
collect(final);collect(read('LILFLIX-LATENCY-FIRST-OUTCOME.json'))
for name in names:files['evidence/'+name]=(HERE/name).read_bytes()
files['PACKAGE.json']=json.dumps(dict(ChapterAClosed=True,ProductionDLLSHA256=final['CandidateSHA256'],Scope=final['Scope'],Files={name:digest(data) for name,data in files.items()}),indent=2).encode()
target=HERE/'bin/review-candidate/Emby.YouTubePlugin-A-F62C10A8-verified.zip';assert not target.exists()
with zipfile.ZipFile(target,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as z:
 for name,data in sorted(files.items()):
  info=zipfile.ZipInfo(name,date_time=(2026,10,19,0,0,0));info.compress_type=zipfile.ZIP_DEFLATED;info.external_attr=0o600<<16;z.writestr(info,data)
with zipfile.ZipFile(target) as z:
 assert z.testzip() is None and set(z.namelist())==set(files)
 for name,data in files.items():assert z.read(name)==data
result=dict(Archive=str(target.resolve()),ArchiveSHA256=digest(target.read_bytes()),Bytes=target.stat().st_size,Files=len(files),ReadbackMatched=True,ChapterAClosed=True,ProductionDLLSHA256=final['CandidateSHA256'])
(HERE/'FINAL-CLOSURE-PACKAGE-EVIDENCE.json').write_text(json.dumps(result,indent=2),encoding='utf-8');print(json.dumps(result))
