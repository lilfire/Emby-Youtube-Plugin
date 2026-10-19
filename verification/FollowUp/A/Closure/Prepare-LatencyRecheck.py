"""Prepare one separately approved six-call recheck on the installed F62 DLL."""
import pathlib,ast,hashlib,json
HERE=pathlib.Path(__file__).resolve().parent
source=(HERE/'Lilflix-LatencyPrivate.py').read_text(encoding='utf-8')
source=source.replace('A-latency','A-latency-recheck').replace('emby-youtube-A-latency-private-20261019.json','emby-youtube-A-latency-recheck-private-20261019.json')
source=source.replace("elif mode=='warm':\n state=json.loads(statepath.read_text());user=state['Users']['a']", "elif mode=='warm':\n state=json.loads(statepath.read_text());assert not state.get('ColdStarted');state['ColdStarted']=True;save();user=state['Users']['a']")
source=source.replace("elif mode=='verify':\n state=json.loads(statepath.read_text());rows=[]", "elif mode=='verify':\n state=json.loads(statepath.read_text());assert not state.get('VerifyStarted');state['VerifyStarted']=True;save();rows=[]")
assert "state['VerifyStarted']=True" in source and "state['ColdStarted']=True" in source
ast.parse(source);(HERE/'Lilflix-LatencyRecheck.py').write_text(source,encoding='utf-8')
(HERE/'LATENCY-RECHECK-PREPARATION.json').write_text(json.dumps(dict(PreparedOnly=True,NetworkCalls=0,CandidateSHA256='F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A',ScriptSHA256=hashlib.sha256(source.encode()).hexdigest().upper(),SameInstalledDLL=True,NewStatePath=True,NewAccountPrefix=True,MaximumWarmItemsCalls=6,SingleVerifyGuard=True),indent=2),encoding='utf-8')
print('Prepared one guarded six-call recheck; no remote writes.')
