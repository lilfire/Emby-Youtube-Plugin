"""Discover current runtime aliases and observe remaining native A read routes."""
import importlib.util,pathlib,json,time,csv,urllib.parse
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('remaining_routes',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
def follow(subjects):
    n.EVIDENCE['SurfaceRunnerSHA256']=m.digest(pathlib.Path(__file__))
    audit=n.call('PersonalChannelsFixture/ApiAudit')
    (n.BIN/'runtime-audit.json').write_text(json.dumps(audit,indent=2),encoding='utf-8')
    n.EVIDENCE['RuntimeAuditSHA256']=m.digest(n.BIN/'runtime-audit.json')
    public=next(f for f in n.call('Library/VirtualFolders/Query')['Items'] if f['Name']=='Public Inventory Fixture')
    for owner,root in [('a',subjects['a']['Library']),('b',subjects['b']['Library']),('p',public)]:
        s=subjects['b' if owner=='b' else 'a']
        n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=s['Id'],RootKey=int(root['ItemId']),Count=4,Public=owner=='p'))
        n.call('PersonalChannelsFixture/DiscoverySeed',dict(RootKey=int(root['ItemId']),Owner=owner))
    for s in subjects.values():
        n.call(f"Users/{s['Id']}/Items/{s['Video']}/UserData",dict(Played=False,PlayCount=1,PlaybackPositionTicks=100000000),token=s['Token'])
    time.sleep(1)
    rows=[];n.EVIDENCE['SurfaceObservations']=rows
    source=HERE.parents[0]/'ROUTES.csv'
    for route in csv.DictReader(source.open(encoding='utf-8-sig')):
        if route['Status'].startswith('ikke relevant') or route['Verbs']!='GET':continue
        if any(x in route['Route'] for x in ('m3u8','Subtitles','RemoteSearch','Download','/File')):continue
        for actor,s in subjects.items():
            other=subjects['b' if actor=='a' else 'a']
            for target_owner,target in ((actor,s),(other['Owner'],other)):
                path=route['Route'].lstrip('/').replace('{UserId}',target['Id']).replace('{ItemId}',target['Video']).replace('{Id}',target['Video']).replace('{Name}','DiscoveryPerson_'+target_owner).replace('{SectionId}','resume')
                if '{' in path:continue
                path+='?'+urllib.parse.urlencode(dict(UserId=target['Id'],Recursive='true',Limit=100,Ids=target['Video']))
                code,raw,headers=n.request(path,token=s['Token'])
                try:body=json.loads(raw)
                except Exception:body={}
                markers={other['Video'],other['Library']['ItemId'],other['Library']['Guid'],'PrivateNativeVideo_'+other['Owner']+'_client','DiscoveryPerson_'+other['Owner'],'NextFive_'+other['Owner']+'_00000'}
                foreign=n.has_reference(body,markers)
                row=dict(Route=route['Route'],DTO=route['DTO'],Actor=actor,Target=target_owner,Status=code,ForeignContent=foreign,Bytes=len(raw),Result=body if foreign else None)
                rows.append(row)
    n.EVIDENCE['ObservedForeignRows']=[r for r in rows if r['ForeignContent']]
    n.EVIDENCE['Scope']='Diagnostic surface observations, not passing support claims. Runtime route attributes/handler references captured; actual ordinary-owner and foreign-subject requests. Synthetic native movies and metadata.'
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
