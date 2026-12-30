"""Bind actual generation/native-ID/Sync reuse controls to a candidate."""
import argparse,hashlib,json,pathlib
root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--native',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args()
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
native=json.loads(a.native.read_text(encoding='utf-8-sig'))
assert native['Completed'] and native['ArtifactMatched'] and native['ManualLibraryGone']
assert native['Cleanup'] and all(native['Cleanup'].values())
assert all(r.get('IsolationPass',True) for r in native['Observations'])
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert all(digest(root/path)==value for path,value in build['SourceSHA256'].items())
assert digest(a.fixture/'data/plugins/Emby.YouTubePlugin.dll')==build['PluginSHA256']
paths=[pathlib.Path(__file__).resolve(),root/'verification/FollowUp/B/Run-Reuse.ps1',root/'verification/FollowUp/B/Fixture/FollowUpBFixture.cs']
result=dict(native,NativeObservations=len(native['Observations']),CandidateBuild=build,
 HarnessSHA256={str(path.relative_to(root)).replace('\\','/'):digest(path) for path in paths})
a.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
print('Recorded native reuse observations:',result['NativeObservations'])
