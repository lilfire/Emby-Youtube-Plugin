"""Bind Windows/Linux hash-only live-history component results to their sources."""
import argparse, hashlib, json, pathlib, subprocess

root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--windows',type=pathlib.Path,required=True)
p.add_argument('--linux',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args()
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
platforms={name:json.loads(path.read_text(encoding='utf-8-sig')) for name,path in [('Windows',a.windows),('Linux',a.linux)]}
assert all(result['BClosed'] is False and result['Passed']==len(result['Rows'])==20
    and all(row['Pass'] for row in result['Rows']) for result in platforms.values())
sources=['src/Emby/Live/PersonalYouTubeLiveHistory.cs','src/Emby/Sync/PersonalYouTubeSyncLedger.cs',
    'src/Personal/Storage/PersonalYouTubeDirectoryIdentity.cs','verification/FollowUp/B/LiveHistory/LiveHistory.csproj',
    'verification/FollowUp/B/LiveHistory/Program.cs','verification/FollowUp/B/Record-LiveHistoryEvidence.py']
result=dict(Scope='Hash-only durable classification component; no native live access, transport or production-installation claim',
    BClosed=False,ProductionEnabled=False,Platforms=platforms,
    ComponentDLLSHA256=digest(root/'verification/FollowUp/B/LiveHistory/bin/Release/net8.0/LiveHistory.dll'),
    ResultSHA256=dict(Windows=digest(a.windows),Linux=digest(a.linux)),
    SourceSHA256={path:digest(root/path) for path in sources},
    LinuxImageID=subprocess.check_output(['docker','image','inspect','mcr.microsoft.com/dotnet/runtime:8.0','--format','{{.Id}}'],text=True).strip())
a.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
print('Recorded 20 Windows and 20 Linux live-history component controls.')
