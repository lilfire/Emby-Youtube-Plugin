"""Prepare reviewable scripts only; no transport, installation or server calls."""
import pathlib,ast,json,hashlib
HERE=pathlib.Path(__file__).resolve().parent
old='353EDCC71ED3F5590354B496EC3D3AAFD1ED2EE9E043DFD9C151636869B8B984'
new='F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A'
replacements={old:new,'emby-youtube-A-closure-deploy-20261016':'emby-youtube-A-latency-deploy-20261019','emby-youtube-A-closure-reviewed-deployment':'emby-youtube-A-latency-reviewed-deployment','youtube-A-closure-backups':'youtube-A-latency-backups','config.failed-A-closure-':'config.failed-A-latency-'}
install=(HERE/'Lilflix-Install.py').read_text()
for a,b in replacements.items():install=install.replace(a,b)
private=(HERE/'Lilflix-Private.py').read_text().replace(old,new).replace('A-closure','A-latency').replace('20261016','20261019')
for before,after in (
 ("'-w','\\n%{http_code}'","'-w','\\n%{time_total}\\n%{http_code}'"),
 ("raw,code=r.stdout.rsplit('\\n',1)","raw,http_seconds,code=r.stdout.rsplit('\\n',2)\n request.HttpMilliseconds=round(float(http_seconds)*1000,2)"),
 ("Status=code,Milliseconds=ms,Pass=", "Status=code,Milliseconds=ms,HttpMilliseconds=request.HttpMilliseconds,DockerAndClientOverheadMs=round(max(0,ms-request.HttpMilliseconds),2),Pass="),
 ("Status=code,Milliseconds=ms,ReturnedItems=", "Status=code,Milliseconds=ms,HttpMilliseconds=request.HttpMilliseconds,ReturnedItems=")):
 assert private.count(before)==1,before
 private=private.replace(before,after)
# Preserve cold HTTP timing before the following server-status read changes
# the helper's last-request timing. End-to-end timing remains the pass metric.
private=private.replace("after=call('YouTubePlugin/PersonalServerStatus',admin)['Lists']", "cold_http_ms=request.HttpMilliseconds\n after=call('YouTubePlugin/PersonalServerStatus',admin)['Lists']")
private=private.replace('Milliseconds=ms,HttpMilliseconds=request.HttpMilliseconds,ReturnedItems=', 'Milliseconds=ms,HttpMilliseconds=cold_http_ms,ReturnedItems=')
transfer=(HERE/'Transfer-Candidate.py').read_text().replace('Lilflix-Install.py','Lilflix-LatencyInstall.py').replace('emby-A-closure-20261016','emby-A-latency-20261019')
runner=(HERE/'Run-Transfer.py').read_text().replace(old,new).replace('Transfer-Candidate.py','Transfer-LatencyCandidate.py').replace('LILFLIX-CANDIDATE-TRANSFER.json','LILFLIX-LATENCY-TRANSFER.json')
readback=(HERE/'Lilflix-Readback.py').read_text().replace('import pathlib,json,subprocess,sqlite3,hashlib,datetime','import pathlib,json,subprocess,sqlite3,hashlib,datetime,shutil')
readback=readback.replace('print(json.dumps(dict(ReadOnly=True,',"config_bytes=int(subprocess.check_output(['du','-sb',str(root)],text=True).split()[0]);free_bytes=shutil.disk_usage(root).free\nprint(json.dumps(dict(ReadOnly=True,ConfigBytes=config_bytes,FreeBytes=free_bytes,SpaceForThreeConfigCopies=free_bytes>3*config_bytes,")
progress=(HERE/'Lilflix-Progress.py').read_text()
for a,b in replacements.items():progress=progress.replace(a,b)
sources={'Lilflix-LatencyInstall.py':install,'Lilflix-LatencyPrivate.py':private,'Transfer-LatencyCandidate.py':transfer,'Run-LatencyTransfer.py':runner,'Lilflix-LatencyReadback.py':readback,'Lilflix-LatencyProgress.py':progress}
for name,source in sources.items():
 ast.parse(source);(HERE/name).write_text(source,encoding='utf-8')
e=dict(PreparedOnly=True,NetworkCalls=0,CandidateSHA256=new,Files={name:hashlib.sha256(source.encode()).hexdigest().upper() for name,source in sources.items()})
(HERE/'LATENCY-DEPLOYMENT-PREPARATION.json').write_text(json.dumps(e,indent=2),encoding='utf-8')
print(json.dumps(e))
