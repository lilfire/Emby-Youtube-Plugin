"""Invoke the one bounded retry with safe portable receipt output."""
import pathlib,importlib.util,json,hashlib
HERE=pathlib.Path(__file__).resolve().parent
try:
 spec=importlib.util.spec_from_file_location('retry_remote',HERE.parents[1]/'FinishFive/Remote.py');remote=importlib.util.module_from_spec(spec);spec.loader.exec_module(remote)
 source=(HERE/'Lilflix-LatencyRetryB.py').read_text(encoding='utf-8');result=remote.execute(source)
 result['OperationSourceSHA256']=hashlib.sha256(source.encode()).hexdigest().upper()
 (HERE/'LILFLIX-LATENCY-PRIVATE-B-RETRY.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
 print(json.dumps(result))
except Exception as e:
 print(json.dumps(dict(Completed=False,ErrorType=type(e).__name__)));raise SystemExit(1)
