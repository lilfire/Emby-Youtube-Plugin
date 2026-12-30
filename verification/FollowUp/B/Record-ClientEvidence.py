"""Record the real CLI client and its actual native Windows encoder input."""
import argparse, hashlib, json, pathlib, re

root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--native',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args()
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
native=json.loads(a.native.read_text(encoding='utf-8-sig'))
assert native['Completed'] and native['ArtifactMatched'] and all(r['Pass'] for r in native['Observations'])
assert native['Cleanup'] and all(native['Cleanup'].values())
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert all(digest(root/path)==value for path,value in build['SourceSHA256'].items())
assert digest(a.fixture/'data/plugins/Emby.YouTubePlugin.dll')==build['PluginSHA256']
logs=[path for path in (a.fixture/'data/logs').glob('ffmpeg-transcode*.txt')
      if re.search(r'\.private-inputs[\\/][a-f0-9]{32}\.mp4',path.read_text(errors='replace'))]
assert logs, 'Require evidence of the actual native FFmpeg input'
for quality in ('original','custom'):
 cache=a.fixture/('download-'+quality)
 manifest=json.loads((cache/'download.json').read_text())
 assert manifest['Stage']=='Cached' and manifest['ReportedTransferred']
 assert digest(cache/manifest['File'])==manifest['SHA256']
paths=[pathlib.Path(__file__).resolve(),root/'verification/FollowUp/B/Run-DownloadClient.ps1',root/'verification/FollowUp/B/DownloadClient.py']
result=dict(native,NativeControls=len(native['Observations']),CandidateBuild=build,
 NativeFFmpegLogsSHA256={path.name:digest(path) for path in logs},
 HarnessSHA256={str(path.relative_to(root)).replace('\\','/'):digest(path) for path in paths})
a.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
print('Recorded actual client controls:',result['NativeControls'])
