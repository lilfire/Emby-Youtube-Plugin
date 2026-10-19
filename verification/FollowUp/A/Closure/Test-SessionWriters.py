"""Pause many actual private result writers, then revoke their authentication."""
import importlib.util,pathlib,json,time,concurrent.futures,os
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('playlist_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
revoke=os.environ.get('A_CLOSURE_SESSION_REVOKE','logout');assert revoke in ('logout','disabled','profile')
n.NAME='emby-youtube-a-session-'+revoke;n.RELAY=n.NAME+'-http';n.PORT=18133;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/'
def follow(subjects):
    n.EVIDENCE['SessionWriterRunnerSHA256']=m.digest(pathlib.Path(__file__));n.EVIDENCE['Revocation']=revoke
    public=next(f for f in n.call('Library/VirtualFolders/Query')['Items'] if f['Name']=='Public Inventory Fixture')
    for owner,root in [('a',subjects['a']['Library']),('b',subjects['b']['Library']),('p',public)]:
        actor=subjects['b' if owner=='b' else 'a']
        n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=actor['Id'],RootKey=int(root['ItemId']),Count=4,Public=owner=='p'))
        n.call('PersonalChannelsFixture/DiscoverySeed',dict(RootKey=int(root['ItemId']),Owner=owner))
        audio=n.call('PersonalChannelsFixture/DiscoveryMusic',dict(RootKey=int(root['ItemId']),Owner=owner,SeparateLibrary=True))
        # Materialize the native Audio DTO's artist links before testing the
        # artist indexes; fixture CreateItems alone does not initialize them.
        n.call(f"Users/{actor['Id']}/Items/{audio['Id']}",token=actor['Token'])
    a=subjects['a'];b=subjects['b'];uid=a['Id']
    n.call(f"Users/{uid}/PlayedItems/{a['Video']}",token=a['Token'],method='POST')
    n.call(f"Users/{uid}/FavoriteItems/{a['Video']}",token=a['Token'],method='POST')
    people=n.call(f"Persons?UserId={uid}&Recursive=true&IncludeItemTypes=Movie&Limit=100",token=a['Token'])['Items']
    person=next(p['Id'] for p in people if p['Name']=='DiscoveryPerson_a')
    n.call('PersonalChannelsFixture/DiscoveryCredits')
    playlist=n.call('Playlists',dict(Name='A-closure-session-private',UserId=uid,Ids=a['Video'],MediaType='Video',IsPublic=True),token=a['Token'])['Id']
    folders=n.call('Library/VirtualFolders/Query')['Items']
    for subject in subjects.values():
        policy=n.call('Users/'+subject['Id'])['Policy']
        policy.update(EnableAllFolders=True,EnabledFolders=[f['Guid'] for f in folders])
        n.call('Users/'+subject['Id']+'/Policy',policy)
    time.sleep(2)
    routes=[
        ('Items',f'Items?UserId={uid}&Recursive=true&IncludeItemTypes=Movie&Limit=100',{a['Video']}),
        ('Views',f'Users/{uid}/Views?AllowDynamicChildren=false&IncludeHidden=true',{a['Library']['Name']}),
        ('Latest',f'Users/{uid}/Items/Latest?IncludeItemTypes=Movie&GroupItems=false&Limit=100',{'NextFive_a_00000'}),
        ('Recommendations',f'Movies/Recommendations?UserId={uid}&CategoryLimit=100&ItemLimit=100',{a['Video'],'PrivateNativeVideo_a_client'}),
        ('Persons',f'Persons?UserId={uid}&Recursive=true&IncludeItemTypes=Movie&Limit=100',{'DiscoveryPerson_a'}),
        ('Years',f'Years?UserId={uid}&Recursive=true&IncludeItemTypes=Movie&Limit=100',{'2001'}),
        ('OfficialRatings',f'OfficialRatings?UserId={uid}&Recursive=true&IncludeItemTypes=Movie&Limit=100',{'DiscoveryRating_a'}),
        ('Artists',f'Artists?UserId={uid}&Recursive=true&Limit=100',{'AArtist_Private'}),
        ('AlbumArtists',f'Artists/AlbumArtists?UserId={uid}&Recursive=true&Limit=100',{'AAlbumArtist_Private'}),
        ('MusicGenres',f'MusicGenres?UserId={uid}&Recursive=true&Limit=100',{'DiscoveryMusicGenre_a'}),
        ('ArtistPrefixes',f'Artists/Prefixes?UserId={uid}&Recursive=true',{'A'}),
        ('Credits',f'Persons/{person}/Credits?UserId={uid}',{'SyntheticActorCredit_DiscoveryPerson_a'}),
        ('PlaylistItems',f'Playlists/{playlist}/Items?UserId={uid}',{a['Video']}),
        ('PersonDirect',f'Persons/DiscoveryPerson_a?UserId={uid}',{'DiscoveryPerson_a'}),
        ('HomeSections',f'Users/{uid}/HomeSections',{a['Library']['Name']}),
        ('Ancestors',f"Items/{a['Video']}/Ancestors?UserId={uid}",{a['Library']['Name']}),
        ('MediaFolders','Library/MediaFolders',{a['Library']['Name']}),
        ('SelectableMediaFolders','Library/SelectableMediaFolders',{a['Library']['Name']}),
    ]
    for label,path,markers in routes:
        code,raw,_=n.request(path,token=a['Token']);body=json.loads(raw) if code==200 else {}
        n.check('Meaningful private positive before revocation '+label,code==200 and n.has_reference(body,markers),Status=code,Result=body)
    n.call('PersonalChannelsFixture/NativeListWriteGate',dict(OwnerUserId=uid,Many=True))
    with concurrent.futures.ThreadPoolExecutor(max_workers=len(routes)) as pool:
        pending=[(label,pool.submit(n.request,path,None,a['Token'])) for label,path,_ in routes]
        deadline=time.monotonic()+45
        try:
            while True:
                gate=n.call('PersonalChannelsFixture/NativeListWriteGate')
                if gate['ReachedCount']==len(routes):break
                if time.monotonic()>deadline or any(f.done() for _,f in pending):
                    n.EVIDENCE['PrematureResponses']=[dict(Route=label,Status=f.result()[0]) for label,f in pending if f.done()]
                    raise RuntimeError('Not every actual private writer reached the pause')
                time.sleep(.05)
            n.check('All actual registered private writers paused before authorization',gate['ActiveCount']==len(routes) and not gate['TimedOut'],Writers=gate['ReachedCount'])
            if revoke=='logout':
                n.call('Sessions/Logout',token=a['Token'],method='POST')
            elif revoke=='disabled':
                policy=n.call('Users/'+uid)['Policy'];policy['IsDisabled']=True;n.call('Users/'+uid+'/Policy',policy)
                n.check('Account disabling read back',n.call('Users/'+uid)['Policy']['IsDisabled'])
            else:
                profile=n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=a['Profile']['Revision']),token=a['Token'])
                n.check('Profile deletion stored before output resumes',profile['State']=='Deleted')
            result=n.call(f"Items?UserId={b['Id']}&Recursive=true&IncludeItemTypes=Movie&Limit=100",token=b['Token'])
            n.check('Independent B private positive while all A responses wait',n.has_reference(result,{b['Video']}) and not n.has_reference(result,{a['Video']}))
            n.call('PersonalChannelsFixture/NativeListWriteGate',dict(Release=True))
            for label,future in pending:
                code,raw,headers=future.result()
                entity=[k for k in headers if k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges')]
                n.check('Revoked actual private writer '+label,code==404 and raw==b'Items not found.' and not entity,Status=code,EntityHeaders=entity)
        finally:n.call('PersonalChannelsFixture/NativeListWriteGate',dict(Release=True))
    n.EVIDENCE['SessionWriterIsolationVerified']=True
    n.EVIDENCE['Scope']='18 meaningful private native HTTP result families paused at their registered writers, before final authorization; logout/account disabling/profile deletion, independent B positive, generic denial without entity headers. Synthetic media and external Credits transport.'
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
