"""Create real persisted playlists with frozen old DLL, then upgrade offline."""
import importlib.util,pathlib,json,time,hashlib
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('playlist_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
OLD=HERE.parents[1]/'FinishFive/bin/candidate/Emby.YouTubePlugin.dll'
assert m.digest(OLD)=='8BB3D115A4CD629D41CDA251FDAE34954CF92F66B6B2B8720D2CB01D634C0103'

def follow(subjects):
    n.EVIDENCE['LegacyRunnerSHA256']=m.digest(pathlib.Path(__file__))
    for actor,s in subjects.items():
        s['Video']=n.call('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=s['Id']))['Video']
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])['Items'][0]['Id']
    def replace(plugin):
        n.docker('stop','--time','15',n.NAME)
        n.docker('cp',str(plugin),n.NAME+':/config/plugins/Emby.YouTubePlugin.dll')
        n.docker('start',n.NAME);n.wait_ready();state=n.wait_gates()
        assert state['Installed'] and state['SourceBarrierInstalled']
        n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        actual=n.docker('exec',n.NAME,'sha256sum','/config/plugins/Emby.YouTubePlugin.dll').split()[0].upper()
        n.check('Stopped DLL replacement readback',actual==m.digest(plugin),SHA256=actual)
    rows=[];n.EVIDENCE['LegacyObservations']=rows
    try:
        replace(OLD)
        n.call('PersonalChannelsFixture/PlaylistGateStatus')
        for owner,ids in [('a',[subjects['a']['Video'],public]),('b',[subjects['b']['Video'],public]),('mixed',[subjects['a']['Video'],subjects['b']['Video'],public]),('misowned',[subjects['b']['Video'],public]),('public',[public]),('public-b',[public])]:
            s=subjects['b' if owner in ('b','public-b') else 'a']
            item=n.call('Playlists',dict(Name='A-closure-legacy-'+owner,UserId=s['Id'],Ids=','.join(ids),MediaType='Video',IsPublic=True),token=s['Token'])
            rows.append(dict(Kind=owner,Id=item['Id'],NativeBefore=n.call('PersonalChannelsFixture/PlaylistState?Id='+item['Id'])))
            time.sleep(.75)
        time.sleep(.75)
        policy=n.call(f"Users/{subjects['b']['Id']}")['Policy']
        policy['IsAdministrator']=True
        n.call(f"Users/{subjects['b']['Id']}/Policy",policy)
        n.check('Foreign B is actual native administrator',n.call(f"Users/{subjects['b']['Id']}")['Policy']['IsAdministrator'])
        native_discovery={actor:n.call(f"Items?Recursive=true&IncludeItemTypes=Playlist&SearchTerm=A-closure-legacy&UserId={s['Id']}&EnableTotalRecordCount=true",token=s['Token']) for actor,s in subjects.items()}
        n.EVIDENCE['LegacyNativeDiscovery']=native_discovery
        for row in rows:
            row['OldHTTP']=[]
            for actor,s in subjects.items():
                code,raw,_=n.request(f"Playlists/{row['Id']}/Items?UserId={s['Id']}",token=s['Token'])
                body=json.loads(raw) if code==200 else {}
                if actor==('b' if row['Kind'] in ('b','public-b') else 'a'):row['EntryIds']=[i['PlaylistItemId'] for i in body.get('Items',[])]
                row['OldHTTP'].append(dict(Viewer=actor,Status=code,ForeignPresent=n.has_reference(body,{subjects['b' if actor=='a' else 'a']['Video']})))
    finally:replace(m.selected_plugin)
    for row in rows:
        row['NewHTTP']=[]
        for actor,s in subjects.items():
            for kind,path in [('Contents',f"Playlists/{row['Id']}/Items?UserId={s['Id']}"),('Direct',f"Users/{s['Id']}/Items/{row['Id']}")]:
                code,raw,headers=n.request(path,token=s['Token'])
                body=json.loads(raw) if code==200 else {}
                row['NewHTTP'].append(dict(Viewer=actor,Route=kind,Status=code,ForeignPresent=n.has_reference(body,{subjects['b' if actor=='a' else 'a']['Video']}),
                    PrivatePlaylistNamePresent=('A-closure-legacy-'+row['Kind']).encode() in raw,ChildCount=body.get('ChildCount'),Total=body.get('TotalRecordCount'),
                    EntityHeaders=sorted(k for k in headers if k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges'))))
        row['NativeAfter']=n.call('PersonalChannelsFixture/PlaylistState?Id='+row['Id'])
    n.EVIDENCE['LegacyExposureReproduced']=any(x['PrivatePlaylistNamePresent'] or x['ForeignPresent'] for r in rows if not r['Kind'].startswith('public') for x in r['NewHTTP'] if x['Viewer']!=r['Kind'])
    for row in rows:
        for observation in row['NewHTTP']:
            allowed=row['Kind'].startswith('public') or observation['Viewer']==row['Kind']
            n.check('Upgraded legacy '+row['Kind']+' '+observation['Viewer']+' '+observation['Route'],
                observation['Status']==200 and not observation['ForeignPresent'] if allowed else observation['Status']==404 and not observation['PrivatePlaylistNamePresent'] and not observation['ForeignPresent'] and not observation['EntityHeaders'])
    for actor,s in subjects.items():
        native_ids={i['Id'] for i in native_discovery[actor]['Items']}
        expected={r['Id'] for r in rows if (r['Kind']==actor or r['Kind'].startswith('public')) and r['Id'] in native_ids}
        n.check('Native discovery has owned public positive '+actor,next(r['Id'] for r in rows if r['Kind']==('public' if actor=='a' else 'public-b')) in native_ids)
        result=n.call(f"Items?Recursive=true&IncludeItemTypes=Playlist&SearchTerm=A-closure-legacy&UserId={s['Id']}&EnableTotalRecordCount=true",token=s['Token'])
        n.check('Legacy discovery filters before count '+actor,{i['Id'] for i in result['Items']}==expected and result['TotalRecordCount']==len(expected),Result=result,Expected=sorted(expected))
        for row in rows:
            allowed=row['Kind']==actor or row['Kind'].startswith('public')
            code,raw,headers=n.request(f"Users/{s['Id']}/Items/{row['NativeBefore']['ParentId']}",token=s['Token'])
            n.check('Legacy physical parent '+row['Kind']+' '+actor,code==200 if allowed else code==404 and raw==b'Item not found.' and not any(k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges') for k in headers),Status=code)
    misowned=next(r for r in rows if r['Kind']=='misowned')
    code,_,_=n.request(f"Playlists/{misowned['Id']}/Items?EntryIds={','.join(misowned['EntryIds'])}",token=subjects['b']['Token'],method='DELETE')
    n.check('Administrator source owner cannot repair another native owners list',code==404)
    n.call(f"Playlists/{misowned['Id']}/Items?EntryIds={','.join(misowned['EntryIds'])}",token=subjects['a']['Token'],method='DELETE')
    n.check('Actual native owner repairs misowned list without binding',n.call('PersonalChannelsFixture/PlaylistState?Id='+misowned['Id'])['Total']==0 and not n.call('PersonalChannelsFixture/PlaylistState?Id='+misowned['Id'])['Bound'])
    mixed=next(r for r in rows if r['Kind']=='mixed')
    before_b=n.call('PersonalChannelsFixture/PlaylistState?Id='+next(r['Id'] for r in rows if r['Kind']=='b'))
    entry_ids=','.join(mixed['EntryIds'])
    code,raw,_=n.request(f"Playlists/{mixed['Id']}/Items?EntryIds={entry_ids}",token=subjects['b']['Token'],method='DELETE')
    n.check('Foreign native actor cannot repair quarantined legacy list',code==404)
    n.call(f"Playlists/{mixed['Id']}/Items?EntryIds={entry_ids}",token=subjects['a']['Token'],method='DELETE')
    n.check('Native owner removes quarantined references without granting reads',n.call('PersonalChannelsFixture/PlaylistState?Id='+mixed['Id'])['Total']==0)
    n.check('Quarantine repair leaves B list unchanged',n.call('PersonalChannelsFixture/PlaylistState?Id='+next(r['Id'] for r in rows if r['Kind']=='b'))['Items']==before_b['Items'])
    own=next(r for r in rows if r['Kind']=='a')
    n.call(f"Playlists/{own['Id']}/Items/Delete?EntryIds={','.join(own['EntryIds'])}",{},token=subjects['a']['Token'])
    n.check('Valid migrated owner removal keeps derived authority',n.call('PersonalChannelsFixture/PlaylistState?Id='+own['Id'])['Derived'])
    deadline=time.monotonic()+10;last_version=None;quiet_since=time.monotonic()
    while True:
        barrier=n.call('PersonalChannelsFixture/PlaylistGateStatus')['Barrier']
        if barrier['Writers'] or barrier['Waiting'] or barrier['Version']!=last_version:quiet_since=time.monotonic()
        last_version=barrier['Version']
        if time.monotonic()-quiet_since>=.5:break
        if time.monotonic()>deadline:raise RuntimeError('Native metadata did not settle before at-rest removal checks')
        time.sleep(.05)
    for phase in ('After removal','Restarted','Deleted/restarted'):
        if phase=='Deleted/restarted':
            n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=subjects['a']['Profile']['Revision']),token=subjects['a']['Token'])
        if phase!='After removal':
            n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates()
            n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        for row in rows:
            for actor,s in subjects.items():
                allowed=row['Kind'].startswith('public') or row['Kind']==actor and not(phase=='Deleted/restarted' and actor=='a')
                before=n.lists()
                code,raw,headers=n.request(f"Playlists/{row['Id']}/Items?UserId={s['Id']}",token=s['Token'])
                body=json.loads(raw) if code==200 else {}
                after=n.lists()
                n.check(phase+' '+row['Kind']+' content '+actor,code==200 and body['TotalRecordCount']==(1 if row['Kind'].startswith('public') else 0 if actor=='a' else 2) if allowed else code==404 and raw==b'Items not found.',Status=code,QueryDelta=after['Queries']-before['Queries'],Before=before,After=after,Diagnostic=n.call('PersonalChannelsFixture/PlaylistGateStatus'))
                code,raw,_=n.request(f"Users/{s['Id']}/Items/{row['Id']}",token=s['Token'])
                n.check(phase+' '+row['Kind']+' metadata '+actor,code==200 if allowed else code==404 and raw==b'Item not found.',Status=code)

n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
