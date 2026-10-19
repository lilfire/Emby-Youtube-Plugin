"""Transfer only the compiled public artifact through existing authorized SSH."""
import pathlib,sys,ast,base64,hashlib,json
sys.path.insert(0,str(pathlib.Path(__file__).resolve().parents[2]/'FinishFive'))
import Remote
HERE=pathlib.Path(__file__).resolve().parent
assign={n.targets[0].id:n.value for n in ast.parse((HERE/'Lilflix-LatencyInstall.py').read_text()).body if isinstance(n,ast.Assign) and isinstance(n.targets[0],ast.Name)}
work=ast.literal_eval(assign['work'].args[0]);purpose=ast.literal_eval(assign['purpose']);expected=ast.literal_eval(assign['expected'])
data=(pathlib.Path('C:/git/.codex-worktrees/emby-A-latency-20261019/bin/Release/net6.0/Emby.YouTubePlugin.dll')).read_bytes();assert hashlib.sha256(data).hexdigest().upper()==expected
Remote.execute('import pathlib,json\np=pathlib.Path('+repr(work)+')\nif p.exists():assert (p/"purpose").read_text()=='+repr(purpose)+'\nelse:p.mkdir(mode=0o700);(p/"purpose").write_text('+repr(purpose)+')\nassert not (p/"state.json").exists()\nprint(json.dumps(dict(Ready=True)))')
for offset in range(0,len(data),60000):
 code='import pathlib,base64,json\np=pathlib.Path('+repr(work)+')\nassert (p/"purpose").read_text()=='+repr(purpose)+'\nassert not (p/"state.json").exists()\nf=p/"candidate.transfer"\n'
 code+=('f.write_bytes(b"");f.chmod(0o600)\n' if offset==0 else '')
 code+='assert f.stat().st_size=='+str(offset)+'\nwith f.open("ab") as s:s.write(base64.b64decode('+repr(base64.b64encode(data[offset:offset+60000]).decode())+'))\nprint(json.dumps(dict(Written=f.stat().st_size)))'
 Remote.execute(code)
code='import pathlib,hashlib,json\np=pathlib.Path('+repr(work)+')\nf=p/"candidate.transfer"\nassert hashlib.sha256(f.read_bytes()).hexdigest().upper()=='+repr(expected)+'\nf.replace(p/"candidate.dll")\nprint(json.dumps(dict(Transferred=True,SHA256='+repr(expected)+')))'
print(json.dumps(Remote.execute(code)))
