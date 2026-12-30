"""Actual native playlist hook failures and real Audio playlist controls."""
import importlib.util,pathlib,json,time,os
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('playlist_boundaries',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n

def follow(subjects):
    n.EVIDENCE['BoundaryRunnerSHA256']=m.digest(pathlib.Path(__file__))
    if os.environ.get('A_CLOSURE_PLAYLIST_AUDIO_ONLY')=='1':return audio_controls(subjects)
    a=subjects['a'];b=subjects['b']
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=a['Token'])['Items'][0]['Id']
    for s in subjects.values():
        s['Video']=n.call('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=s['Id']))['Video']
    playlist=n.call('Playlists',dict(Name='A-closure-hook-positive',UserId=a['Id'],Ids=a['Video'],MediaType='Video',IsPublic=True),token=a['Token'])['Id']
    time.sleep(.75)
    def state():return n.call('PersonalChannelsFixture/PlaylistState?Id='+playlist)
    def denied(label,path,body=None,actor=a,method=None):
        code,raw,headers=n.request(path,body,token=actor['Token'],method=method)
        entity=[k for k in headers if k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges')]
        n.check(label,code==404 and raw in (b'Item not found.',b'Items not found.') and not entity,Status=code,EntityHeaders=entity)
    for hook in ('AddListItems','CreateItem','GetChildFolder'):
        for fault,restore in (('Lose','Restore'),('Compete','ClearCompetitor')):
            before=state()
            injected=n.call('PersonalChannelsFixture/MutationAudit',dict(PlaylistHook=hook,Patch=fault))
            try:
                n.check(hook+' detects '+fault,not injected['Installed'])
                for source,identifier in (('private',a['Video']),('public',public)):
                    denied(hook+' '+fault+' '+source+' create','Playlists',dict(Name='A-closure-rejected',UserId=a['Id'],Ids=identifier,MediaType='Video'))
                    denied(hook+' '+fault+' '+source+' add',f"Playlists/{playlist}/Items?UserId={a['Id']}&Ids={identifier}",{})
                    denied(hook+' '+fault+' '+source+' add-info',f"Playlists/{playlist}/AddToPlaylistInfo?UserId={a['Id']}&Ids={identifier}")
                n.check(hook+' '+fault+' no persisted membership change',state()['Items']==before['Items'])
                n.check(hook+' '+fault+' no persisted rejected create',n.call('PersonalChannelsFixture/PlaylistState')['RejectedCount']==0)
            finally:
                restored=n.call('PersonalChannelsFixture/MutationAudit',dict(PlaylistHook=hook,Patch=restore))
                n.check(hook+' restored after '+fault,restored['Installed'])
            n.call(f"Playlists/{playlist}/Items?UserId={a['Id']}&Ids={public}&SkipDuplicates=true",{},token=a['Token'])
            body=n.call(f"Playlists/{playlist}/Items?UserId={a['Id']}",token=a['Token'])
            n.check(hook+' '+fault+' restored owner content positive',{i['Id'] for i in body['Items']}=={a['Video'],public})
    n.EVIDENCE['PlaylistHookFailuresVerified']=True
    n.EVIDENCE['Scope']='All three native playlist hooks: actual loss/competition with no native create/add effect, exact restoration and meaningful actual publisher owner positive. Synthetic profiles/media; no Google.'

def audio_controls(subjects):
    a=subjects['a'];b=subjects['b']
    def denied(label,path,body=None,actor=None):
        assert actor is not None
        code,raw,headers=n.request(path,body,token=actor['Token'])
        entity=[k for k in headers if k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges')]
        n.check(label,code==404 and raw in (b'Item not found.',b'Items not found.') and not entity,Status=code,EntityHeaders=entity)
    roots=n.call('Library/VirtualFolders/Query')['Items']
    public_root=next(r for r in roots if r['Name']=='Public Inventory Fixture')
    audio={}
    for owner,root in [('a',a['Library']),('b',b['Library']),('p',public_root)]:
        audio[owner]=str(n.call('PersonalChannelsFixture/DiscoveryMusic',dict(RootKey=int(root['ItemId']),Owner=owner,SeparateLibrary=True))['Id'])
    folders=n.call('Library/VirtualFolders/Query')['Items']
    for s in subjects.values():
        policy=n.call('Users/'+s['Id'])['Policy'];policy.update(EnableAllFolders=True,EnabledFolders=[f['Guid'] for f in folders])
        n.call('Users/'+s['Id']+'/Policy',policy)
    time.sleep(2)
    audio_playlists={}
    for actor,s in subjects.items():
        other=subjects['b' if actor=='a' else 'a']
        song=n.call(f"Users/{s['Id']}/Items/{audio[actor]}",token=s['Token'])
        n.check(actor+' real native Audio positive',song['Type']=='Audio' and song['Name']=='DiscoverySong_'+actor)
        public_song=n.call(f"Users/{s['Id']}/Items/{audio['p']}",token=s['Token'])
        n.check(actor+' real public Audio positive',public_song['Type']=='Audio' and public_song['Name']=='DiscoverySong_p')
        code,raw,_=n.request('Playlists',dict(Name='A-closure-audio-'+actor,UserId=s['Id'],Ids=audio[actor]+','+audio['p'],MediaType='Audio',IsPublic=True),token=s['Token'])
        diagnostic=n.call('PersonalChannelsFixture/PlaylistGateStatus')
        n.check(actor+' Audio create reaches actual native result',code==200,Status=code,Diagnostic=diagnostic)
        pid=json.loads(raw)['Id']
        audio_playlists[actor]=pid
        time.sleep(.75)
        body=n.call(f"Playlists/{pid}/Items?UserId={s['Id']}",token=s['Token'])
        n.check(actor+' actual private/public Audio playlist content and count',{i['Id'] for i in body['Items']}=={audio[actor],audio['p']} and body['TotalRecordCount']==2)
        denied(actor+' foreign Audio playlist',f"Playlists/{pid}/Items?UserId={other['Id']}",actor=other)
        denied(actor+' foreign Audio addition',f"Playlists/{pid}/Items?UserId={s['Id']}&Ids={audio[other['Owner']]}",{},actor=s)
        denied(actor+' foreign Audio create','Playlists',dict(Name='A-closure-rejected',UserId=s['Id'],Ids=audio[other['Owner']],MediaType='Audio'),actor=s)
        n.check(actor+' Audio playlist persisted derivation',n.call('PersonalChannelsFixture/PlaylistState?Id='+pid)['Derived'])
        n.check(actor+' rejected Audio addition left members unchanged',set(n.call('PersonalChannelsFixture/PlaylistState?Id='+pid)['Items'])=={audio[actor],audio['p']})
    public_playlist=n.call('Playlists',dict(Name='A-closure-audio-public',UserId=a['Id'],Ids=audio['p'],MediaType='Audio',IsPublic=True),token=a['Token'])['Id']
    n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=a['Profile']['Revision']),token=a['Token'])
    for phase in ('Deleted','Restarted'):
        if phase=='Restarted':
            n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates();n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        for viewer in subjects.values():denied(phase+' A Audio playlist revoked for '+viewer['Owner'],f"Playlists/{audio_playlists['a']}/Items?UserId={viewer['Id']}",actor=viewer)
        body=n.call(f"Playlists/{audio_playlists['b']}/Items?UserId={b['Id']}",token=b['Token'])
        n.check(phase+' B Audio owner survives',{i['Id'] for i in body['Items']}=={audio['b'],audio['p']} and body['TotalRecordCount']==2)
        for viewer in subjects.values():
            body=n.call(f"Playlists/{public_playlist}/Items?UserId={viewer['Id']}",token=viewer['Token'])
            n.check(phase+' public Audio survives for '+viewer['Owner'],[i['Id'] for i in body['Items']]==[audio['p']] and body['TotalRecordCount']==1)
    n.EVIDENCE['RealAudioPlaylistsVerified']=True
    n.EVIDENCE['Scope']='Genuine MP3/Audio private-public playlists, foreign source and target denial. Synthetic native bindings before publisher journal-root exclusivity; no claim that private YouTube publishes Audio.'
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
