"""Actual source-restricted facets and both virtual-folder aliases."""
import importlib.util,pathlib,json,time,urllib.parse
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('facet_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n

def follow(subjects):
    n.EVIDENCE['FacetRunnerSHA256']=m.digest(pathlib.Path(__file__))
    public_root=next(f for f in n.call('Library/VirtualFolders/Query')['Items'] if f['Name']=='Public Inventory Fixture')
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])['Items'][0]['Id']
    n.EVIDENCE['FacetResponses']=rows=[]
    def history():return {actor:n.call(f"PersonalChannelsFixture/AHomeState?UserId={s['Id']}&ItemId={s['Video']}")['Searched'] for actor,s in subjects.items()}
    for actor,s in subjects.items():
        other=subjects['b' if actor=='a' else 'a']
        n.call(f"Users/{s['Id']}/SearchedItems/",dict(Ids=[s['Video']],WasSearched=True),token=s['Token'])
        n.check(actor+' actual searched native state positive',any(v is not None for v in history()[actor].values()))
        for claim,ids in [(s,[other['Video']]),(other,[s['Video']]),(s,[s['Video'],other['Video']])]:
            before=history();code,raw,headers=n.request(f"Users/{claim['Id']}/SearchedItems/",dict(Ids=ids,WasSearched=False),token=s['Token'])
            n.check(actor+' foreign/mixed/forged searched state denied without mutation',code==404 and raw==b'Item not found.' and history()==before and not any(k.lower() in ('etag','last-modified','content-disposition','content-range','accept-ranges') for k in headers),Status=code)
    for phase in ('Active','Deleted','Restarted'):
        if phase=='Deleted':n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=subjects['a']['Profile']['Revision']),token=subjects['a']['Token'])
        if phase=='Restarted':
            n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates();n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        for actor,s in subjects.items():
            other=subjects['b' if actor=='a' else 'a'];active=actor=='b' or phase=='Active'
            allowed=[public]+([s['Video']] if active else [])
            for target in (s,other):
                for route in (f"Users/{s['Id']}/Items/{target['Video']}",f"LiveTv/Programs/{target['Video']}?UserId={s['Id']}"):
                    code,raw,headers=n.request(route,token=s['Token'])
                    positive=target['Id']==s['Id'] and active
                    if positive:
                        body=json.loads(raw) if code==200 else {}
                        n.check(phase+' '+actor+' direct alias '+route.split('/')[0],code==200 and body.get('Id')==s['Video'] and body.get('Name')=='PrivateNativeVideo_'+actor+'_client',Status=code)
                    else:
                        n.check(phase+' '+actor+' denied direct alias '+route.split('/')[0],code==404 and raw==b'Item not found.' and not any(k.lower() in ('etag','last-modified','content-disposition','content-range','accept-ranges') for k in headers),Status=code)
            for route in ('Containers','ItemTypes','Items/Prefixes'):
                def query(ids,claim):
                    body=n.call(route+'?'+urllib.parse.urlencode(dict(UserId=claim['Id'],Ids=','.join(ids),Recursive='true',Limit=100,EnableTotalRecordCount='true')),token=s['Token'])
                    rows.append(dict(Phase=phase,Actor=actor,Route=route,Ids=ids,Claim=claim['Owner'],Result=body))
                    return body
                baseline=query(allowed,s)
                values=baseline.get('Items',[]) if isinstance(baseline,dict) else baseline
                n.check(phase+' '+actor+' '+route+' meaningful allowed source positive',bool(values),Result=baseline)
                for claim in subjects.values():
                    n.check(phase+' '+actor+' '+route+' mixed foreign source equals allowed sources claimed '+claim['Owner'],query([public,s['Video'],other['Video']],claim)==baseline)
                    body=query([other['Video']],claim)
                    values=body.get('Items',[]) if isinstance(body,dict) else body
                    n.check(phase+' '+actor+' '+route+' foreign only has no values or count',not values and (not isinstance(body,dict) or body.get('TotalRecordCount')==0),Result=body)
            expected={public_root['Name']}|({s['Library']['Name']} if active else set())
            for route in ('Library/VirtualFolders','Library/VirtualFolders/Query'):
                for claim in subjects.values():
                    body=n.call(route+'?UserId='+claim['Id']+'&Limit=100&StartIndex=0',token=s['Token'])
                    items=body.get('Items',[]) if isinstance(body,dict) else body
                    rows.append(dict(Phase=phase,Actor=actor,Route=route,Claim=claim['Owner'],Result=body))
                    n.check(phase+' '+actor+' '+route+' exact ordinary sources claimed '+claim['Owner'],{x['Name'] for x in items}==expected,Names=[x['Name'] for x in items])
                    if isinstance(body,dict):n.check(phase+' '+actor+' virtual folder native total',body['TotalRecordCount']==len(expected),Total=body['TotalRecordCount'])
    n.EVIDENCE['Scope']='Native Containers, ItemTypes, Prefixes: actual allowed source positive, mixed sources equal allowed-only baseline, foreign-only values/count empty, forged UserId, deletion and restart. Both virtual-folder aliases have exact ordinary own/public source positives and totals. Administrator management inventory remains a documented separate native permission boundary.'
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
