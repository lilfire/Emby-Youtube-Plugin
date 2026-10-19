"""Transfer the approved public DLL, suppressing credential-bearing errors."""
import pathlib,runpy,contextlib,io,json,hashlib,datetime
HERE=pathlib.Path(__file__).resolve().parent
try:
    output=io.StringIO()
    with contextlib.redirect_stdout(output):runpy.run_path(str(HERE/'Transfer-Candidate.py'),run_name='__main__')
    result=json.loads(output.getvalue().strip().splitlines()[-1])
    assert result['Transferred'] and result['SHA256']=='353EDCC71ED3F5590354B496EC3D3AAFD1ED2EE9E043DFD9C151636869B8B984'
    result['TransferSourceSHA256']=hashlib.sha256((HERE/'Transfer-Candidate.py').read_bytes()).hexdigest().upper()
    result['ReadUTC']=datetime.datetime.now(datetime.timezone.utc).isoformat()
    (HERE/'LILFLIX-CANDIDATE-TRANSFER.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
    print(json.dumps(result))
except Exception as error:
    print(json.dumps(dict(Transferred=False,ErrorType=type(error).__name__)))
    raise SystemExit(1)
