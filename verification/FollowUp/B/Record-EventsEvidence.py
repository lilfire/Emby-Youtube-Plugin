"""Bind sanitized native event results to the tested DLL and current sources."""
import argparse, hashlib, json, pathlib, sqlite3

root = pathlib.Path(__file__).resolve().parents[3]
p = argparse.ArgumentParser()
p.add_argument('--native', type=pathlib.Path, required=True)
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--component', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args()
native = json.loads(a.native.read_text(encoding='utf-8-sig'))
component = json.loads(a.component.read_text(encoding='utf-8-sig'))
assert native['Completed'] and native['ArtifactMatched']
assert native['Observations'] and all(row['Pass'] for row in native['Observations'])
assert all(value is True for value in native['Cleanup'].values())
assert component['Passed'] == len(component['Rows']) and all(row['Pass'] for row in component['Rows'])
def digest(path): return hashlib.sha256(path.read_bytes()).hexdigest().upper()
candidate = root/'bin/Release/net6.0/Emby.YouTubePlugin.dll'
installed = a.fixture/'data/plugins/Emby.YouTubePlugin.dll'
assert digest(candidate) == digest(installed)
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert digest(candidate)==build['PluginSHA256']
assert all(digest(root/path)==value for path,value in build['SourceSHA256'].items())
proof = json.loads((a.fixture/'data/data/youtube-personal/original-content-attestations.json').read_text())
assert len(proof['Entries']) == 2 and all(not pathlib.Path(entry['Path']).exists() for entry in proof['Entries'])
sources = ['Emby.YouTubePlugin.csproj', 'src/Emby/Events/PersonalYouTubeEventGate.cs', 'src/Emby/Events/PersonalYouTubeEventForwarders.cs', 'src/Emby/Events/PersonalYouTubeEventRecipients.cs', 'src/Emby/Events/PersonalYouTubeOutboundPayload.cs',
    'src/Emby/Sessions/PersonalYouTubeSessionPayloadTypes.cs', 'src/Emby/Sessions/PersonalYouTubeSessionGate.cs', 'src/Emby/AccessControl/PersonalYouTubeServiceReferenceGate.cs', 'src/Emby/Discovery/PersonalYouTubeItemListGate.cs', 'src/Emby/Sync/PersonalYouTubeSyncEvents.cs', 'src/Emby/Sync/PersonalYouTubeSyncGate.cs', 'RuntimeAdapters/PersonalYouTubeEventAdapter/PersonalYouTubeEventAdapter.csproj',
    'RuntimeAdapters/PersonalYouTubeEventAdapter/EventAdapter.cs', 'verification/FollowUp/B/Run-EventsCore.ps1',
    'verification/FollowUp/B/Fixture/FollowUpBFixture.cs', 'verification/FollowUp/B/Outbound/Program.cs',
    'verification/FollowUp/B/Record-EventsEvidence.py']
sources += [str(path.relative_to(root)).replace('\\','/') for path in root.glob('verification/FollowUp/B/Fixture/*.cs')]
sources += ['verification/FollowUp/B/ReadyNotificationControls.ps1','verification/FollowUp/B/Prepare-Isolated.py',
    'verification/EmbyFixture/Start-IsolatedServer.ps1','verification/PersonalChannels/NativeReadyHelpers.ps1',
    'verification/PersonalChannels/Start-NativeClientFixture.ps1', 'verification/FollowUp/B/SessionWriterControls.ps1']
production=any(row['Label']=='Production boundaries are ready after removing competing legacy fixture hooks' and row['Pass'] for row in native['Observations'])
result = dict(Scope=native['Scope'].replace('Experimental event hook only;', 'Production event/session boundaries;' ) if production else native['Scope'], BClosed=False, ProductionDispatcherEnabled=production,
    CandidateBuild=build, FixtureDLLSHA256=digest(a.fixture/'data/plugins/FollowUpBFixture.dll'),
    Ready=native.get('Ready',False), Credentials=native.get('Credentials',False), Formats=native.get('Formats',False), WriterRaces=native.get('WriterRaces',False),
    NativeControls=len(native['Observations']), ComponentControls=component['Passed'], WebSocket=native.get('WebSocket', False), Jobs=native.get('Jobs', False), Sessions=native.get('Sessions', False), Revoke=native.get('Revoke', False),
    CandidateSHA256=digest(candidate), InstalledSHA256=digest(installed),
    SourceSHA256={path:digest(root/path) for path in sources},
    RuntimeSHA256={name:digest(a.fixture/'server/system'/name) for name in ['Emby.Server.Implementations.dll', 'MediaBrowser.Controller.dll']},
    NativeResultSHA256=digest(a.native), ComponentResultSHA256=digest(a.component),
    Observations=native['Observations'], FinalGate=native['FinalGate'], FinalSessionGate=native.get('FinalSessionGate'), Cleanup=native['Cleanup'],
    SourceFilesAbsentAfterCleanup=True,
    Remaining=['remaining native message families and open generic forwarding callers', 'remaining HTTP Session routes and format compatibility',
        'token/profile/account revocation, queue and in-flight races', 'public positive controls',
        'global notifications/activity sinks', 'Linux native delivery', 'production installation and full regression'])
if native.get('Sessions'):
    database = a.fixture.resolve()/'data/data/library.db'
    connection = sqlite3.connect(database.as_uri()+'?mode=ro', uri=True)
    try:
        assert all(connection.execute('SELECT count(*) FROM MediaItems WHERE Id=?',
            (entry['SourceId'],)).fetchone()[0] == 0 for entry in proof['Entries'])
    finally:
        connection.close()
    result['NativePrivateRowsAbsentAfterCleanup'] = True
if native.get('Revoke'):
    assert native['FinalSessionGate']['RetiredStopWritesSkipped'] == 1
    result['RetiredStopWritesSkipped'] = 1
if native.get('Jobs'):
    ledger = json.loads((a.fixture/'data/data/youtube-personal/sync-provenance.json').read_text())
    assert len(ledger['Entries']) == (4 if native.get('Ready') else 2) and all(entry['State'] == 'Purged' for entry in ledger['Entries'])
    assert all(not pathlib.Path(output['Path']).exists() for entry in ledger['Entries'] for output in entry['Outputs'])
    result['SyncProvenancePurged'] = True
if native.get('Forwarders'):
    assert native['FinalGate']['ForwardersEntered']>=4
    result['NativeForwardersEntered']=native['FinalGate']['ForwardersEntered']
    result['Forwarders']=True
a.output.write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
print(f"Recorded {result['NativeControls']} native and {result['ComponentControls']} component controls; B remains open.")
