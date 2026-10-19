"""Use existing HA MCP config; never print credentials or raw service echoes."""
import datetime,json,pathlib,requests,shlex,tomllib,urllib.parse
HERE=pathlib.Path(__file__).resolve().parent
ctx=json.loads((HERE.parent/'ItemListGate404/bin/live-context.json').read_text())
u=urllib.parse.urlparse(ctx['base']);assert u.hostname=='127.0.0.1'
ctx['base']=urllib.parse.urlunparse((u.scheme,u.netloc,'/emby/','','',''))
ha=tomllib.loads(pathlib.Path('C:/Users/lilfire/.codex/config.toml').read_text(encoding='utf-8'))['mcp_servers']['ha']
def rpc(name,args):
    r=requests.post(ha['url'],json={'jsonrpc':'2.0','id':2,'method':'tools/call','params':{'name':name,'arguments':args}},headers={'Accept':'application/json, text/event-stream'},timeout=80)
    r.raise_for_status()
    d=json.JSONDecoder().raw_decode(r.text[r.text.index('data: ')+6:].lstrip())[0] if 'data: ' in r.text else r.json()
    assert 'error' not in d,'MCP protocol error'
    d=d['result']
    assert not d.get('isError'),'MCP tool error'
    return d.get('structuredContent') or json.loads(d['content'][0]['text'])

def execute(code,timeout=55):
 code=code.replace('TASK_ROOT',repr(ctx['root'])).replace('TASK_BASE',repr(ctx['base']))
 r=rpc('ha_call_service',{'domain':'ssh','service':'execute_command','data':{'device_id':[ctx['device']],'command':'python3 -c '+shlex.quote(code),'timeout':timeout},'return_response':True,'wait':False})
 results=r.get('service_response',{}).get('results',[])
 assert len(results)==1 and results[0].get('code')==0,'Remote command failed; inspect local protected diagnostic if needed'
 out=results[0]['stdout']
 return json.loads('\n'.join(out) if isinstance(out,list) else out)
if __name__=='__main__':
 print(json.dumps(execute(pathlib.Path(__import__('sys').argv[1]).read_text().replace('TASK_MODE',repr(__import__('sys').argv[2] if len(__import__('sys').argv)>2 else 'inspect'))),indent=2))
