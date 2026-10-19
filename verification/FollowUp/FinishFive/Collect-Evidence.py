"""Bind only successful final controls, retaining availability failures explicitly."""
import pathlib,json,hashlib,datetime,statistics
HERE=pathlib.Path(__file__).resolve().parent
ROOT=HERE.parents[2]
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
def read(path):return json.loads(path.read_text(encoding="utf-8-sig"))
SNAPSHOT=HERE/"bin/candidate/sources"
plugin=digest(HERE/"bin/candidate/Emby.YouTubePlugin.dll")
files=["NATIVE-EVIDENCE","PATCH-EVIDENCE","RECOVERY-EVIDENCE","PENDING-RECOVERY-EVIDENCE","PERSON-SCALE-EVIDENCE","PERSON-MUTATION-EVIDENCE","LOAD-EVIDENCE","WINDOWS-EVIDENCE","COMPONENT-EVIDENCE","METADATA-EVIDENCE","SCOPE-EVIDENCE","KNOWN-RUNTIME","OTHER-BUILD-RUNTIME","OTHER-BUILD-NATIVE-EVIDENCE"]
evidence={}
for name in files:
 path=HERE/(name+".json");d=read(path)
 assert d.get("Completed",d.get("Result",{}).get("Completed")),name
 assert d.get("PluginSHA256",d.get("PluginHash",d.get("ProductionDLLSHA256")))==plugin,name+" DLL"
 rows=d.get("Observations",d.get("Checks",d.get("Result",{}).get("Observations",[])))
 assert all(r.get("Pass",r.get("IsolationPass",r.get("Verified",True))) for r in rows),name+" controls"
 if "Cleanup" in d:assert all(d["Cleanup"].values()),name+" cleanup"
 for field in ["SourceSHA256","TestSourceSHA256"]:
  for f,h in d.get(field,{}).items():
   q=SNAPSHOT/f
   assert q.exists() and digest(q)==h.upper(),name+" changed source "+f
 evidence[path.name]=dict(SHA256=digest(path),Controls=len(rows))
for name in ["LILFLIX-INSTALL-EVIDENCE","LILFLIX-FINAL-EVIDENCE","LILFLIX-FINAL-CLEANUP"]:
 path=HERE/(name+".json");d=read(path)
 if name.endswith("INSTALL-EVIDENCE"):assert d.get("Completed") and d.get("BackupVerified") and d.get("PluginSHA256")==plugin
 elif name.endswith("FINAL-EVIDENCE"):assert d.get("AllPrivateControlsPassed") and d.get("AllItemsUnderOneSecond") and d.get("PluginSHA256","").upper()==plugin
 else:assert d.get("TestAccountsRemoved")==2 and all(d[k] for k in ["TestLibrariesRemoved","PrivateMediaAndBufferFilesRemoved","RetiredPrivateReferencesDenied","SensitiveRunStateRemoved"])
 evidence[path.name]=dict(SHA256=digest(path))
load=read(HERE/"LOAD-EVIDENCE.json")
summary=dict(Completed=True,UpdatedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),PluginSHA256=plugin,Evidence=evidence,
 Limitations=dict(SustainedAvailabilityFailures=load["AvailabilityFailures"],BroadPersonsCountTimedOut=True,UniversalDiscoverySupport=False,PowerLossProof=False),
 Sources={str(p.relative_to(SNAPSHOT)):digest(p) for p in sorted(SNAPSHOT.rglob("*.cs"))},
 ConcurrentWorkspaceChanges={str(p.relative_to(SNAPSHOT)):digest(ROOT/p.relative_to(SNAPSHOT)) for p in sorted(SNAPSHOT.rglob("*.cs")) if (ROOT/p.relative_to(SNAPSHOT)).exists() and digest(ROOT/p.relative_to(SNAPSHOT))!=digest(p)},
 Runners={str(p.relative_to(ROOT)):digest(p) for p in sorted(HERE.glob("*.py"))},
 Reports={str(p.relative_to(ROOT)):digest(p) for p in [ROOT/"TODO.md",HERE/"REPORT.md",HERE/"LILFLIX-PLAN.md"]})
(HERE/"SUMMARY.json").write_text(json.dumps(summary,indent=2),encoding="utf-8")
print(json.dumps(dict(Completed=True,BoundEvidence=len(evidence),PluginSHA256=plugin,AvailabilityFailures=load["AvailabilityFailures"])))
