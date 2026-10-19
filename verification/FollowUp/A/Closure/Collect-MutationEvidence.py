"""Bind actual effects; never interpret completed investigation as closed access."""
import pathlib,json,hashlib,datetime
HERE=pathlib.Path(__file__).resolve().parent;ROOT=HERE.parents[3]
def read(p):return json.loads(p.read_text(encoding='utf-8-sig'))
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
names=('MUTATION-CONTRACT-EVIDENCE.json','MUTATION-CONTRACT-BASELINE-EVIDENCE.json')
records={};outcomes=[]
for name in names:
    d=read(HERE/name)
    assert d['Completed'] and not d['MutationIsolationVerified']
    assert all(r['Pass'] for r in d['Observations'])
    assert d['ArtifactReadback']['Matched'] and all(d['Cleanup'].values())
    assert digest(HERE/'Test-MutationEffects.py')==d['MutationRunnerSHA256']
    assert digest(HERE/'MutationAudit.cs')==d['MutationFixtureSHA256']
    assert d['PrivateForeignRefreshQueued'] and d['AnonymousRefreshRejected'] and d['RatingSetNoOp']
    assert not d['PublicForeignUserDataChanged']
    assert len(d['MutationEffects'])==15
    outcomes.append([(r['Label'],r['Status'],r['Changed'],r['QueueDelta']) for r in d['MutationEffects']])
    records[name]=dict(SHA256=digest(HERE/name),PluginSHA256=d['PluginSHA256'],SetupAndReadbackControls=len(d['Observations']),EffectObservations=len(d['MutationEffects']),IsolationVerified=False)
assert outcomes[0]==outcomes[1]
candidate=read(HERE/names[0]);worktree=pathlib.Path(candidate['Worktree'])
for file,sha in candidate['SourceSHA256'].items():assert digest(ROOT/file)==sha and digest(worktree/file)==sha,file
assert digest(worktree/'bin/Release/net6.0/Emby.YouTubePlugin.dll')==candidate['PluginSHA256']
for phase in ('Before','InstalledAfter','BuildAfter'):
    assert candidate['ArtifactReadback'][phase]['Fixture']==digest(worktree/'verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll')
summary=dict(InvestigationCompleted=True,MutationTODOComplete=False,ChapterAComplete=False,
    UpdatedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),Evidence=records,
    PrivateForeignRefreshStillQueued=True,AnonymousValidRefreshRejected=True,
    PublicFavoriteUsesAuthenticatedSubject=True,NativeRatingSetNoOp=True,
    RefreshCompletionVerified=False,SameBaselineAndCandidateEffects=True,
    Files={p.name:digest(p) for p in (HERE/'Test-MutationEffects.py',HERE/'MutationAudit.cs',HERE/'MUTATION-REPORT.md',ROOT/'TODO.md',pathlib.Path(__file__))},
    ProductionDeploymentPerformed=False)
(HERE/'MUTATION-SUMMARY.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')
print(json.dumps({k:summary[k] for k in ('InvestigationCompleted','MutationTODOComplete','ChapterAComplete','PrivateForeignRefreshStillQueued','SameBaselineAndCandidateEffects')}))
