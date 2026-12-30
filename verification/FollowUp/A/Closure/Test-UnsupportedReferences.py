"""Every current alias of explicitly unsupported personal reference operations."""
import importlib.util,pathlib,json,re,time,hashlib
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('unsupported_reference_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
def follow(subjects):
    source=(n.REPO/'src/Emby/AccessControl/PersonalYouTubeUnsupportedReferences.cs').read_text(encoding='utf-8-sig')
    declared=set(re.findall(r'"([^"]+)"',source.split('UnsupportedReferenceDtos={',1)[1].split('};',1)[0]))
    audit=n.call('PersonalChannelsFixture/ApiAudit')
    routes=[r for r in audit['Routes'] if r['Request'] in declared]
    n.check('All unsupported DTO contracts have actual current native routes',{r['Request'] for r in routes}==declared,DTOs=len(declared),Aliases=len(routes))
    for s in subjects.values():
        policy=n.call('Users/'+s['Id'])['Policy'];policy['IsAdministrator']=True
        n.call('Users/'+s['Id']+'/Policy',policy)
        n.check('Real native administrator role for '+s['Owner'],n.call('Users/'+s['Id'])['Policy']['IsAdministrator'])
    def metadata():return {s['Owner']:n.call('PersonalChannelsFixture/AReferenceMetadata?ItemId='+s['Video']) for s in subjects.values()}
    before=metadata();n.EVIDENCE['UnsupportedReferenceAttempts']=rows=[]
    for route in routes:
        for verb in route['Verbs'].split(','):
            verb=verb.strip()
            for actor,s in subjects.items():
                for target in subjects.values():
                    path=route['Path'].lstrip('/').replace('{Id}',target['Video']).replace('{ItemId}',target['Video']).replace('{UserId}',s['Id']).replace('{Type}','Primary').replace('{Index}','0')
                    assert '{' not in path,path
                    item_id=int(target['Video']) if 'ItemId:System.Int64' in route['Identity'] else target['Video']
                    body=dict(Id=target['Video'],ItemId=item_id,Ids=target['Video'],ItemIds=[target['Video']],UserId=s['Id'],Name='A-closure-denied-update',Tags=[dict(Name='A-closure-denied-tag')],EntryIds=[],Url='http://127.0.0.1/unsupported-fixture-image',ItemAccess='Public')
                    if '{Id}' not in route['Path'] and '{ItemId}' not in route['Path'] and verb=='GET':path+='?ItemId='+target['Video']
                    start=n.call('PersonalChannelsFixture/ProductionServiceGate')['Denied']
                    code,raw,headers=n.request(path,None if verb in ('GET','HEAD') else body,token=s['Token'],method=verb)
                    end=n.call('PersonalChannelsFixture/ProductionServiceGate')['Denied']
                    entity=[k for k in headers if k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges')]
                    rows.append(dict(Route=route['Path'],Verb=verb,DTO=route['Request'],Actor=actor,Target=target['Owner'],Status=code,GuardDenied=end-start))
                    n.check(actor+' '+target['Owner']+' unsupported '+verb+' '+route['Path'],code==404 and raw==b'Item not found.' and not entity and end-start==1,Status=code,GuardDenied=end-start,EntityHeaders=entity)
                    n.check('No native metadata mutation after unsupported '+route['Request'],metadata()==before)
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])['Items'][0]['Id']
    for s in subjects.values():
        body=n.call(f"Users/{s['Id']}/Items/{public}",token=s['Token'])
        n.check('Ordinary public direct item remains positive '+s['Owner'],body['Id']==public and body['Name']=='PublicInventoryVideo')
        expected=n.docker('exec',n.NAME,'sha256sum',n.MEDIA+'/public/PublicInventoryVideo.mp4').split()[0]
        code,raw,_=n.request(f"Items/{public}/File",token=s['Token'])
        n.check('Ordinary public original-file exact bytes '+s['Owner'],code==200 and hashlib.sha256(raw).hexdigest()==expected,Status=code,Bytes=len(raw))
        original=n.call('PersonalChannelsFixture/AReferenceMetadata?ItemId='+public)
        n.call(f"Items/{public}/Tags/Add",dict(Tags=[dict(Name='A-closure-public-positive')]),token=s['Token'])
        changed=n.call('PersonalChannelsFixture/AReferenceMetadata?ItemId='+public)
        n.check('Ordinary public native tag mutation actually stored '+s['Owner'],'A-closure-public-positive' in changed['Tags'])
        n.call(f"Items/{public}/Tags/Delete",dict(Tags=[dict(Name='A-closure-public-positive')]),token=s['Token'])
        restored=n.call('PersonalChannelsFixture/AReferenceMetadata?ItemId='+public)
        n.check('Ordinary public native tag mutation restored '+s['Owner'],restored==original)
    n.EVIDENCE['UnsupportedPersonalReferencesVerified']=True
    n.EVIDENCE['RunnerSHA256']=m.digest(pathlib.Path(__file__))
    n.EVIDENCE['Scope']='All current runtime aliases/verbs of 32 explicit unsupported private reference DTOs, actual owner and foreign administrators. Every denial increments the production dispatch guard, has generic body/no entity headers, and preserves actual native source metadata. Ordinary public direct item, exact original-file bytes and stored/restored tag mutation positive controls. No private edit/delete/sharing/ancillary feature support is claimed.'
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
