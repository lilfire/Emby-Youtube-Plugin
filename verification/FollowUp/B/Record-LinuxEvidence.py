"""Bind actual Linux Sync controls and native FFmpeg logs to the deployed DLL."""
import argparse,hashlib,json,pathlib,subprocess,re

root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--native',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args()
native=json.loads(a.native.read_text(encoding='utf-8-sig'))
assert native['Completed'] and native['Observations'] and all(row['Pass'] for row in native['Observations'])
assert native['Cleanup']=={'ContainerStopped':True}, 'Do not promote a failed cleanup'
fixture=a.fixture.resolve()
ledger=json.loads((fixture/'data/youtube-personal/sync-provenance.json').read_text())
assert len(ledger['Entries'])==4 and all(entry['State']=='Purged' for entry in ledger['Entries'])
assert sum(output['Original'] for entry in ledger['Entries'] for output in entry['Outputs'])==2
for entry in ledger['Entries']:
 for output in entry['Outputs']:
  if not output['Original']:
   path=fixture/pathlib.PurePosixPath(output['Path']).relative_to('/config')
   assert not path.exists()
logs=[path for path in (fixture/'logs').glob('ffmpeg-transcode*.txt') if re.search(r'/proc/[0-9]+/fd/[0-9]+',path.read_text(errors='replace'))]
assert len(logs)>=2
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
installed=fixture/'plugins/Emby.YouTubePlugin.dll'
assert digest(installed)==native['InstalledPluginSHA256']==digest(root/'bin/Release/net6.0/Emby.YouTubePlugin.dll')
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert build['PluginSHA256']==digest(installed)
assert all(digest(root/path)==value for path,value in build['SourceSHA256'].items()), 'Sources changed after candidate build'
sources=[*(root/'src').rglob('PersonalYouTube*.cs'),root/'Emby.YouTubePlugin.csproj',
 root/'verification/FollowUp/B/Run-LinuxSync.py',root/'verification/FollowUp/B/Prepare-Linux.py',
 root/'verification/FollowUp/B/Fixture/FollowUpBFixture.cs',pathlib.Path(__file__).resolve()]
result=dict(native,NativeControls=len(native['Observations']),NativeProvenancePurged=4,
 ConvertedOutputsGone=True,OriginalSourcesNotDeletedBySync=True,
 FrozenMemfdNativeFFmpegLogsSHA256={path.name:digest(path) for path in logs},
 SourceSHA256={str(path.relative_to(root)).replace('\\','/'):digest(path) for path in sources},
 ImageID=subprocess.check_output(['docker','image','inspect','emby/embyserver:4.10.1.0','--format','{{.Id}}'],text=True).strip(),
 Remaining=['active conversion/transport races, providers and full current-candidate regression','remaining B6-B9 and production installation'])
a.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
print(f"Recorded {result['NativeControls']} actual Linux native controls and {len(logs)} sealed-input FFmpeg executions.")
