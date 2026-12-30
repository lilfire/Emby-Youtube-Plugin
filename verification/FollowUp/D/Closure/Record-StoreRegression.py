"""Record the full component regression after aligning journal read semantics."""
import argparse, hashlib, json, pathlib
parser=argparse.ArgumentParser(); parser.add_argument('--output',type=pathlib.Path)
parser.add_argument('--result',type=pathlib.Path)
options=parser.parse_args()
root=pathlib.Path(__file__).resolve().parents[4]; test=root/'verification/PersonalYouTubeStore'
raw=options.result or test/'bin/results.json'
if options.result: assert raw.resolve(strict=True).parent==pathlib.Path(__file__).resolve().parent/'bin'
result=json.loads(raw.read_text(encoding='utf-8-sig'))
assert result['Completed'] and result['Count']==229 and len(result['Checks'])==229 and result['TestDataGone']
assert 'A blocked cancellation callback does not retain the shared job monitor' in result['Checks']
assert 'Replacement A remains queued until the previous task ends' in result['Checks']
def digest(path): return hashlib.sha256(path.read_bytes()).hexdigest().upper()
candidate=digest(root/'bin/Release/net6.0/Emby.YouTubePlugin.dll')
assert candidate==digest(test/'bin/Release/net8.0/Emby.YouTubePlugin.dll')
assert any('Missing required journal quarantines A and B' in name for name in result['Checks'])
assert any('Journal recovery preserves old denial and B positive control'==name for name in result['Checks'])
paths=list((root/'src').rglob('*.cs'))+list(root.glob('*.csproj'))+list(test.glob('*.cs'))+list(test.glob('*.csproj'))
result.update(RawSHA256=digest(raw),PluginSHA256=candidate,TestAssemblySHA256=digest(test/'bin/Release/net8.0/PersonalYouTubeVerification.dll'),
    SourceSHA256={path.relative_to(root).as_posix():digest(path) for path in sorted(paths)},DClosed=False,
    Scope='Windows production component suite; includes real 30-second owner admission, journal read quarantine/public classification and matching restore; no native source race or crash-recovery claim')
output=options.output or pathlib.Path(__file__).resolve().parent/'WINDOWS-STORE-COMPONENT-REGRESSION-EVIDENCE.json'
assert not output.exists(),'Preserve previous evidence'
output.write_text(json.dumps(result,indent=2)+'\n')
print('Verified 229 production component controls')
