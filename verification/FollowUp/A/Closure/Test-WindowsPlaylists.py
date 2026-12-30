"""Replay the actual native playlist contract on the task-owned Windows fixture."""
import importlib.util,pathlib,json,time,hashlib,subprocess,shutil,datetime,os
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('windows_playlist_contract',HERE/'Test-PlaylistContract.py')
c=importlib.util.module_from_spec(spec);spec.loader.exec_module(c);m=c.m;n=c.n
worktree=m.options.worktree.resolve();native=worktree/'verification/WatchState/bin/emby-isolated'
if worktree.name=='emby-A-latency-20261019':
    assert (native/'.A-latency-owner').read_text(encoding='utf-8-sig').strip()=='Private native Windows A latency fixture 2026-10-19'
else:
    assert (native/'.A-closure-owner').read_text(encoding='utf-8-sig').strip()=='Private native Windows A closure fixture 2026-10-16'
n.BASE='http://127.0.0.1:18096/emby/';n.BIN.mkdir(parents=True,exist_ok=True)
auth=json.loads((native/'test-auth.json').read_text(encoding='utf-8-sig'));n.ADMIN=auth['Token']
setup=json.loads((worktree/'verification/PersonalChannels/bin/native-client-state.json').read_text(encoding='utf-8-sig'))
assert setup['SetupReady'] and setup['Version']=='4.10.1.0'
control=worktree/'verification/EmbyFixture/Start-IsolatedServer.ps1'
def run_control(stop=False):
    args=['powershell','-NoProfile','-File',str(control)]+(['-Stop'] if stop else [])
    result=subprocess.run(args,stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=45)
    if result.returncode:raise RuntimeError('Owned Windows control failed')
def docker(*args):
    if args!=('restart','--time','15',n.NAME):raise RuntimeError('Unexpected container operation in Windows replay')
    run_control(True);run_control();return ''
n.docker=docker
n.EVIDENCE.update(Platform='Windows x64',Worktree=str(worktree),Scope='Actual native Windows 4.10.1.0 playlist contract; task-owned server/data, real publisher/journal and native SQL/HTTP, synthetic media; no Google or Lilflix.')
n.EVIDENCE.pop('Image',None)
n.EVIDENCE['WindowsRunnerSHA256']=m.digest(pathlib.Path(__file__))
n.EVIDENCE['WindowsFixtureEnvironment']=dict(TieredPGO=os.environ.get('DOTNET_TieredPGO','default'),TieredCompilation=os.environ.get('DOTNET_TieredCompilation','default'),ManagedHeapLimitMiB=256,Scope='Process-local portable fixture settings; no global or production configuration changed; default-runtime stability is not established')
n.EVIDENCE['WindowsControlSHA256']=m.digest(control)
n.EVIDENCE['PluginSHA256']=m.digest(m.selected_plugin);n.EVIDENCE['SourceSHA256']={p.name:m.digest(p) for p in (worktree/'src').rglob('PersonalYouTube*.cs')}
n.EVIDENCE['WindowsNativeSHA256']={name:m.digest(native/'server/system'/name) for name in ('Emby.Api.dll','MediaBrowser.Controller.dll','Emby.Server.Implementations.dll')}
subjects={}
try:
    n.wait_ready();n.wait_gates()
    n.check('Actual Windows server version',n.call('System/Info')['Version']=='4.10.1.0')
    installed_before=dict(Plugin=m.digest(native/'data/plugins/Emby.YouTubePlugin.dll'),Fixture=m.digest(native/'data/plugins/PersonalChannelsFixture.dll'))
    n.check('Windows installed DLL readback before contract',installed_before==m.initial_artifacts)
    # Public file and library belong only to this purpose-marked worktree.
    source=next(x for x in setup['Libraries'] if x['Owner']=='a')
    public_folder=worktree/'verification/PersonalChannels/bin/native-client/public'
    public_folder.mkdir(parents=True,exist_ok=True)
    shutil.copyfile(pathlib.Path(source['Folder'])/'PrivateNativeVideo_a_client.mp4',public_folder/'PublicInventoryVideo.mp4')
    n.call('Library/VirtualFolders',dict(Name='Public Inventory Fixture',CollectionType='homevideos',Paths=[str(public_folder)],RefreshLibrary=True,LibraryOptions=dict(EnableRealtimeMonitor=False,SaveLocalMetadata=False,TypeOptions=[dict(Type='Video',MetadataFetchers=[],ImageFetchers=[])])))
    for actor in ('a','b'):
        user=next(x for x in setup['Users'] if x['Owner']==actor);library=next(x for x in setup['Libraries'] if x['Owner']==actor)
        login=n.call('Users/AuthenticateByName',dict(Username=user['Name'],Pw=''),token='')
        s=dict(Id=user['UserId'],Token=login['AccessToken'],Owner=actor,Video=str(library['VideoId']),Library=dict(ItemId=str(library['LibraryId']),Guid=library['LibraryGuid'],Name=library['Name']))
        s['Profile']=n.call('YouTubePlugin/MyProfile',dict(ExpectedRevision=0,Channels=['UC'+actor*22]),token=s['Token'])
        bound=n.call('PersonalChannelsFixture/ProductionNativeBindings',dict(RootKey=int(library['LibraryId']),OwnerUserId=s['Id']))
        n.check('Windows original owner binding '+actor,bound['Registered'])
        policy=n.call('Users/'+s['Id'])['Policy'];policy['EnableAllFolders']=True
        n.call('Users/'+s['Id']+'/Policy',policy);subjects[actor]=s
    status=n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
    n.check('Windows production-only reference and list gates',not status['ExperimentalEnabled'] and status['Production']['Installed'] and n.lists()['Installed'] and n.lists()['SourceBarrierInstalled'])
    deadline=time.monotonic()+30
    while True:
        code,raw,_=n.request('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])
        if code==200 and len(json.loads(raw)['Items'])==1:break
        if time.monotonic()>deadline:raise RuntimeError('Windows public native scan readiness deadline')
        time.sleep(.1)
    n.matrix(subjects,'Windows Active')
    c.contract(subjects)
    n.EVIDENCE['Completed']=True
finally:
    installed=dict(Plugin=m.digest(native/'data/plugins/Emby.YouTubePlugin.dll'),Fixture=m.digest(native/'data/plugins/PersonalChannelsFixture.dll'))
    built=dict(Plugin=m.digest(m.selected_plugin),Fixture=m.digest(m.selected_fixture))
    n.EVIDENCE['ArtifactReadback']=dict(Before=m.initial_artifacts,InstalledAfter=installed,BuildAfter=built,Matched=m.initial_artifacts==installed==built)
    n.EVIDENCE['Completed']=n.EVIDENCE['Completed'] and n.EVIDENCE['ArtifactReadback']['Matched']
    # Leave the stopped, purpose-marked data for remaining native Windows
    # controls; its eventual cleanup must be verified separately.
    try:
        run_control(True)
        n.EVIDENCE['OwnedWindowsServerStopped']=not (native/'server.pid').exists()
        n.EVIDENCE['Completed']=n.EVIDENCE['Completed'] and n.EVIDENCE['OwnedWindowsServerStopped']
    except Exception as error:n.EVIDENCE['StopErrorType']=type(error).__name__;n.EVIDENCE['Completed']=False
    n.EVIDENCE['FinishedUTC']=datetime.datetime.now(datetime.timezone.utc).isoformat()
    n.OUTPUT.write_text(json.dumps(n.EVIDENCE,indent=2),encoding='utf-8')
