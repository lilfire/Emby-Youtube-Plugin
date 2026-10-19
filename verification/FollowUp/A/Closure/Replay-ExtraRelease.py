"""Remaining independent native route/facet controls, sequential and fail-fast."""
import pathlib,subprocess,sys,json,argparse
HERE=pathlib.Path(__file__).resolve().parent
WORKTREE=pathlib.Path('C:/git/.codex-worktrees/emby-A-closure-20261016')
tests=[
 ('CORE-DISCOVERY','Test-CoreDiscovery.py'),
 ('DISCOVERY-FACETS','Test-DiscoveryFacets.py'),
 ('SIMILAR','Replay-Similar.py'),
 ('ROUTE-SURFACE','Test-RemainingRoutes.py'),
 ('PLAYLIST-HOOKS','Test-PlaylistBoundaries.py'),
]
parser=argparse.ArgumentParser();parser.add_argument('--from-test');options=parser.parse_args()
if options.from_test:tests=tests[next(i for i,(name,_) in enumerate(tests) if name==options.from_test):]
for name,script in tests:
    print('START '+name,flush=True)
    output=HERE/('RELEASE-'+name+'.json')
    result=subprocess.run([sys.executable,str(HERE/script),'--worktree',str(WORKTREE),'--output',str(output),'--movies'])
    if result.returncode:raise SystemExit(result.returncode)
    e=json.loads(output.read_text(encoding='utf-8-sig'))
    assert e['Completed'],name+' incomplete'
    print('PASS '+name+' controls='+str(len(e['Observations'])),flush=True)
