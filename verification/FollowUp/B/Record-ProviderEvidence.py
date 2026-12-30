"""Record real native provider boundaries and explicit private support model."""
import argparse,hashlib,json,pathlib,sqlite3
root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--native',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args()
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
native=json.loads(a.native.read_text(encoding='utf-8-sig'))
assert native['Completed'] and native['ArtifactMatched'] and all(row['Pass'] for row in native['Observations'])
assert native['Cleanup'] and all(native['Cleanup'].values())
assert native['RemoteProvider']['Sends']==1 and native['RemoteProvider']['Deletes']==1 and native['RemoteProvider']['Files']==0
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert all(digest(root/path)==value for path,value in build['SourceSHA256'].items())
assert digest(a.fixture/'data/plugins/Emby.YouTubePlugin.dll')==build['PluginSHA256']
assert len(native['Exports'])==2
for export in native['Exports']:
 path=pathlib.Path(export['Path']).resolve()
 assert path.is_relative_to(a.fixture.resolve()) and export['SHA256']==native['PublicSourceSHA256']
 assert (path.is_file() and digest(path)==export['SHA256']) if export['Retained'] else not path.exists()
proof=json.loads((a.fixture/'data/data/youtube-personal/original-content-attestations.json').read_text())
assert len(proof['Entries'])==2 and all(not pathlib.Path(e['Path']).exists() for e in proof['Entries'])
with sqlite3.connect((a.fixture.resolve()/'data/data/library.db').as_uri()+'?mode=ro',uri=True) as db:
 assert all(db.execute('select count(*) from MediaItems where Id=?',(e['SourceId'],)).fetchone()[0]==0 for e in proof['Entries'])
paths=['verification/FollowUp/B/Run-ProviderBoundaries.ps1','verification/FollowUp/B/Fixture/ProviderControls.cs',
 'verification/FollowUp/B/Fixture/FollowUpBFixture.cs','verification/PersonalChannels/Start-NativeClientFixture.ps1',
 'verification/PersonalChannels/NativeReadyHelpers.ps1','verification/FollowUp/B/Record-ProviderEvidence.py']
result=dict(native,NativeControls=len(native['Observations']),CandidateBuild=build,
 PrivatePublishedSourcesAndNativeRowsGone=True,PrivateExternalExportsSupported=False,
 PrivateAuthenticatedAppDownloadsSupported=True,VendorCloudTested=False,
 HarnessSHA256={path:digest(root/path) for path in paths})
a.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
print('Recorded actual native provider controls:',result['NativeControls'])
