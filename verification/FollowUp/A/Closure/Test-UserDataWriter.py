"""Private mutation responses reauthorize at the actual native writer."""
import importlib.util,pathlib,json,time,concurrent.futures,os
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('playlist_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
action=os.environ.get('A_CLOSURE_USERDATA_ACTION','favorite');revoke=os.environ.get('A_CLOSURE_USERDATA_REVOKE','profile')
assert action in ('favorite','played','rating') and revoke in ('profile','logout','disabled')
n.NAME='emby-youtube-a-userdata-'+action+'-'+revoke;n.RELAY=n.NAME+'-http';n.PORT=18132;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/'
def follow(subjects):
    n.EVIDENCE['UserDataWriterRunnerSHA256']=m.digest(pathlib.Path(__file__))
    n.EVIDENCE['Action']=action;n.EVIDENCE['Revocation']=revoke
    a=subjects['a'];b=subjects['b']
    def path(s):return f"Users/{s['Id']}/"+({'favorite':'FavoriteItems/','played':'PlayedItems/','rating':'Items/'}[action])+s['Video']+('/Rating?Likes=true' if action=='rating' else '')
    def state(s):return n.call(f"PersonalChannelsFixture/MutationAudit?ItemId={s['Video']}&UserId={s['Id']}")['State']
    before=state(a)
    n.call('PersonalChannelsFixture/NativeListWriteGate',dict(OwnerUserId=a['Id']))
    with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
        pending=pool.submit(n.request,path(a),None,a['Token'],'POST');deadline=time.monotonic()+15
        while not n.call('PersonalChannelsFixture/NativeListWriteGate')['Reached']:
            if time.monotonic()>deadline:raise RuntimeError('Mutation result did not reach actual protected native writer')
            time.sleep(.05)
        stored=state(a)
        n.check('Actual native mutation completed before response pause',stored['IsFavorite'] if action=='favorite' else stored['Played'] if action=='played' else stored==before,State=stored,RatingNativeNoOp=action=='rating')
        try:
            if revoke=='profile':
                result=n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=a['Profile']['Revision']),token=a['Token'])
                n.check('Profile deletion persists while response is paused',result['State']=='Deleted')
            elif revoke=='logout':
                n.call('Sessions/Logout',token=a['Token'],method='POST')
                code,_,_=n.request(f"Users/{a['Id']}/Items/{a['Video']}",token=a['Token'])
                n.check('Native logout actually deactivated authentication',code in (401,403),Status=code)
            else:
                user=n.call('Users/'+a['Id']);policy=user['Policy'];policy['IsDisabled']=True
                n.call('Users/'+a['Id']+'/Policy',policy)
                n.check('Native account disabled readback',n.call('Users/'+a['Id'])['Policy']['IsDisabled'])
            own=n.call(path(b),token=b['Token'],method='POST')
            n.check('Independent B private metadata remains usable',n.call(f"Users/{b['Id']}/Items/{b['Video']}",token=b['Token'])['Id']==b['Video'])
            n.call('PersonalChannelsFixture/NativeListWriteGate',dict(Release=True))
            code,raw,headers=pending.result()
            entity=[k for k in headers if k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges')]
            n.check('Mutation result revoked before any native response body',code==404 and raw==b'Items not found.' and not entity,Status=code,EntityHeaders=entity)
        finally:n.call('PersonalChannelsFixture/NativeListWriteGate',dict(Release=True))
    n.EVIDENCE['PrivateMutationWriterIsolationVerified']=True
    n.EVIDENCE['Scope']='Native mutation committed under owner lease, actual registered StreamWriter paused, then profile revocation/logout/account disabling; pending response must be generic404 without entity headers. Independent B positive; synthetic media.'
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
