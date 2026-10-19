"""Read/continue only the stopped, purpose-marked failed Windows fixture."""
import pathlib,json,subprocess,urllib.request,time,os
HERE=pathlib.Path(__file__).resolve().parent
WORK=pathlib.Path('C:/git/.codex-worktrees/emby-A-closure-20261016')
native=WORK/'verification/WatchState/bin/emby-isolated'
assert (native/'.A-closure-owner').read_text(encoding='utf-8-sig').strip()=='Private native Windows A closure fixture 2026-10-16'
control=WORK/'verification/EmbyFixture/Start-IsolatedServer.ps1'
admin=json.loads((native/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
def call(path,token=admin,body=None):
    request=urllib.request.Request('http://127.0.0.1:18096/emby/'+path,data=json.dumps(body).encode() if body is not None else None,headers={'X-Emby-Token':token,'Content-Type':'application/json'})
    with urllib.request.urlopen(request,timeout=35) as response:return json.load(response)
record={}
try:
    env=os.environ.copy();env['DOTNET_TieredPGO']='0'
    subprocess.run(['powershell','-NoProfile','-File',str(control)],check=True,stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=45,env=env)
    deadline=time.monotonic()+45
    while True:
        try:call('System/Info/Public');break
        except Exception:
            if time.monotonic()>deadline:raise
            time.sleep(.2)
    login=call('Users/AuthenticateByName',body=dict(Username='native-privacy-fixture-b',Pw=''))
    user=login['User']['Id'];token=login['AccessToken']
    public=call('Items?SearchTerm=PublicInventoryVideo&Recursive=true&IncludeItemTypes=Video',token=token)['Items'][0]['Id']
    playlist=call('Items?SearchTerm=A-closure-contract-b&Recursive=true&IncludeItemTypes=Playlist',token=token)['Items'][0]['Id']
    record.update(PublicId=public,PlaylistId=playlist,Before=call('PersonalChannelsFixture/PlaylistState?Id='+playlist),Policy=login['User']['Policy'])
    record['AddResult']=call(f'Playlists/{playlist}/Items?UserId={user}&Ids={public}',token=token,body={})
    record['After']=call('PersonalChannelsFixture/PlaylistState?Id='+playlist)
    record['Gate']=call('PersonalChannelsFixture/PlaylistGateStatus')
    time.sleep(1)
    record['Settled']=call('PersonalChannelsFixture/PlaylistState?Id='+playlist)
    record['PublicSource']=call(f'Users/{user}/Items/{public}?Fields=MediaSources,Path',token=token)
finally:
    subprocess.run(['powershell','-NoProfile','-File',str(control),'-Stop'],check=True,stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=45)
    record['Stopped']=not (native/'server.pid').exists()
    (HERE/'WINDOWS-PUBLIC-ADD-RESTART-READBACK.json').write_text(json.dumps(record,indent=2),encoding='utf-8')
    print(json.dumps({k:v for k,v in record.items() if k in ('Before','AddResult','After','Settled','Gate','Stopped')}))
