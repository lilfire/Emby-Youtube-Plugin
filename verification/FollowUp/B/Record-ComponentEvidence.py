"""Record real cross-platform provenance component results; no native claim."""
import argparse, datetime, hashlib, json, pathlib

root = pathlib.Path(__file__).resolve().parents[3]
p = argparse.ArgumentParser()
p.add_argument('--windows', type=pathlib.Path, required=True)
p.add_argument('--linux', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args()

def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()

platforms = [json.loads(path.read_text(encoding='utf-8-sig')) for path in (a.windows, a.linux)]
assert all(result['Completed'] and result['WorkspaceGone'] and all(row['Pass'] for row in result['Observations']) for result in platforms)
assert 'Windows' in platforms[0]['Platform'] and 'Linux' in platforms[1]['Platform']
assert any('ancestor directory' in row['Name'] for row in platforms[0]['Observations'])
assert all(any('independent offsets' in row['Name'] for row in result['Observations']) for result in platforms)
sources = [root / name for name in ('src/Emby/Sync/PersonalYouTubeSyncLedger.cs', 'src/Personal/Storage/PersonalYouTubeDirectoryIdentity.cs',
    'src/Emby/AccessControl/PersonalYouTubeSourceAttestations.cs', 'src/Emby/Sync/PersonalYouTubeSyncInput.cs',
    'verification/FollowUp/B/Provenance/Program.cs', 'verification/FollowUp/B/Provenance/Provenance.csproj')]
sources.append(pathlib.Path(__file__).resolve())
result = dict(GeneratedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(), ChapterBClosed=False,
    Scope='Production provenance and frozen input components; OS directory identity, Windows ancestor locks, independent identity-bound readers; no native integration claim',
    Sources={str(path.relative_to(root)).replace('\\', '/'): digest(path) for path in sources},
    ComponentDLLSHA256=digest(root/'verification/FollowUp/B/Provenance/bin/Release/net8.0/Provenance.dll'),
    Platforms=platforms)
a.output.write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
print('Recorded provenance component checks:', ', '.join(str(len(item['Observations'])) for item in platforms))
