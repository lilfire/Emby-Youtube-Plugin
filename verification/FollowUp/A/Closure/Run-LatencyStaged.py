"""One new bounded run, separate approval and receipts; stored HA connection."""
import pathlib,json,hashlib,importlib.util,argparse
HERE=pathlib.Path(__file__).resolve().parent
p=argparse.ArgumentParser();p.add_argument('mode',choices=('quiet','begin','start-b','poll','warm','verify','cleanup'));a=p.parse_args()
try:
 if a.mode in ('begin','start-b','warm','verify'):
  approval=json.loads((HERE/'LILFLIX-LATENCY-STAGED-APPROVAL.json').read_text());assert approval['Approved'] and approval['CandidateSHA256']=='F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A'
 if a.mode in ('begin','start-b','warm','verify'):
  quiet=json.loads((HERE/'LILFLIX-LATENCY-STAGED-QUIET.json').read_text());assert quiet['QuietPrecondition']
 spec=importlib.util.spec_from_file_location('recheck_remote',HERE.parents[1]/'FinishFive/Remote.py');remote=importlib.util.module_from_spec(spec);spec.loader.exec_module(remote)
 source=(HERE/('Lilflix-LatencyQuiet.py' if a.mode=='quiet' else 'Lilflix-LatencyStaged.py')).read_text(encoding='utf-8')
 result=remote.execute(source.replace('TASK_MODE',repr(a.mode)));result['OperationSourceSHA256']=hashlib.sha256(source.encode()).hexdigest().upper()
 suffix={'quiet':'QUIET','begin':'BEGIN','start-b':'START-B','poll':'POLL','warm':'COLD','verify':'EVIDENCE','cleanup':'CLEANUP'}[a.mode]
 output=HERE/('LILFLIX-LATENCY-STAGED-'+suffix+'.json')
 if a.mode in ('begin','start-b','warm','verify'):assert not output.exists(),'Preserve prior run, never overwrite'
 output.write_text(json.dumps(result,indent=2),encoding='utf-8');print(json.dumps(result))
except Exception as error:
 print(json.dumps(dict(Completed=False,ErrorType=type(error).__name__)));raise SystemExit(1)
