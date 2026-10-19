"""Sequential replay of one frozen follow-up DLL; no builds or production access."""
import pathlib,sys,subprocess,hashlib,json,os,argparse,datetime
HERE=pathlib.Path(__file__).resolve().parent
WORK=pathlib.Path('C:/git/.codex-worktrees/emby-A-latency-20261019')
EXPECTED='F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A'
FIXTURE='CB1DBD87BEBE3FC2A40267AF108767B851850C497117FFBC9D1E3D7DCF61C29A'
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
def artifacts():
 assert digest(WORK/'bin/Release/net6.0/Emby.YouTubePlugin.dll')==EXPECTED
 assert digest(WORK/'verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll')==FIXTURE
def valid(path):
 e=json.loads(path.read_text(encoding='utf-8-sig'))
 assert e['Completed'] and all(o['Pass'] for o in e['Observations'])
 r=e['ArtifactReadback'];assert r['Matched']
 assert all(r[k]['Plugin']==EXPECTED and r[k]['Fixture']==FIXTURE for k in ('Before','InstalledAfter','BuildAfter'))
 assert all(e['Cleanup'].values())
 return e
tests=[]
def add(name,script,extra=(),env=None):tests.append((name,script,list(extra),env or {}))
for name,script in (
 ('CORE-DISCOVERY','Test-CoreDiscovery.py'),('DISCOVERY-FACETS','Test-DiscoveryFacets.py'),
 ('FOLDER-DISCOVERY','Test-FolderDiscovery.py'),('VIEWS-COUNTS','Test-ViewsCounts.py'),
 ('EPOCH-SENTINELS','Test-EpochSentinels.py'),('SIMILAR','Replay-Similar.py')):add(name,script)
for suite in ('Native','Patches','Recovery','Pending-Recovery','PersonMutation','OtherBuild'):
 add(suite.upper(),'Run-ExistingNative.py',('--suite',suite))
for name,script in (
 ('LARGE-ITEMS','Test-LargeItems.py'),('PLAYLIST-CONTRACT','Test-PlaylistContract.py'),
 ('LEGACY-PLAYLISTS','Test-LegacyPlaylists.py'),('REFRESH-SECURITY','Test-RefreshSecurity.py'),
 ('USERDATA-SUBJECTS','Test-UserDataSubjects.py'),('UNSUPPORTED-REFERENCES','Test-UnsupportedReferences.py'),
 ('HOME-SETTINGS','Test-HomeSettings.py'),('CODEC-DISCOVERY','Test-CodecDiscovery.py'),
 ('ROUTE-SURFACE','Test-RemainingRoutes.py'),('PLAYLIST-HOOKS','Test-PlaylistBoundaries.py')):add(name,script)
add('AUDIO-PLAYLISTS','Test-PlaylistBoundaries.py',env={'A_CLOSURE_PLAYLIST_AUDIO_ONLY':'1'})
add('AUDIO-COLD','Replay-AudioCold.py')
for revoke in ('logout','disabled','profile'):
 add('18-WRITERS-'+revoke.upper(),'Test-SessionWriters.py',env={'A_CLOSURE_SESSION_REVOKE':revoke})
for action in ('favorite','played','rating'):
 for revoke in ('profile','logout','disabled'):
  add('USERDATA-WRITER-'+action.upper()+'-'+revoke.upper(),'Test-UserDataWriter.py',env={'A_CLOSURE_USERDATA_ACTION':action,'A_CLOSURE_USERDATA_REVOKE':revoke})
for suite in ('PersonScale','Load'):add(suite.upper(),'Run-ExistingNative.py',('--suite',suite))
p=argparse.ArgumentParser();p.add_argument('--from-test');p.add_argument('--through-test');p.add_argument('--skip-verified',action='store_true');a=p.parse_args()
if a.from_test:tests=tests[next(i for i,t in enumerate(tests) if t[0]==a.from_test):]
if a.through_test:tests=tests[:next(i for i,t in enumerate(tests) if t[0]==a.through_test)+1]
for name,script,extra,variables in tests:
 artifacts();output=HERE/('LATENCY-'+name+'.json')
 if a.skip_verified and output.exists():
  valid(output);print('VERIFIED '+name,flush=True);continue
 assert not output.exists(),'Preserve existing evidence before an explicit replay: '+name
 print('START '+name+' '+datetime.datetime.now(datetime.timezone.utc).isoformat(),flush=True)
 env=os.environ.copy();env.update(variables)
 command=[sys.executable,str(HERE/script),'--worktree',str(WORK),'--output',str(output),*extra]
 if script!='Run-ExistingNative.py':command+=['--movies']
 result=subprocess.run(command,env=env)
 if result.returncode:raise SystemExit(result.returncode)
 artifacts();e=valid(output)
 print('PASS '+name+' controls='+str(len(e['Observations'])),flush=True)
