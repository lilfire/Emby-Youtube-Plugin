"""Native raw-path route observation on fresh, Publisher-created private roots."""
import argparse, hashlib, json, pathlib, urllib.error, urllib.parse, urllib.request

root=pathlib.Path(__file__).resolve().parents[4]
p=argparse.ArgumentParser(); p.add_argument('--fixture',type=pathlib.Path,required=True)
a=p.parse_args(); fixture=a.fixture.resolve(strict=True)
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
assert fixture.parent==storage and fixture.name.startswith('d-closure-file-20261027-')
output=fixture/'file-route.json'; assert not output.exists()
state=json.loads((root/'verification/PersonalChannels/bin/native-client-state.json').read_text(encoding='utf-8-sig'))
assert pathlib.Path(state['FixtureRoot']).resolve()==fixture
admin=json.loads((fixture/'test-auth.json').read_text(encoding='utf-8-sig'))['Token']
base='http://127.0.0.1:18180/emby/'; users={}; published={}; rows=[]; cleanup={}; completed=False
sidecar=None; public=None
devices={admin:'d-file-admin'}
sources=list(root.glob('*.cs'))+list(root.glob('*.csproj'))+[pathlib.Path(__file__).resolve()]
before={str(q.relative_to(root)).replace('\\','/'):hashlib.sha256(q.read_bytes()).hexdigest().upper() for q in sources}

def request(path,token=admin,method='GET',body=None,device=None):
    device=device or devices.get(token,'d-file-anonymous')
    headers={'Content-Type':'application/json','Authorization':'MediaBrowser Client="D raw path",Device="Isolated",DeviceId="'+device+'",Version="1"'}
    if token: headers['X-Emby-Token']=token
    data=json.dumps(body).encode() if body is not None else None
    try: response=urllib.request.urlopen(urllib.request.Request(base+path,data=data,headers=headers,method=method),timeout=30)
    except urllib.error.HTTPError as error: response=error
    with response: return response.status,response.read(),dict(response.headers)

def call(path,token=admin,method='GET',body=None,device=None):
    status,data,_=request(path,token,method,body,device); assert status in (200,204), 'Native setup HTTP '+str(status)
    return json.loads(data) if data else None

def persist():
    result=dict(Completed=completed,DClosed=False,Scope='Actual native Items/File GET raw path; isolated synthetic subtitle sidecar in Publisher private root and public controls',
        SourceSHA256=before,SourcesUnchanged=all(hashlib.sha256((root/k).read_bytes()).hexdigest().upper()==v for k,v in before.items()),
        PluginSHA256=hashlib.sha256((fixture/'data/plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper(),
        Observations=rows,Cleanup=cleanup,IsolationPassed=bool(rows) and all(row['Passed'] for row in rows))
    temporary=output.with_suffix('.json.tmp'); temporary.write_text(json.dumps(result,indent=2)+'\n'); temporary.replace(output)

try:
    call('PersonalChannelsFixture/ProductionServiceGate',method='POST',body={'DisableExperimentalGuard':True})
    for owner in ('a','b'):
        user=next(x for x in state['Users'] if x['Owner']==owner)
        login=call('Users/AuthenticateByName',method='POST',body={'Username':user['Name'],'Pw':''},device='d-file-'+owner)
        devices[login['AccessToken']]='d-file-'+owner
        users[owner]=dict(Id=user['UserId'],Token=login['AccessToken'])
        policy=call('Users/'+user['UserId'])['Policy']; policy['EnableAllFolders']=True
        call('Users/'+user['UserId']+'/Policy',method='POST',body=policy)
        call('YouTubePlugin/MyProfile',login['AccessToken'],'POST',{'ExpectedRevision':0,'Channels':['UC'+owner*22]})
        library=next(x for x in state['Libraries'] if x['Owner']==owner)
        published[owner]=call('FollowUpB/Publish',method='POST',body={'OwnerUserId':user['UserId'],
            'Source':str(pathlib.Path(library['Folder'])/('PrivateNativeVideo_'+owner+'_client.mp4')),'VideoId':'DFile'+owner.upper()+'00001'})
        assert published[owner]['ContentProofRecorded']
    private=pathlib.Path(published['a']['VideoPath']).resolve(strict=True); assert private.is_relative_to(fixture)
    sidecar=private.with_suffix('.srt'); assert not sidecar.exists()
    private_bytes=b'1\n00:00:00,000 --> 00:00:04,000\nPrivateRawPathFixture_A\n'
    library=next(x for x in state['Libraries'] if x['Owner']=='a')
    public=pathlib.Path(library['Folder'])/'d-public-raw-path.srt'; assert public.is_relative_to(fixture) and not public.exists()
    public_bytes=b'1\n00:00:00,000 --> 00:00:04,000\nPublicRawPathFixture\n'; public.write_bytes(public_bytes)
    for kind,path,expected in [('PrivateOriginal',private,private.read_bytes()),('PrivateSidecar',sidecar,private_bytes),('PublicSidecar',public,public_bytes)]:
        if kind=='PrivateSidecar': sidecar.write_bytes(private_bytes)
        for actor,token in [('a',users['a']['Token']),('b',users['b']['Token']),('serverkey',admin),('anonymous',None)]:
            status,data,headers=request('Items/File?'+urllib.parse.urlencode({'Id':str(path)}),token)
            entity=[k for k in headers if k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges','location','content-location')]
            matches=data==expected
            must_deny=kind=='PrivateSidecar' or kind=='PrivateOriginal' and actor!='a'
            passed=(status in (401,403,404) and not matches and not entity) if must_deny else status==200 and matches
            rows.append(dict(PathKind=kind,Actor=actor,Status=status,Bytes=len(data),MatchesExpected=matches,EntityHeaders=entity,Passed=passed))
            persist()
    sidecar.unlink(); public.unlink(); completed=True
finally:
    try:
        # Remove only exact sidecars created by this probe before retirement;
        # extra unregistered files correctly prevent normal publisher cleanup.
        for path,expected in [(sidecar,locals().get('private_bytes')),(public,locals().get('public_bytes'))]:
            if path is not None and path.exists():
                assert path.resolve().is_relative_to(fixture) and path.read_bytes()==expected
                path.unlink()
        for owner,user in users.items():
            profile=call('YouTubePlugin/MyProfile',user['Token'])
            if profile['State']!='Deleted': call('YouTubePlugin/MyProfile/Delete',user['Token'],'POST',{'ExpectedRevision':profile['Revision']})
            if owner in published: call('FollowUpB/Retire',method='POST',body={'OwnerUserId':user['Id']}); cleanup[owner+'Retired']=True
    finally: persist()
print(json.dumps(dict(Completed=completed,Observations=len(rows),IsolationPassed=all(x['Passed'] for x in rows))))
