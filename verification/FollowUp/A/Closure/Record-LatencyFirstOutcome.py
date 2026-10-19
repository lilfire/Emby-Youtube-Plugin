"""Preserve the completed first F62 production run, including its failed sample."""
import pathlib,json,hashlib
HERE=pathlib.Path(__file__).resolve().parent
def read(name):return json.loads((HERE/name).read_text(encoding='utf-8'))
names=('APPROVAL','TRANSFER','STAGE','INSTALL-START','INSTALL-STATUS','INSTALL-READBACK','PRIVATE-BEGIN','PRIVATE-POLL','PRIVATE-COLD','PRIVATE-EVIDENCE','PRIVATE-CLEANUP','FINAL-READBACK','PRIVATE-FIRST-POLL-FAILURE','PRIVATE-FAILURE','PRIVATE-B-RETRY')
receipts={n:read('LILFLIX-LATENCY-'+n+'.json') for n in names}
e=receipts['PRIVATE-EVIDENCE'];rows=[r for r in e['Checks'] if r['Route']=='Items?Limit=12']
assert len(rows)==6 and e['AllPrivateControlsPassed'] and not e['AllItemsUnderOneSecond']
assert sum(r['UnderOneSecond'] for r in rows)==5 and max(r['Milliseconds'] for r in rows)==1271.87
assert receipts['INSTALL-STATUS']['BackupVerified'] and receipts['INSTALL-STATUS']['Completed']
assert receipts['PRIVATE-CLEANUP']['SensitiveRunStateRemoved'] and receipts['PRIVATE-CLEANUP']['TestAccountsRemoved']==2
result=dict(ChapterAClosed=False,FirstF62RunAllSixWarmItemsUnderOneSecond=False,AllPrivateControlsPassed=True,WarmItemsMilliseconds=[r['Milliseconds'] for r in rows],HttpMilliseconds=[r['HttpMilliseconds'] for r in rows],CleanupVerified=True,InstalledCandidateSHA256=e['PluginSHA256'].upper(),Evidence=[dict(File='LILFLIX-LATENCY-'+n+'.json',SHA256=hashlib.sha256((HERE/('LILFLIX-LATENCY-'+n+'.json')).read_bytes()).hexdigest().upper()) for n in names])
(HERE/'LILFLIX-LATENCY-FIRST-OUTCOME.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
old=HERE/'REPORT-BEFORE-F62-INSTALL.md';assert not old.exists();old.write_bytes((HERE/'REPORT.md').read_bytes())
(HERE/'REPORT.md').write_text((HERE/'LILFLIX-LATENCY-RESULT.md').read_text(encoding='utf-8')+'\n\nTidligere status: [353-historikk](REPORT-BEFORE-F62-INSTALL.md). Lokal\n[F62-rapport](LATENCY-REPORT.md) og [manifest](LATENCY-RELEASE-MANIFEST.json).\n',encoding='utf-8')
print(json.dumps(dict(FirstRunPreserved=True,AllSixPassed=False,PassedSamples=5,CleanupVerified=True)))
