"""Select only live-contract signatures/hashes from the local native audit."""
import argparse,hashlib,json,pathlib,re
root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser();p.add_argument('--audit',type=pathlib.Path,required=True);p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args();audit=json.loads(a.audit.read_text())
sources=sorted((root/'src').rglob('PersonalYouTubeLive*.cs'))
pins={value for path in sources for value in re.findall(r'"([A-F0-9]{64})"',path.read_text())}
selected={row['Hash']:row for row in audit if row.get('Hash') in pins}
assert set(selected)==pins, 'A live runtime pin is absent from the native audit'
contracts=[{key:row[key] for key in ('Assembly','Type','Method','Hash','Parameters')} for row in selected.values()]
digest=lambda path:hashlib.sha256(path.read_bytes()).hexdigest().upper()
result=dict(Scope='Native IL/signature audit only. Actual transport, conversion and revocation are recorded separately.',BClosed=False,
 Contracts=sorted(contracts,key=lambda row:(row['Assembly'],row['Type'],row['Method'])),
 SourceSHA256={path.name:digest(path) for path in sources},AuditSHA256=digest(a.audit))
a.output.write_text(json.dumps(result,indent=2)+'\n');print('Recorded pinned native live contracts:',len(contracts))
