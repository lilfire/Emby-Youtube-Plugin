"""Bind actual Linux live/FFmpeg/HTTP/restart results to code and teardown."""
import argparse,hashlib,json,pathlib,re,sqlite3,subprocess
root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser();p.add_argument('--fixture',type=pathlib.Path,required=True);p.add_argument('--native',type=pathlib.Path,required=True);p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args();fixture=a.fixture.resolve(strict=True)
native=json.loads(a.native.read_text(encoding='utf-8-sig'))
assert native['Completed'] and native['Cleanup']=={'ContainerStopped':True}
assert native['Platform']=='Linux' and native['RestartVerified'] and native['TranscodingVerified']
assert native['Observations'] and all(row['Pass'] for row in native['Observations'])
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
def local(path):
 target=(fixture/pathlib.PurePosixPath(path).relative_to('/config')).resolve()
 assert target.is_relative_to(fixture)
 return target
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert digest(fixture/'plugins/Emby.YouTubePlugin.dll')==native['InstalledPluginSHA256']==build['PluginSHA256']
assert all(digest(root/path)==value for path,value in build['SourceSHA256'].items())
assert all(digest(root/path)==value for path,value in build['FixtureSourceSHA256'].items())
assert digest(fixture/'plugins/FollowUpBFixture.dll')==build['FixtureDLLSHA256']
entries=json.loads((fixture/'data/youtube-personal/live-provenance/sync-provenance.json').read_text())['Entries']
assert len(entries)==6 and all(entry['State']=='Purged' for entry in entries)
assert all(not local(output['Path']).exists() for entry in entries for output in entry['Outputs'])
assert all(not local(entry['Directory']).exists() for entry in entries)
sources=json.loads((fixture/'data/youtube-personal/original-content-attestations.json').read_text())['Entries']
assert len(sources)==2 and all(not local(source['Path']).exists() for source in sources)
with sqlite3.connect((fixture/'data/library.db').as_uri()+'?mode=ro',uri=True) as db:
 assert all(db.execute('SELECT count(*) FROM MediaItems WHERE Id=?',(source['SourceId'],)).fetchone()[0]==0 for source in sources)
logs=[path for path in (fixture/'logs').glob('ffmpeg-transcode*.txt') if re.search(r'/proc/[0-9]+/fd/[0-9]+',path.read_text(errors='replace'))]
assert len(logs)>=2
harness=['verification/FollowUp/B/Run-LinuxLive.py','verification/FollowUp/B/Run-FinalLinux.ps1','verification/FollowUp/B/Prepare-Linux.py','verification/FollowUp/B/Record-LinuxLiveEvidence.py']
result=dict(native,BClosed=False,NativeControls=len(native['Observations']),CandidateBuild=build,
 LiveProvenancePurged=6,PrivateSourceRowsAndFilesAbsent=True,NativeResultSHA256=digest(a.native),
 HarnessSHA256={path:digest(root/path) for path in harness},
 NativeSealedInputFFmpegLogsSHA256={path.name:digest(path) for path in logs},
 ImageID=subprocess.check_output(['docker','image','inspect','emby/embyserver:4.10.1.0','--format','{{.Id}}'],text=True).strip())
a.output.write_text(json.dumps(result,indent=2)+'\n');print('Recorded actual native Linux live controls:',result['NativeControls'])
