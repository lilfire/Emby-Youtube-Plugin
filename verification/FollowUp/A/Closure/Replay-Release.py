"""Sequential, fail-fast replays of the frozen chapter A candidate."""
import pathlib,subprocess,sys,json,datetime,os,argparse
HERE=pathlib.Path(__file__).resolve().parent
WORKTREE=pathlib.Path('C:/git/.codex-worktrees/emby-A-closure-20261016')
tests=[
 ('PersonScale', 'Run-ExistingNative.py', ['--suite','PersonScale']),
 ('Load', 'Run-ExistingNative.py', ['--suite','Load']),
 ('PLAYLIST-CONTRACT','Test-PlaylistContract.py',[]),
 ('LEGACY-PLAYLISTS','Test-LegacyPlaylists.py',[]),
 ('REFRESH-SECURITY','Test-RefreshSecurity.py',[]),
 ('USERDATA-SUBJECTS','Test-UserDataSubjects.py',[]),
 ('EPOCH-SENTINELS','Test-EpochSentinels.py',[]),
 ('VIEWS-COUNTS','Test-ViewsCounts.py',[]),
 ('FOLDER-DISCOVERY','Test-FolderDiscovery.py',[]),
 ('AUDIO-PLAYLISTS','Test-PlaylistBoundaries.py',[]),
]
tests.extend(('USERDATA-WRITER-'+action.upper()+'-'+revoke.upper(),'Test-UserDataWriter.py',[]) for action in ('favorite','played','rating') for revoke in ('profile','logout','disabled'))
parser=argparse.ArgumentParser();parser.add_argument('--from-test');options=parser.parse_args()
if options.from_test:
    start=next(i for i,(name,_,_) in enumerate(tests) if name==options.from_test)
    tests=tests[start:]
for name,script,extra in tests:
    output=HERE/('RELEASE-'+name.upper()+'.json')
    print('START '+name,flush=True)
    env=os.environ.copy()
    if name=='AUDIO-PLAYLISTS':env['A_CLOSURE_PLAYLIST_AUDIO_ONLY']='1'
    if name.startswith('USERDATA-WRITER-'):
        _,_,action,revoke=name.lower().split('-')
        env.update(A_CLOSURE_USERDATA_ACTION=action,A_CLOSURE_USERDATA_REVOKE=revoke)
    result=subprocess.run([sys.executable,str(HERE/script),'--worktree',str(WORKTREE),'--output',str(output),*extra]+([] if script=='Run-ExistingNative.py' else ['--movies']),env=env)
    if result.returncode:raise SystemExit(result.returncode)
    evidence=json.loads(output.read_text(encoding='utf-8-sig'))
    if not evidence.get('Completed'):raise SystemExit('Incomplete '+name)
    print('PASS '+name+' '+datetime.datetime.now(datetime.timezone.utc).isoformat(),flush=True)
