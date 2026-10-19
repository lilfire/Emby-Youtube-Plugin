"""Distinct native Genre/Studio/Tag sources plus Suggestions and Counts."""
import importlib.util,pathlib,json,time,urllib.parse
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('core_discovery_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
original_call=n.call
def metadata(item,owner):
    admin=next(x['Id'] for x in original_call('Users') if x['Policy']['IsAdministrator'])
    body=original_call('Users/'+admin+'/Items/'+item+'?Fields=Genres,Studios,Tags')
    body.update(Genres=['NativeGenre_'+owner,'NativeSharedGenre'],GenreItems=None,Studios=[dict(Name='NativeStudio_'+owner),dict(Name='NativeSharedStudio')],Tags=['NativeTag_'+owner,'NativeSharedTag'],TagItems=None)
    original_call('Items/'+item,body)
def call(path,body=None,token=None,method=None):
    if path=='PersonalChannelsFixture/ProductionNativeBindings':
        library=next(x for x in original_call('Library/VirtualFolders/Query')['Items'] if x['ItemId']==str(body['RootKey']))
        owner=library['Name'][-1]
        item=original_call(f"Items?ParentId={body['RootKey']}&Recursive=true&IncludeItemTypes=Movie")['Items'][0]['Id']
        metadata(item,owner)
    return original_call(path,body,token,method)
n.call=call

def follow(subjects):
    n.EVIDENCE['CoreDiscoveryRunnerSHA256']=m.digest(pathlib.Path(__file__))
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])['Items'][0]['Id']
    metadata(public,'p');time.sleep(2)
    n.EVIDENCE['CoreDiscoveryResponses']=rows=[]
    for phase in ('Active','Deleted','Restarted'):
        if phase=='Deleted':n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=subjects['a']['Profile']['Revision']),token=subjects['a']['Token'])
        if phase=='Restarted':
            n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates();n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        for actor,s in subjects.items():
            other=subjects['b' if actor=='a' else 'a'];visible={'p'}|({actor} if actor=='b' or phase=='Active' else set())
            for claim in subjects.values():
                for route,kind in [('Genres','Genre'),('Studios','Studio'),('Tags','Tag')]:
                    expected={'Native'+kind+'_'+x for x in visible}|{'NativeShared'+kind}
                    path=route+'?'+urllib.parse.urlencode(dict(UserId=claim['Id'],Recursive='true',IncludeItemTypes='Movie',EnableTotalRecordCount='true',Limit=100))
                    body=n.call(path,token=s['Token']);items=body['Items']
                    rows.append(dict(Phase=phase,Actor=actor,Claim=claim['Owner'],Route=route,Result=body))
                    n.check(phase+' '+actor+' '+route+' distinct allowed names/count claim '+claim['Owner'],{x['Name'] for x in items}==expected and body['TotalRecordCount']==len(expected),Result=body,Expected=sorted(expected))
                    if route!='Tags':
                        for owner in ('a','b','p'):
                            name='Native'+kind+'_'+owner;code,raw,headers=n.request(route+'/'+name+'?UserId='+s['Id'],token=s['Token'])
                            allowed=owner in visible
                            n.check(phase+' '+actor+' direct '+name,code==200 and json.loads(raw).get('Name')==name if allowed else code==404 and raw==b'Item not found.' and not any(k.lower() in ('etag','last-modified','content-disposition','content-range','accept-ranges') for k in headers),Status=code)
                expected={public}|({s['Video']} if actor=='b' or phase=='Active' else set())
                body=n.call(f"Users/{claim['Id']}/Suggestions?IncludeItemTypes=Movie&Limit=100&EnableTotalRecordCount=true",token=s['Token'])
                n.check(phase+' '+actor+' Suggestions own/public exact source claim '+claim['Owner'],{x['Id'] for x in body['Items']}==expected and body['TotalRecordCount']==len(expected),Result=body)
                body=n.call('Items/Counts?UserId='+claim['Id'],token=s['Token'])
                n.check(phase+' '+actor+' native MovieCount matches allowed sources claim '+claim['Owner'],body['MovieCount']==len(expected),Result=body)
    n.EVIDENCE['Scope']='Distinct actual native Genre/Studio/Tag metadata written before private binding, direct Genre/Studio names, exact own/public list names/counts, Suggestions and MovieCount, forged UserId, profile deletion and restart. Production private metadata editing is not enabled.'
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
