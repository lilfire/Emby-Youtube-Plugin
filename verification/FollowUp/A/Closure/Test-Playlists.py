"""Actual isolated native playlist reproduction; no Google or production mounts."""
import importlib.util,json,pathlib,argparse,time,hashlib
HERE=pathlib.Path(__file__).resolve().parent
ROOT=HERE.parents[3]
parser=argparse.ArgumentParser()
parser.add_argument('--worktree',type=pathlib.Path,required=True)
parser.add_argument('--output',type=pathlib.Path,default=HERE/'PLAYLIST-BASELINE.json')
parser.add_argument('--plugin',type=pathlib.Path)
parser.add_argument('--fixture',type=pathlib.Path)
parser.add_argument('--movies',action='store_true')
options=parser.parse_args()
origin=options.worktree.resolve()/'verification/FollowUp/PrivateInventory/LinuxBarrier/Test-NativeServer.py'
spec=importlib.util.spec_from_file_location('native_playlist_base',origin)
n=importlib.util.module_from_spec(spec)
if options.movies:
    setup=origin.read_text(encoding='utf-8-sig').replace('CollectionType="homevideos"','CollectionType="movies"').replace('IncludeItemTypes=Video','IncludeItemTypes=Movie')
    exec(compile(setup,str(origin),'exec'),n.__dict__)
else:spec.loader.exec_module(n)
n.REPO=options.worktree.resolve();n.NAME='emby-youtube-a-playlists-20261016'
n.RELAY=n.NAME+'-http';n.PORT=18127;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/'
n.BIN=HERE/'bin'/options.output.stem;n.OUTPUT=options.output.resolve()
n.PLUGIN_PATH=options.plugin.resolve() if options.plugin else None
n.FIXTURE_PATH=options.fixture.resolve() if options.fixture else None
selected_plugin=n.PLUGIN_PATH or n.REPO/'bin/Release/net6.0/Emby.YouTubePlugin.dll'
selected_fixture=n.FIXTURE_PATH or n.REPO/'verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll'
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
initial_artifacts={'Plugin':digest(selected_plugin),'Fixture':digest(selected_fixture)}
n.EVIDENCE['RunnerSHA256']={p.name:digest(p) for p in (HERE/'Test-Playlists.py',HERE/'Test-PlaylistContract.py')}
n.EVIDENCE['FixtureSourceSHA256']=digest(n.REPO/'verification/FollowUp/A/Closure/PlaylistAudit.cs')
n.EVIDENCE['Worktree']=str(n.REPO)

def follow(subjects):
    n.EVIDENCE['PlaylistObservations']=rows=[]
    n.call('PersonalChannelsFixture/PlaylistGateStatus')
    for actor,s in subjects.items():
        other=subjects['b' if actor=='a' else 'a']
        for source,ids in [('own',[s['Video']]),('foreign',[other['Video']]),('mixed',[s['Video'],other['Video']])]:
            status,raw,_=n.request('Playlists',dict(Name='A-closure-'+actor+'-'+source,UserId=s['Id'],Ids=','.join(ids),MediaType='Video'),token=s['Token'])
            body=json.loads(raw) if status==200 else {}
            row=dict(Actor=actor,Source=source,CreateStatus=status,Created=bool(body.get('Id')))
            gate=n.call('PersonalChannelsFixture/PlaylistGateStatus')
            if gate.get('NativeFailure'):(n.BIN/'native-create-error.txt').write_text(gate.pop('NativeFailure'))
            row['Gate']=gate;rows.append(row)
            if body.get('Id'):
                row['Persisted']=n.call('PersonalChannelsFixture/PlaylistState?Id='+body['Id'])
                row['DirectStatus']=n.request(f"Users/{s['Id']}/Items/{body['Id']}",token=s['Token'])[0]
                time.sleep(.5)
                # Native create can complete before its items are visible. Record
                # a bounded eventual read separately from every observed response.
                attempts=[]
                for _ in range(20):
                    code,payload,_=n.request(f"Playlists/{body['Id']}/Items?UserId={s['Id']}&Limit=100",token=s['Token'])
                    items=json.loads(payload).get('Items',[]) if code==200 else []
                    attempts.append(dict(Status=code,Returned=len(items),ForeignPresent=any(i['Id']==other['Video'] for i in items)))
                    if items or code!=200:break
                    time.sleep(.1)
                row['Reads']=attempts
                row['ForeignPresent']=any(i['Id']==other['Video'] for i in items)
                row['OwnPresent']=any(i['Id']==s['Video'] for i in items)
                if source=='own':
                    code,_,_=n.request(f"Playlists/{body['Id']}/Items?UserId={s['Id']}&Ids={other['Video']}",{},token=s['Token'])
                    row['ForeignAddStatus']=code
                    code,payload,_=n.request(f"Playlists/{body['Id']}/Items?UserId={s['Id']}&Limit=100",token=s['Token'])
                    row['ForeignAfterAdd']=code==200 and any(i['Id']==other['Video'] for i in json.loads(payload).get('Items',[]))
    n.EVIDENCE['ReproducedForeignPlaylistContent']=any(r.get('ForeignPresent') or r.get('ForeignAfterAdd') for r in rows)
    n.EVIDENCE['Worktree']=str(n.REPO)

original_docker=n.docker
def capture_docker(*args):
    if args==('logs',n.NAME):
        try:(n.BIN/'plugin.log').write_text(original_docker('exec',n.NAME,'cat','/config/data/youtube-plugin.log'))
        except Exception:pass
        installed={key:original_docker('exec',n.NAME,'sha256sum','/config/plugins/'+name).split()[0].upper()
                   for key,name in [('Plugin','Emby.YouTubePlugin.dll'),('Fixture','PersonalChannelsFixture.dll')]}
        final={'Plugin':digest(selected_plugin),'Fixture':digest(selected_fixture)}
        matched=initial_artifacts==installed==final
        n.EVIDENCE['ArtifactReadback']=dict(Before=initial_artifacts,InstalledAfter=installed,BuildAfter=final,Matched=matched)
        n.EVIDENCE['Completed']=n.EVIDENCE['Completed'] and matched
        if n.PLUGIN_PATH:
            n.EVIDENCE['ObservedWorkspaceSHA256']=n.EVIDENCE.pop('SourceSHA256',{})
            n.EVIDENCE['SourceMappingVerified']=False
        original_docker('stop','--time','15',n.NAME)
        original_docker('cp',n.NAME+':/config/data/library.db',str(n.BIN/'diagnostic-library.db'))
    return original_docker(*args)
n.docker=capture_docker
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
