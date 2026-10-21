"""Bind real active-encoder interruptions and durable cleanup to a build."""
import argparse,hashlib,json,pathlib,re
root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--native',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args()
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
native=json.loads(a.native.read_text(encoding='utf-8-sig'))
assert native['Completed'] and all(r['Pass'] for r in native['Observations'])
assert native['Cleanup']=={'ContainerStopped':True}
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert all(digest(root/path)==value for path,value in build['SourceSHA256'].items())
assert digest(a.fixture/'plugins/Emby.YouTubePlugin.dll')==native['InstalledPluginSHA256']==build['PluginSHA256']
ledger=json.loads((a.fixture/'data/youtube-personal/sync-provenance.json').read_text())['Entries']
assert len(ledger)>=4 and all(e['State']=='Purged' for e in ledger)
for entry in ledger:
 path=pathlib.PurePosixPath(entry['Directory'])
 assert not (a.fixture/path.relative_to('/config')).exists()
logs=[path for path in (a.fixture/'logs').glob('ffmpeg-transcode*.txt')
      if re.search(r'/proc/[0-9]+/fd/[0-9]+',path.read_text(errors='replace'))]
assert len(logs)>=len(ledger)
paths=[pathlib.Path(__file__).resolve(),root/'verification/FollowUp/B/Run-LinuxInterruptions.py']
result=dict(native,NativeControls=len(native['Observations']),CandidateBuild=build,
 PurgedInterruptedJobs=len(ledger),NativeFFmpegLogsSHA256={path.name:digest(path) for path in logs},
 HarnessSHA256={str(path.relative_to(root)).replace('\\','/'):digest(path) for path in paths})
a.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
print('Recorded real interruption controls:',result['NativeControls'])
