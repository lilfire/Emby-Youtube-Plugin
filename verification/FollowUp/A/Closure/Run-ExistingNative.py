"""Replay existing isolated native suites against the task-owned build."""
import argparse,pathlib,importlib.util,hashlib,json
HERE=pathlib.Path(__file__).resolve().parent;ROOT=HERE.parents[3]
p=argparse.ArgumentParser();p.add_argument('--worktree',type=pathlib.Path,required=True)
p.add_argument('--suite',choices=('Native','Patches','Recovery','Pending-Recovery','PersonMutation','PersonScale','OtherBuild','Load','Barrier'),required=True)
p.add_argument('--output',type=pathlib.Path,required=True)
p.add_argument('--load-seconds',type=int,default=180);args=p.parse_args()
assert 1<=args.load_seconds<=600
origin=args.worktree.resolve()/('verification/FollowUp/PrivateInventory/LinuxBarrier/Test-NativeServer.py' if args.suite=='Barrier' else 'verification/FollowUp/FinishFive/Test-'+args.suite+'.py')
spec=importlib.util.spec_from_file_location('replayed_suite',origin)
suite=importlib.util.module_from_spec(spec);spec.loader.exec_module(suite);n=suite if args.suite=='Barrier' else suite.n
n.REPO=args.worktree.resolve();n.BIN=HERE/'bin'/args.output.stem;n.OUTPUT=args.output.resolve()
n.NAME='emby-youtube-a-'+args.suite.lower()+'-20261016';n.RELAY=n.NAME+'-http'
n.EVIDENCE['Worktree']=str(n.REPO)
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
plugin=n.REPO/'bin/Release/net6.0/Emby.YouTubePlugin.dll'
fixture=n.REPO/'verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll'
before=dict(Plugin=digest(plugin),Fixture=digest(fixture))
n.EVIDENCE['ReplayHarnessSHA256']={str(path.relative_to(n.REPO)):digest(path) for path in (origin,*sorted((n.REPO/'verification/FollowUp/NextFive2').glob('Test-*.py')))}
n.EVIDENCE['ReplayRunnerSHA256']=digest(pathlib.Path(__file__))
n.EVIDENCE['FixtureClosureSources']={path.name:digest(path) for path in (HERE/'PlaylistAudit.cs',HERE/'MutationAudit.cs')}
if args.suite in ('Patches','PersonMutation','PersonScale'):n.FOLLOW_UP=suite.follow
elif args.suite in ('Recovery','Pending-Recovery'):n.FOLLOW_UP=suite.m.follow
elif args.suite=='Load':suite.m.m.LOAD_SECONDS=args.load_seconds;n.DIAGNOSE=False;n.FOLLOW_UP=suite.m.m.follow
original_docker=n.docker
def capture(*argv):
    if argv==('logs',n.NAME):
        try:(n.BIN/'plugin.log').write_text(original_docker('exec',n.NAME,'cat','/config/data/youtube-plugin.log'),encoding='utf-8')
        except Exception:pass
        installed={key:original_docker('exec',n.NAME,'sha256sum','/config/plugins/'+filename).split()[0].upper() for key,filename in (('Plugin','Emby.YouTubePlugin.dll'),('Fixture','PersonalChannelsFixture.dll'))}
        after=dict(Plugin=digest(plugin),Fixture=digest(fixture))
        matched=before==installed==after
        n.EVIDENCE['ArtifactReadback']=dict(Before=before,InstalledAfter=installed,BuildAfter=after,Matched=matched)
        n.EVIDENCE['Completed']=n.EVIDENCE['Completed'] and matched
    return original_docker(*argv)
n.docker=capture
if __name__=='__main__':n.main()
