"""Explicit Views roots, native extra playlist view and unsupported paging."""
import importlib.util,pathlib,json,time
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('playlist_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n

def follow(subjects):
    n.EVIDENCE['ViewsRunnerSHA256']=m.digest(pathlib.Path(__file__))
    n.EVIDENCE['Scope']='Actual Linux HTTP and native Views; explicit public/private root identities, extra Playlists view, profile deletion and restart. Synthetic media; no Google.'
    public_root=next(f for f in n.call('Library/VirtualFolders/Query')['Items'] if f['Name']=='Public Inventory Fixture')
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])['Items'][0]['Id']
    for actor,s in subjects.items():
        n.call('Playlists',dict(Name='A-closure-view-count-'+actor,UserId=s['Id'],Ids=public,MediaType='Video',IsPublic=True),token=s['Token'])
        time.sleep(.75)
    playlist_view={}
    for phase in ('Active','Deleted','Restarted'):
        if phase=='Deleted':
            n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=subjects['a']['Profile']['Revision']),token=subjects['a']['Token'])
        if phase=='Restarted':
            n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates()
            n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        for actor,s in subjects.items():
            other=subjects['b' if actor=='a' else 'a']
            for dynamic in ('false','true'):
                base=f"Users/{s['Id']}/Views?AllowDynamicChildren={dynamic}&IncludeHidden=true&IncludeExternalContent=false"
                result=n.call(base,token=s['Token'])
                extra=[i for i in result['Items'] if i.get('CollectionType')=='playlists']
                n.check(phase+' unique native Playlists view '+actor+' '+dynamic,len(extra)==1,Result=result)
                view=extra[0]
                if actor not in playlist_view:
                    resolved=n.call(f"Users/{s['Id']}/Items/{view['Id']}",token=s['Token'])
                    n.check('Playlists view resolves to same native identity '+actor,resolved['Id']==view['Id'] and resolved.get('CollectionType')=='playlists',Result=resolved)
                    playlist_view[actor]=view['Id']
                expected={str(public_root['ItemId']),playlist_view[actor]}
                if actor=='b' or phase=='Active':expected.add(str(s['Library']['ItemId']))
                ids=[i['Id'] for i in result['Items']]
                foreign={str(other['Library']['ItemId']),other['Library']['Guid'],other['Video']}
                if actor=='a' and phase!='Active':foreign.add(str(s['Library']['ItemId']))
                n.check(phase+' explicit Views roots and count '+actor+' '+dynamic,
                    set(ids)==expected and len(ids)==len(expected) and result['TotalRecordCount']==len(expected) and not n.has_reference(result,foreign),
                    Result=result,Expected=sorted(expected),PublicRoot=public_root['ItemId'])
                for start in (0,1,2,50):
                    # This DTO has no StartIndex/Limit. The native handler emits
                    # the complete array and its length. Prove ignored options
                    # explicitly; do not mislabel these as supported pages.
                    page=n.call(base+f'&StartIndex={start}&Limit=1',token=s['Token'])
                    n.check(phase+' unsupported Views paging returns complete set '+actor+' '+dynamic+' '+str(start),
                        [i['Id'] for i in page['Items']]==ids and page['TotalRecordCount']==len(expected),Total=page['TotalRecordCount'],Size=len(page['Items']))
                spoof=base.replace(s['Id'],other['Id'])
                code,raw,headers=n.request(spoof,token=s['Token'])
                body=json.loads(raw) if code==200 else {}
                n.check(phase+' Views claimed other user '+actor+' '+dynamic,
                    code==200 and {i['Id'] for i in body['Items']}==expected and body['TotalRecordCount']==len(expected) and not n.has_reference(body,foreign),Status=code)
        code,raw,_=n.request('Users/'+subjects['a']['Id']+'/Views')
        n.check(phase+' anonymous Views denied',code in (401,403,404) and b'Private Native' not in raw,Status=code)

n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
