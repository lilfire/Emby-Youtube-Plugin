"""Positive/negative native folder discovery, source counts and revocation."""
import importlib.util,pathlib,json,time
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('folder_discovery',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
def follow(subjects):
    n.EVIDENCE['FolderRunnerSHA256']=m.digest(pathlib.Path(__file__))
    public=next(f for f in n.call('Library/VirtualFolders/Query')['Items'] if f['Name']=='Public Inventory Fixture')
    for phase in ('Active','Deleted','Restarted'):
        if phase=='Deleted':n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=subjects['a']['Profile']['Revision']),token=subjects['a']['Token'])
        if phase=='Restarted':
            n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates();n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        for actor,s in subjects.items():
            other=subjects['b' if actor=='a' else 'a']
            expected={public['Name']}|({s['Library']['Name']} if actor=='b' or phase=='Active' else set())
            forbidden={other['Library']['Name'],other['Library']['ItemId'],other['Library']['Guid'],other['Video']}
            if actor=='a' and phase!='Active':forbidden|={s['Library']['Name'],s['Library']['ItemId'],s['Library']['Guid'],s['Video']}
            for claim in subjects.values():
                for route in ('Library/MediaFolders','Library/SelectableMediaFolders'):
                    body=n.call(route+'?UserId='+claim['Id'],token=s['Token'])
                    items=body['Items'] if isinstance(body,dict) else body
                    n.check(phase+' '+actor+' '+route+' exact sources claimed '+claim['Owner'],{i['Name'] for i in items}==expected and not n.has_reference(body,forbidden),Names=[i['Name'] for i in items])
                    if isinstance(body,dict):n.check(phase+' '+actor+' media folder count',body['TotalRecordCount']==len(expected),Total=body['TotalRecordCount'])
                body=n.call(f"Users/{claim['Id']}/HomeSections",token=s['Token'])
                parents={x['ParentItem']['Name'] for x in body if x.get('ParentItem')}
                n.check(phase+' '+actor+' home section parent positives claimed '+claim['Owner'],parents==expected and not n.has_reference(body,forbidden),Parents=sorted(parents))
                body=n.call(f"Users/{claim['Id']}/Items/Root",token=s['Token'])
                n.check(phase+' '+actor+' root count is visible sources claimed '+claim['Owner'],body.get('ChildCount')==len(expected) and not n.has_reference(body,forbidden),ChildCount=body.get('ChildCount'))
            for target in subjects.values():
                code,raw,headers=n.request(f"Items/{target['Video']}/Ancestors?UserId={other['Id']}",token=s['Token'])
                allowed=target['Id']==s['Id'] and (actor=='b' or phase=='Active')
                body=json.loads(raw) if code==200 else []
                n.check(phase+' '+actor+' ancestor source '+target['Owner'],code==200 and any(i['Name']==s['Library']['Name'] for i in body) and not n.has_reference(body,forbidden) if allowed else code==404 and raw==b'Items not found.' and not any(k.lower() in ('etag','last-modified','content-disposition','content-range','accept-ranges') for k in headers),Status=code)
                if allowed:
                    root=next(i for i in body if i['Type']=='UserRootFolder')
                    n.check(phase+' '+actor+' ancestor root count filtered',root.get('ChildCount')==len(expected),ChildCount=root.get('ChildCount'))
    n.EVIDENCE['FolderDiscoveryVerified']=True
    n.EVIDENCE['Scope']='Actual HomeSections, MediaFolders, SelectableMediaFolders, Root and Ancestors; exact own/public sources and totals, forged UserId, foreign/revoked references, profile deletion and restart. No empty-only positive controls.'
n.PUBLISH_PRIVATE=True
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
