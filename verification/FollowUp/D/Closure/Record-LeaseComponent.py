"""Record the focused real-duration owner admission component matrix."""
import argparse, hashlib, json, pathlib
parser=argparse.ArgumentParser()
parser.add_argument('--output',type=pathlib.Path,required=True)
parser.add_argument('--result',type=pathlib.Path)
options=parser.parse_args()
root=pathlib.Path(__file__).resolve().parents[4]
test=root/'verification/PersonalYouTubeStore'
raw=options.result or test/'bin/results.json'
if options.result: assert raw.resolve(strict=True).parent==pathlib.Path(__file__).resolve().parent/'bin'
result=json.loads(raw.read_text(encoding='utf-8-sig'))
assert result['Completed'] and result['Count']==37 and len(result['Checks'])==37 and result['TestDataGone']
def digest(path): return hashlib.sha256(path.read_bytes()).hexdigest().upper()
candidate=digest(root/'bin/Release/net6.0/Emby.YouTubePlugin.dll')
assert candidate==digest(test/'bin/Release/net8.0/Emby.YouTubePlugin.dll')
paths=list((root/'src').rglob('*.cs'))+list(root.glob('*.csproj'))+list(test.glob('*.cs'))+list(test.glob('*.csproj'))
result.update(RawSHA256=digest(raw),PluginSHA256=candidate,TestAssemblySHA256=digest(test/'bin/Release/net8.0/PersonalYouTubeVerification.dll'),
    SourceSHA256={path.relative_to(root).as_posix():digest(path) for path in sorted(paths)},DClosed=False,
    Scope='Windows production components only; real 30-second wait; synthetic native task; no native TCP body or load claim')
output=options.output.resolve()
assert output.parent==pathlib.Path(__file__).resolve().parent and not output.exists(),'Preserve previous evidence'
assert len(set(result['Checks']))==37
for label in ['Completing A cannot overwrite revocation or B\'s attestation',
              'Cancellation after a copied chunk removes exactly the partial input',
              'Actual profile monitor times out after thirty seconds',
              'Real asynchronous storage admission is bounded without inventing capacity',
              'Both cancelled mutations leave the on-disk profile unchanged']:
    assert label in result['Checks']
output.write_text(json.dumps(result,indent=2)+'\n')
print('Verified 37 production admission, cancellation and lifetime controls')
