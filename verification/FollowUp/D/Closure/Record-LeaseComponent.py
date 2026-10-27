"""Record the focused real-duration owner admission component matrix."""
import hashlib, json, pathlib
root=pathlib.Path(__file__).resolve().parents[4]
test=root/'verification/PersonalYouTubeStore'
result=json.loads((test/'bin/results.json').read_text(encoding='utf-8-sig'))
assert result['Completed'] and result['Count']==19 and len(result['Checks'])==19 and result['TestDataGone']
def digest(path): return hashlib.sha256(path.read_bytes()).hexdigest().upper()
candidate=digest(root/'bin/Release/net6.0/Emby.YouTubePlugin.dll')
assert candidate==digest(test/'bin/Release/net8.0/Emby.YouTubePlugin.dll')
paths=list(root.glob('*.cs'))+list(root.glob('*.csproj'))+list(test.glob('*.cs'))+list(test.glob('*.csproj'))
result.update(PluginSHA256=candidate,TestAssemblySHA256=digest(test/'bin/Release/net8.0/PersonalYouTubeVerification.dll'),
    SourceSHA256={path.relative_to(root).as_posix():digest(path) for path in sorted(paths)},DClosed=False,
    Scope='Windows production components only; real 30-second wait; synthetic native task; no native TCP body or load claim')
output=pathlib.Path(__file__).resolve().parent/'WINDOWS-OWNER-WAIT-COMPONENT-EVIDENCE.json'
assert not output.exists() or output.stat().st_size==0,'Preserve previous evidence'
output.write_text(json.dumps(result,indent=2)+'\n')
print('Verified 19 production owner-wait component controls; D6 remains open')
