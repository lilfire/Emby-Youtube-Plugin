"""Verify the real Windows read-sharing regression before and after retry."""
import hashlib, json, pathlib
root=pathlib.Path(__file__).resolve().parents[4]; here=pathlib.Path(__file__).resolve().parent
before=json.loads((here/'bin/windows-sharing-before-confirmed.json').read_text())
after=json.loads((here/'bin/windows-sharing-after.json').read_text())
assert not before['Completed'] and before['WorkspaceGone'] and len(before['Observations'])==3 and not before['Observations'][-1]['Pass']
assert after['Completed'] and after['WorkspaceGone'] and after['ErrorType'] is None and len(after['Observations'])==57
assert all(row['Pass'] for row in after['Observations'])
for name in ['A short-lived external read lock does not abort provenance replacement',
    'Persistent read conflict stops at the one-second retry bound','A timed-out replacement leaves the prior provenance consistent',
    'Read-only provenance is neither retried nor made writable']:
    assert any(row['Name']==name for row in after['Observations'])
paths=[root/name for name in ['src/Emby/Sync/PersonalYouTubeSyncLedger.cs','src/Personal/Storage/PersonalYouTubeDirectoryIdentity.cs','src/Emby/AccessControl/PersonalYouTubeSourceAttestations.cs','src/Emby/Sync/PersonalYouTubeSyncInput.cs',
    'verification/FollowUp/B/Provenance/Program.cs','verification/FollowUp/B/Provenance/Provenance.csproj']]
def digest(path): return hashlib.sha256(path.read_bytes()).hexdigest().upper()
output=here/'WINDOWS-LEDGER-SHARING-EVIDENCE.json'; assert not output.exists()
result=dict(Completed=True,DClosed=False,Before=before,After=after,
    SourceSHA256={path.relative_to(root).as_posix():digest(path) for path in paths},
    TestAssemblySHA256=digest(root/'verification/FollowUp/B/Provenance/bin/Release/net8.0/Provenance.dll'),
    Scope='Real Windows read-handle sharing on production ledger code linked into component executable; bounded rename retry; persistent conflict and read-only denial; full existing provenance matrix; no native transport claim')
output.write_text(json.dumps(result,indent=2)+'\n')
print('Verified 57 provenance controls and prior read-sharing failure')
