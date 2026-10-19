"""Run a prepared, bounded operation without printing HA URLs or error echoes."""
import argparse,pathlib,sys,json,hashlib,importlib.util
HERE=pathlib.Path(__file__).resolve().parent
p=argparse.ArgumentParser();p.add_argument('script',choices=('Lilflix-Install.py','Lilflix-Private.py','Lilflix-Readback.py','Lilflix-Progress.py','Lilflix-Diagnostics.py','Lilflix-LatencyInstall.py','Lilflix-LatencyPrivate.py','Lilflix-LatencyReadback.py','Lilflix-LatencyProgress.py'));p.add_argument('mode');p.add_argument('--output',type=pathlib.Path,required=True);a=p.parse_args()
spec=importlib.util.spec_from_file_location('closure_remote',HERE.parents[1]/'FinishFive/Remote.py')
remote=importlib.util.module_from_spec(spec)
try:
    spec.loader.exec_module(remote)
    source=(HERE/a.script).read_text(encoding='utf-8')
    result=remote.execute(source.replace('TASK_MODE',repr(a.mode)))
    # Prepared scripts return only portable state, hashes, counts and timings.
    assert isinstance(result,dict)
    result['OperationSourceSHA256']=hashlib.sha256(source.encode()).hexdigest().upper()
    a.output.write_text(json.dumps(result,indent=2,ensure_ascii=False),encoding='utf-8')
    print(json.dumps(result,ensure_ascii=False))
except Exception as error:
    print(json.dumps(dict(Completed=False,ErrorType=type(error).__name__,Detail='Readback or bounded remote operation failed; no raw credential-bearing transport echo printed.')))
    raise SystemExit(1)
