"""Positive/negative native playlist contract, real publisher and persisted state."""
import importlib.util,pathlib,json,time,hashlib,concurrent.futures
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('playlist_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
n=m.n

def contract(subjects):
    n.EVIDENCE['Scope']='Actual native HTTP, NativePublisher/journal, derived playlist ledger, SQLite ListItems and restart. Synthetic media; no Google.'
    n.EVIDENCE['RunnerSHA256']=hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest().upper()
    n.EVIDENCE['FixtureSourceSHA256']=hashlib.sha256((n.REPO/'verification/FollowUp/A/Closure/PlaylistAudit.cs').read_bytes()).hexdigest().upper()
    for actor,s in subjects.items():
        published=n.call('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=s['Id']))
        n.check(actor+' actual NativePublisher video',bool(published['Video']))
        s['Video']=published['Video']
        s['PublishedRoot']=published['Root']
    time.sleep(.75)
    public=n.call("Items?Recursive=true&SearchTerm=PublicInventoryVideo",token=subjects['a']['Token'])['Items']
    n.check('Public source positive',len(public)==1)
    public_id=public[0]['Id']
    playlists={}
    def state(pid):return n.call('PersonalChannelsFixture/PlaylistState?Id='+pid)
    def quiet():
        deadline=time.monotonic()+15;last=None;since=time.monotonic()
        while True:
            barrier=n.call('PersonalChannelsFixture/PlaylistGateStatus')['Barrier']
            if barrier['Writers'] or barrier['Waiting'] or barrier['Version']!=last:since=time.monotonic()
            last=barrier['Version']
            if time.monotonic()-since>=1:return last
            if time.monotonic()>deadline:raise RuntimeError('Native playlist metadata refresh did not settle')
            time.sleep(.1)
    n.EVIDENCE['RemovalEntryTransitions']=transitions=[]
    def contents(pid,s,limit=100,start=0,claim=None):
        status,raw,headers=n.request(f"Playlists/{pid}/Items?UserId={claim or s['Id']}&Limit={limit}&StartIndex={start}",token=s['Token'])
        return status,json.loads(raw) if status==200 else {},raw,headers
    def denied(label,route,s,body=None,method=None):
        code,raw,headers=n.request(route,body,token=s['Token'] if s else '',method=method)
        forbidden=[x['Video'].encode() for x in subjects.values()]
        forbidden += [x.encode() for x in ('restore00a1','restore00b1','PrivateNativeVideo_a_client','PrivateNativeVideo_b_client','RecoveryNative_a','RecoveryNative_b')]
        entity={k.lower() for k in headers}&{'etag','last-modified','content-disposition','content-range','accept-ranges'}
        generic=code!=404 or raw in (b'Item not found.',b'Items not found.')
        n.check(label,code in (401,403,404) and generic and not entity and not any(x in raw for x in forbidden),Status=code,EntityHeaders=len(entity),Generic404=generic)
    for actor,s in subjects.items():
        other=subjects['b' if actor=='a' else 'a']
        created=n.call('Playlists',dict(Name='A-closure-contract-'+actor,UserId=s['Id'],Ids=s['Video']+','+public_id,MediaType='Video',IsPublic=True),token=s['Token'])
        pid=created['Id'];playlists[actor]=pid
        persisted=state(pid)
        n.check(actor+' persisted private/public members and derived binding',set(persisted['Items'])=={s['Video'],public_id} and persisted['Total']==2 and persisted['Bound'] and persisted['Derived'])
        time.sleep(.75)
        for claim in (s['Id'],other['Id']):
            for start,limit,expected in [(0,100,2),(0,1,1),(1,1,1),(0,0,0)]:
                code,body,_,_=contents(pid,s,limit,start,claim)
                n.check(actor+f' owner content/count/page {start}/{limit} claim '+('own' if claim==s['Id'] else 'foreign'),code==200 and len(body['Items'])==expected and body['TotalRecordCount']==2 and all(i['Id'] in (s['Video'],public_id) for i in body['Items']),Status=code)
        denied(actor+' foreign playlist content',f"Playlists/{pid}/Items?UserId={s['Id']}",other)
        denied(actor+' anonymous playlist content',f"Playlists/{pid}/Items?UserId={s['Id']}",None)
        denied(actor+' foreign direct playlist',f"Users/{other['Id']}/Items/{pid}",other)
        for ids in (other['Video'],s['Video']+','+other['Video']):
            denied(actor+' rejects foreign create without native side effect','Playlists',s,dict(Name='A-closure-rejected',UserId=s['Id'],Ids=ids,MediaType='Video'))
        denied(actor+' spoofed creator','Playlists',s,dict(Name='A-closure-rejected',UserId=other['Id'],Ids=public_id,MediaType='Video'))
        denied(actor+' spoofed addition subject',f"Playlists/{pid}/Items?UserId={other['Id']}&Ids={public_id}",s,{})
        info=n.call(f"Playlists/{pid}/AddToPlaylistInfo?UserId={s['Id']}&Ids={s['Video']}",token=s['Token'])
        n.check(actor+' native add-info positive count and duplicate',info['ItemCount']==1 and info['ContainsDuplicates'])
        denied(actor+' foreign add-info private source',f"Playlists/{pid}/AddToPlaylistInfo?UserId={other['Id']}&Ids={s['Video']}",other)
        for ids in (other['Video'],s['Video']+','+other['Video'],'999999999999'):
            denied(actor+' rejects addition '+('missing' if ids.startswith('999') else 'foreign'),f"Playlists/{pid}/Items?UserId={s['Id']}&Ids={ids}",s,{})
            n.check(actor+' rejected add leaves native rows intact',state(pid)['Items']==persisted['Items'])
        n.call('PersonalChannelsFixture/PlaylistCommitSwap',dict(Source=int(other['Video'])))
        try:
            denied(actor+' native expanded source swap rejected at commit',f"Playlists/{pid}/Items?UserId={s['Id']}&Ids={s['Video']}",s,{})
            after=state(pid)
            n.check(actor+' actual swap ran and native rows remained intact',after['Swapped']==1 and after['Items']==persisted['Items'])
        finally:n.call('PersonalChannelsFixture/PlaylistCommitSwap',dict(Clear=True))
        code,body,_,_=contents(pid,s)
        entries=[i.get('PlaylistItemId') for i in body.get('Items',[])]
        n.check(actor+' native entry keys for removal',code==200 and len(entries)==2 and all(entries))
        original_order=[i['Id'] for i in body['Items']]
        denied(actor+' foreign native move',f"Playlists/{pid}/Items/{entries[0]}/Move/1",other,{})
        n.call(f"Playlists/{pid}/Items/{entries[0]}/Move/1",{},token=s['Token'])
        move_version=quiet()
        code,moved,_,_=contents(pid,s)
        n.check(actor+' actual native move changes order',code==200 and [i['Id'] for i in moved['Items']]==list(reversed(original_order)),Status=code)
        moved_entries=[i.get('PlaylistItemId') for i in moved.get('Items',[])]
        n.check(actor+' fresh native entry keys after move',len(moved_entries)==2 and all(moved_entries))
        n.call(f"Playlists/{pid}/Items/Delete?EntryIds={moved_entries[0]}",{},token=s['Token'])
        post_version=quiet();post_state=state(pid)
        n.check(actor+' POST removal alias persists one removed row',post_state['Total']==1 and post_state['Items']==[moved['Items'][1]['Id']],NativeRows=post_state)
        code,remaining,_,_=contents(pid,s)
        remaining_entries=[i.get('PlaylistItemId') for i in remaining.get('Items',[])]
        n.check(actor+' fresh actual remaining entry key before DELETE',code==200 and len(remaining_entries)==1 and all(remaining_entries) and [i['Id'] for i in remaining['Items']]==post_state['Items'])
        transitions.append(dict(Actor=actor,BeforeMoveEntries=entries,AfterMoveEntries=moved_entries,AfterPostEntries=remaining_entries,AfterMoveVersion=move_version,AfterPostVersion=post_version,PostRemovedSource=moved['Items'][0]['Id'],RemainingSource=post_state['Items'][0]))
        denied(actor+' foreign removal',f"Playlists/{pid}/Items?EntryIds={','.join(remaining_entries)}",other,method='DELETE')
        n.call(f"Playlists/{pid}/Items?EntryIds={','.join(remaining_entries)}",token=s['Token'],method='DELETE')
        quiet()
        empty=state(pid)
        n.check(actor+' removal empties rows and preserves private derivation',empty['Total']==0 and empty['Items']==[] and empty['Bound'] and empty['Derived'],NativeRows=empty)
        denied(actor+' empty derived playlist remains private',f"Users/{other['Id']}/Items/{pid}",other)
        n.call(f"Playlists/{pid}/Items?UserId={s['Id']}&Ids={s['Video']}",{},token=s['Token'])
        n.check(actor+' own re-add persists',state(pid)['Items']==[s['Video']])
        public_added=n.call(f"Playlists/{pid}/Items?UserId={s['Id']}&Ids={public_id}",{},token=s['Token'])
        public_after=state(pid)
        n.check(actor+' public add to private playlist preserves derivation',set(public_after['Items'])=={s['Video'],public_id} and public_after['Derived'],NativeAddResult=public_added,NativeRows=public_after)
    rejected=n.call('PersonalChannelsFixture/PlaylistState')
    n.check('Rejected creates made no persisted native playlist',rejected['RejectedCount']==0)
    # Public-only content remains a positive native control for both accounts.
    public_playlist=n.call('Playlists',dict(Name='A-closure-public',UserId=subjects['a']['Id'],Ids=public_id,MediaType='Video',IsPublic=True),token=subjects['a']['Token'])['Id']
    time.sleep(.75)
    for actor,s in subjects.items():
        code,body,_,_=contents(public_playlist,s)
        n.check(actor+' public playlist content positive',code==200 and [i['Id'] for i in body['Items']]==[public_id],Status=code)
    timing='PersonalChannelsFixture/NativeListWriteGate'
    n.call(timing,dict(OwnerUserId=subjects['a']['Id'],AfterCheck=False))
    with concurrent.futures.ThreadPoolExecutor() as pool:
        s=subjects['a'];pid=playlists['a']
        pending=pool.submit(n.request,f"Playlists/{pid}/Items?UserId={s['Id']}&Ids={public_id}&SkipDuplicates=true",{},s['Token'])
        try:
            deadline=time.monotonic()+8
            while not n.call(timing)['Active']:
                if time.monotonic()>deadline:raise RuntimeError('Private-target public-source writer did not pause')
                time.sleep(.05)
            n.check('Actual private-target/public-source mutation writer paused',not pending.done())
            deleted=n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=s['Profile']['Revision']),token=s['Token'])
            n.check('Profile deletion persisted before actual writer release',deleted['State']=='Deleted' and not pending.done())
        finally:n.call(timing,dict(Release=True))
        code,raw,headers=pending.result()
        entities={k.lower() for k in headers}&{'etag','last-modified','content-disposition','content-range','accept-ranges'}
        n.check('Revoked actual mutation writer denies without metadata/count/entity headers',code==404 and raw==b'Items not found.' and not entities,Status=code,EntityHeaders=len(entities))
    for phase in ('Deleted with residual native state','Cleaned','Restarted'):
        if phase=='Cleaned':
            result=n.call('PersonalChannelsFixture/PlaylistCleanup',dict(OwnerUserId=subjects['a']['Id']))
            roots={str(f['ItemId']) for f in n.call('Library/VirtualFolders/Query')['Items']}
            n.check('Production lifecycle invoked explicitly removes A library',result['Completed'] and subjects['a']['PublishedRoot'] not in roots)
            time.sleep(.75)
        if phase=='Restarted':
            n.docker('restart','--time','15',n.NAME);n.wait_ready()
            status=n.wait_gates();n.check('List gate/barrier after native restart',status['Installed'] and status['SourceBarrierInstalled'])
            n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        for actor,s in subjects.items():
            for viewer in subjects.values():
                if actor=='a' or viewer['Id']!=s['Id']:
                    denied(phase+' derived playlist denial '+actor,f"Playlists/{playlists[actor]}/Items?UserId={s['Id']}",viewer)
                else:
                    code,body,_,_=contents(playlists[actor],viewer)
                    n.check(phase+' surviving owner positive',code==200 and {i['Id'] for i in body['Items']}=={s['Video'],public_id},Status=code)
            n.check(phase+' native derived binding persisted '+actor,state(playlists[actor])['Derived'])
        for actor,s in subjects.items():
            code,body,_,_=contents(public_playlist,s)
            n.check(phase+' public positive '+actor,code==200 and [i['Id'] for i in body['Items']]==[public_id],Status=code)

n.FOLLOW_UP=contract
if __name__=='__main__':n.main()
