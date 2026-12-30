"""Record actual Windows native Sync controls, cleanup and encoder inputs."""
import argparse,hashlib,json,pathlib,re
root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--native',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args()
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
native=json.loads(a.native.read_text(encoding='utf-8-sig'))
assert native['Completed'] and native['ArtifactReadback']['Matched'] and native['Extended']
assert all(r['Pass'] for r in native['Observations']) and all(native['Cleanup'].values())
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert all(digest(root/path)==value for path,value in build['SourceSHA256'].items())
assert digest(a.fixture/'data/plugins/Emby.YouTubePlugin.dll')==build['PluginSHA256']
entries=json.loads((a.fixture/'data/data/youtube-personal/sync-provenance.json').read_text())['Entries']
assert len(entries)==4 and all(e['State']=='Purged' for e in entries)
assert all(not pathlib.Path(o['Path']).exists() for e in entries for o in e['Outputs'] if not o['Original'])
logs=[path for path in (a.fixture/'data/logs').glob('ffmpeg-transcode*.txt')
      if re.search(r'\.private-inputs[\\/][a-f0-9]{32}\.mp4',path.read_text(errors='replace'))]
assert len(logs)>=2
paths=[pathlib.Path(__file__).resolve(),root/'verification/FollowUp/B/Run-SyncCore.ps1',root/'verification/FollowUp/B/Fixture/FollowUpBFixture.cs']
paths.append(root/'verification/FollowUp/B/SyncStorageFailureControls.ps1')
result=dict(native,NativeControls=len(native['Observations']),CandidateBuild=build,
 NativeProvenancePurged=4,ConvertedOutputsGone=True,
 NativeFFmpegLogsSHA256={path.name:digest(path) for path in logs},
 HarnessSHA256={str(path.relative_to(root)).replace('\\','/'):digest(path) for path in paths})
failure_modes={mode for mode in ('Corrupt','Missing') if any(row['Label']==mode+' required Sync store prevents private readiness after actual restart' and row['Pass'] for row in native['Observations'])}
if failure_modes:
    assert failure_modes=={'Corrupt','Missing'}
    result['NativeStorageFailureModesVerified']=sorted(failure_modes)
    result['StorageFailurePreservesOutputsAndDeniesNativeMetadataAndBytes']=True
if native.get('AlternateOwnerProfile'):
    codecs={row['Codec'] for row in native['Observations'] if 'Codec' in row}
    assert codecs=={'mpeg4','hevc'}
    profiles={entry['Identity']['Profile'] for entry in entries if entry['Identity']['Profile'].startswith('Custom|')}
    assert len(profiles)==2 and any('|mpeg4|' in profile for profile in profiles) and any('|hevc|' in profile for profile in profiles)
    result['VerifiedConvertedVideoCodecs']=sorted(codecs)
    result['DistinctDurableConversionProfiles']=len(profiles)
a.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
print('Recorded actual Windows native Sync controls:',result['NativeControls'])
