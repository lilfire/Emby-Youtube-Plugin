"""Record native global/DLNA controls without URLs or credentials."""
import argparse, hashlib, json, pathlib, sqlite3

root = pathlib.Path(__file__).resolve().parents[3]
p = argparse.ArgumentParser()
p.add_argument('--native', type=pathlib.Path, required=True)
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args()
native = json.loads(a.native.read_text(encoding='utf-8-sig'))
assert native['Completed'] and native['ArtifactMatched']
assert native['Observations'] and all(row['Pass'] for row in native['Observations'])
assert all(value is True for value in native['Cleanup'].values())
assert native['Gate']['Installed'] and native['Gate']['DlnaInstalled']
sinks = native.get('ObservedGlobalSinks') or native['Gate']
assert sinks['NotificationsDropped'] >= 2 and sinks['ActivitiesDropped'] >= 2
assert any(row['Label'].startswith('Actual SSDP') for row in native['Observations'])
query = next(row['QueryNames'] for row in native['Observations'] if 'QueryNames' in row)
assert all(not name.startswith('amp;') for name in query), 'DIDL res text must be XML-decoded'

def digest(path): return hashlib.sha256(path.read_bytes()).hexdigest().upper()
candidate = root/'bin/Release/net6.0/Emby.YouTubePlugin.dll'
installed = a.fixture/'data/plugins/Emby.YouTubePlugin.dll'
assert digest(candidate) == digest(installed)
build=json.loads((root/'verification/FollowUp/B/bin/candidate-build.json').read_text())
assert digest(candidate)==build['PluginSHA256']
assert all(digest(root/path)==value for path,value in build['SourceSHA256'].items())
data = a.fixture.resolve()/'data/data'
proof = json.loads((data/'youtube-personal/original-content-attestations.json').read_text())
assert len(proof['Entries']) == 2 and all(not pathlib.Path(entry['Path']).exists() for entry in proof['Entries'])
with sqlite3.connect((data/'library.db').as_uri()+'?mode=ro', uri=True) as connection:
    assert all(connection.execute('SELECT count(*) FROM MediaItems WHERE Id=?', (entry['SourceId'],)).fetchone()[0] == 0 for entry in proof['Entries'])
with sqlite3.connect((data/'activitylog.db').as_uri()+'?mode=ro', uri=True) as connection:
    raw_rows = connection.execute('SELECT Id,Name,Overview,ShortOverview FROM ActivityLog').fetchall()
historical = native.get('HistoricalActivityNames',[])
assert len(historical)==4 and all(any(row[1]==name for row in raw_rows) for name in historical)
before_ids=set(native['PreGateActivityIds'])
rows=[row[1:] for row in raw_rows if row[0] not in before_ids]
markers = [entry['Generation'].replace('-', '').lower() for entry in proof['Entries']]
markers += [pathlib.Path(entry['Path']).stem.lower() for entry in proof['Entries']]
assert not any(any(marker in str(row).replace('-', '').lower() for marker in markers) for row in rows)
sources = [*(root/'src').rglob('PersonalYouTube*.cs'), root/'Emby.YouTubePlugin.csproj',
    root/'RuntimeAdapters/PersonalYouTubeEventAdapter/EventAdapter.cs',
    *root.glob('verification/FollowUp/B/Fixture/*.cs'),
    root/'verification/FollowUp/B/Prepare-Isolated.py', root/'verification/EmbyFixture/Start-IsolatedServer.ps1',
    root/'verification/PersonalChannels/NativeReadyHelpers.ps1', root/'verification/PersonalChannels/Start-NativeClientFixture.ps1',
    root/'verification/FollowUp/B/Run-GlobalCore.ps1', pathlib.Path(__file__).resolve()]
production=any(row['Label']=='Production boundaries are ready after removing competing legacy fixture hooks' and row['Pass'] for row in native['Observations'])
result = dict(BClosed=False, ProductionInstalled=production, Scope=native['Scope'],
    CandidateBuild=build,
    FixtureHeapLimit=native.get('FixtureHeapLimit'), HardwareDetectionStartupDisabled=native.get('HardwareDetectionStartupDisabled',False),
    FixtureDLLSHA256=digest(a.fixture/'data/plugins/FollowUpBFixture.dll'),
    NativeControls=len(native['Observations']), CandidateSHA256=digest(candidate),
    InstalledSHA256=digest(installed), NativeResultSHA256=digest(a.native),
    SourceSHA256={str(path.relative_to(root)).replace('\\','/'):digest(path) for path in sources},
    RuntimeSHA256={name:digest(next(path for path in [a.fixture/'server/system'/name, a.fixture/'data/plugins'/name] if path.exists()))
        for name in ['Emby.Notifications.dll','Emby.ActivityLog.dll','Emby.Dlna.dll','Emby.Server.Implementations.dll','Emby.Server.MediaEncoding.dll']},
    Observations=native['Observations'], Gate=native['Gate'], ObservedGlobalSinks=sinks, Cleanup=native['Cleanup'],
    PrivateSourcesAndNativeRowsAbsent=True, NewNaturalActivityPrivateMarkersAbsent=True, HistoricalActivityRowsPreservedAndFiltered=4,
    Remaining=['queued late classification/revocation and actual controller transports', 'current-candidate full regression',
        'production installation and remaining B1-B8 controls'])
late = next((row for row in native['Observations'] if row['Label'].startswith('A queued formerly public payload')), None)
if late is not None:
    assert late['Pass'] and late['Gate']['QueueChecks'] > 0 and late['Gate']['QueueDrops'] > 0
    result['LateQueuedPrivatePayloadDenied'] = True
    result['ObservedLateQueueGate'] = late['Gate']
    result['Remaining'] = ['actual native controller transports and token/source races',
        'current-candidate full regression', 'production installation and remaining B1-B8 controls']
a.output.write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
print(f"Recorded {result['NativeControls']} native global/DLNA controls; B remains open.")
