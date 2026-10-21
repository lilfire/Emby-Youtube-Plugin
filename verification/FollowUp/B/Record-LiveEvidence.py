"""Bind isolated native file-backed live controls to stable code and cleanup."""
import argparse, hashlib, json, pathlib, sqlite3, re
root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--native',type=pathlib.Path,required=True)
p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args()
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
native=json.loads(a.native.read_text(encoding='utf-8-sig'))
assert native['Completed'] and native['ArtifactMatched'] and all(row['Pass'] for row in native['Observations'])
assert all(value is True for value in native['Cleanup'].values())
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert all(digest(root/path)==value for path,value in build['SourceSHA256'].items())
assert digest(a.fixture/'data/plugins/Emby.YouTubePlugin.dll')==build['PluginSHA256']
assert all(digest(root/path)==value for path,value in build['FixtureSourceSHA256'].items())
assert digest(a.fixture/'data/plugins/FollowUpBFixture.dll')==build['FixtureDLLSHA256']
ledger=json.loads((a.fixture/'data/data/youtube-personal/live-provenance/sync-provenance.json').read_text())
assert len(ledger['Entries'])==(5 if native.get('RevocationVerified') or native.get('EncodingRevokeVerified') else 4 if native.get('RestartVerified') or native.get('TranscodingVerified') or native.get('ContractLossVerified') else 2) and all(entry['State']=='Purged' for entry in ledger['Entries'])
assert all(not pathlib.Path(output['Path']).exists() for entry in ledger['Entries'] for output in entry['Outputs'])
sources=json.loads((a.fixture/'data/data/youtube-personal/original-content-attestations.json').read_text())['Entries']
assert len(sources)==2
db=sqlite3.connect((a.fixture.resolve()/'data/data/library.db').as_uri()+'?mode=ro',uri=True)
try:assert all(db.execute('SELECT count(*) FROM MediaItems WHERE Id=?',(source['SourceId'],)).fetchone()[0]==0 for source in sources)
finally:db.close()
harness=['verification/FollowUp/B/Run-LiveCore.ps1','verification/FollowUp/B/Record-LiveEvidence.py','verification/FollowUp/B/LiveRevocationControls.ps1']
result=dict(native,BClosed=False,ProductionEnabled=bool(native.get('ProductionEnabled')),NativeControls=len(native['Observations']),CandidateBuild=build,
    LiveProvenancePurged=len(ledger['Entries']),PrivateSourceRowsAbsent=True,AllRecordedFilesAbsentAfterCleanup=True,
    NativeResultSHA256=digest(a.native),HarnessSHA256={path:digest(root/path) for path in harness},
    RuntimeSHA256={name:digest(a.fixture/'server/system'/name) for name in ['Emby.Server.Implementations.dll','Emby.Server.MediaEncoding.dll','MediaBrowser.Controller.dll']},
    Remaining=['Linux live delivery','full regression'] + ([] if native.get('ProductionEnabled') else ['production installation'])
        + ([] if native.get('RevocationVerified') else ['current-candidate active credential/source/account revocation regression'])
        + ([] if native.get('RestartVerified') else ['current-candidate restart regression'])
        + ([] if native.get('TranscodingVerified') else ['current-candidate native progressive conversion regression']))
if native.get('TranscodingVerified'):
    logs=[path for path in (a.fixture/'data/logs').glob('ffmpeg-transcode*.txt')
        if re.search(r'private-live[\\/][0-9]+[\\/][0-9]+[\\/]\.private-inputs[\\/][a-f0-9]{32}\.mp4',path.read_text(errors='replace'))]
    assert len(logs)>=2, 'Both actual native encoders must open the frozen live inputs'
    result['NativeFrozenInputFFmpegLogsSHA256']={path.name:digest(path) for path in logs}
a.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
print('Recorded native file-backed live controls:',result['NativeControls'])
