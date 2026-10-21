"""Record real native controller/HTTP controls over owned loopback only."""
import argparse, hashlib, json, pathlib, sqlite3

root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--native',type=pathlib.Path,required=True)
p.add_argument('--fixture',type=pathlib.Path,required=True)
p.add_argument('--component',type=pathlib.Path,required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
a=p.parse_args()
def digest(path): return hashlib.sha256(path.read_bytes()).hexdigest().upper()
native=json.loads(a.native.read_text(encoding='utf-8-sig'))
component=json.loads(a.component.read_text(encoding='utf-8-sig'))
assert native['Completed'] and native['ArtifactMatched'] and all(row['Pass'] for row in native['Observations'])
assert all(value is True for value in native['Cleanup'].values())
assert component['Passed']==len(component['Rows']) and all(row['Pass'] for row in component['Rows'])
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert all(digest(root/path)==value for path,value in build['SourceSHA256'].items())
assert all(digest(root/path)==value for path,value in build['FixtureSourceSHA256'].items())
assert digest(a.fixture/'data/plugins/Emby.YouTubePlugin.dll')==build['PluginSHA256']
assert digest(a.fixture/'data/plugins/FollowUpBFixture.dll')==build['FixtureDLLSHA256']
assert native['FinalGate']['Installed'] and native['FinalGate']['NativePushDenied']>=7
for kind in ('Roku','Firebase','Wns'):
    assert any(row['Label'].startswith(kind+' native owner command carries') for row in native['Observations'])
    assert any(row['Label'].startswith(kind+' rechecks the exact revoked credential') for row in native['Observations'])
proof=json.loads((a.fixture/'data/data/youtube-personal/original-content-attestations.json').read_text())
assert len(proof['Entries'])==2 and all(not pathlib.Path(entry['Path']).exists() for entry in proof['Entries'])
with sqlite3.connect((a.fixture.resolve()/'data/data/library.db').as_uri()+'?mode=ro',uri=True) as connection:
    assert all(connection.execute('SELECT count(*) FROM MediaItems WHERE Id=?',(entry['SourceId'],)).fetchone()[0]==0 for entry in proof['Entries'])
paths=[pathlib.Path(__file__).resolve(),root/'verification/FollowUp/B/Run-PushTransports.ps1',
    root/'verification/FollowUp/B/Build-Candidate.py',root/'verification/FollowUp/B/Prepare-Isolated.py',
    root/'verification/EmbyFixture/Start-IsolatedServer.ps1',root/'verification/PersonalChannels/Start-NativeClientFixture.ps1',
    root/'verification/PersonalChannels/NativeReadyHelpers.ps1',root/'verification/FollowUp/B/Outbound/Program.cs']
production=any(row['Label']=='Production boundaries are ready after removing competing legacy fixture hooks' and row['Pass'] for row in native['Observations'])
result=dict(BClosed=False,ProductionInstalled=production,Scope=native['Scope'],CandidateBuild=build,
    NativeControls=len(native['Observations']),ComponentControls=component['Passed'],
    NativeResultSHA256=digest(a.native),ComponentResultSHA256=digest(a.component),
    HarnessSHA256={str(path.relative_to(root)).replace('\\','/'):digest(path) for path in paths},
    RuntimeSHA256={name:digest(a.fixture/'server/system'/name) for name in ('Emby.Server.Implementations.dll','MediaBrowser.Common.dll','MediaBrowser.Controller.dll','MediaBrowser.Model.dll')},
    Observations=native['Observations'],FinalGate=native['FinalGate'],Cleanup=native['Cleanup'],
    PrivateOriginalsAndNativeRowsAbsent=True,
    Remaining=['Linux native events/controllers','session formats and remaining races','B6/B7 native live flow',
        'current-candidate full regression and production installation'])
a.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
print('Recorded native push controls:',result['NativeControls'],'and outbound components:',result['ComponentControls'])
