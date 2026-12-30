"""Actual stored home definitions and history mutations use the authenticated subject."""
import importlib.util,pathlib,json,time
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('home_settings',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
def follow(subjects):
    n.EVIDENCE['HomeSettingsRunnerSHA256']=m.digest(pathlib.Path(__file__))
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])['Items'][0]['Id']
    root=next(f for f in n.call('Library/VirtualFolders/Query')['Items'] if f['Name']=='Public Inventory Fixture')
    def state(s):return n.call(f"PersonalChannelsFixture/AHomeState?UserId={s['Id']}&ItemId={s['Video']}")
    def stored():return {actor:state(s) for actor,s in subjects.items()}
    sections={}
    for actor,s in subjects.items():
        for kind,parent in [('own',s['Library']['ItemId']),('public',root['ItemId'])]:
            name='A-closure-home-'+actor+'-'+kind
            n.call(f"Users/{s['Id']}/HomeSections",dict(Name=name,SectionType='latestmedia',ParentId=parent,Query=dict(IsPlayed=False)),token=s['Token'])
            raw=state(s);matches=[x for x in raw['Sections'] if x['Name']==name]
            n.check(actor+' actual stored '+kind+' home definition',len(matches)==1 and matches[0]['ParentId']==parent,Stored=matches)
            sections[actor,kind]=matches[0]
        n.call(f"Users/{s['Id']}/SearchedItems/",dict(Ids=[s['Video']],WasSearched=True),token=s['Token'])
        n.check(actor+' actual searched userdata positive',bool(state(s)['Searched']) and any(x is not None for x in state(s)['Searched'].values()),State=state(s)['Searched'])
    a=subjects['a'];b=subjects['b'];before=stored()
    denied=[
        (f"Users/{b['Id']}/HomeSections",dict(Id=sections['b','own']['Id'],Name='A-closure-forged-home',SectionType='latestmedia',ParentId=b['Library']['ItemId']),'POST'),
        (f"Users/{b['Id']}/HomeSections/Delete",dict(Ids=[sections['b','own']['Id']]),'POST'),
        (f"Users/{b['Id']}/HomeSections/Move",dict(Ids=[sections['b','own']['Id']],NewIndex=0),'POST'),
        (f"Users/{b['Id']}/RecentlySearched",None,'DELETE'),
        (f"Users/{b['Id']}/RecentlySearched/Delete",None,'POST'),
        (f"Users/{a['Id']}/HomeSections",dict(Name='A-closure-foreign-parent',SectionType='latestmedia',ParentId=b['Library']['ItemId']),'POST')
    ]
    for path,body,verb in denied:
        start=n.call('PersonalChannelsFixture/ProductionServiceGate')['Denied']
        code,raw,headers=n.request(path,body,token=a['Token'],method=verb)
        end=n.call('PersonalChannelsFixture/ProductionServiceGate')['Denied']
        n.check('Forged home/history source denied '+verb+' '+path.split('/')[-1],code==404 and raw==b'Item not found.' and end-start==1 and not any(k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges') for k in headers),Status=code,GuardDenied=end-start)
        n.check('Both actual native home/history states unchanged',stored()==before)
    for suffix,verb in [('', 'DELETE'),('/Delete','POST')]:
        n.call(f"Users/{a['Id']}/SearchedItems/",dict(Ids=[a['Video']],WasSearched=True),token=a['Token'])
        searched=state(a)['Searched'];other=state(b)
        n.call(f"Users/{a['Id']}/RecentlySearched"+suffix,token=a['Token'],method=verb)
        n.check('Actual own history clear '+verb,state(a)['Searched']!=searched and state(b)==other,Before=searched,After=state(a)['Searched'])
    for phase in ('Active','Deleted','Restarted'):
        if phase=='Deleted':n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=a['Profile']['Revision']),token=a['Token'])
        if phase=='Restarted':
            n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates();n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        for actor,s in subjects.items():
            expected={root['ItemId']}|({s['Library']['ItemId']} if actor=='b' or phase=='Active' else set())
            for claimed in subjects.values():
                body=n.call(f"Users/{claimed['Id']}/HomeSections",token=s['Token'])
                parents={x.get('ParentId') for x in body if x.get('ParentId')}
                n.check(phase+' '+actor+' stored native definitions filtered claimed '+claimed['Owner'],parents==expected,Parents=sorted(parents))
            for kind,identifier in [('own',s['Video']),('public',public)]:
                code,raw,headers=n.request(f"Users/{s['Id']}/Sections/{sections[actor,kind]['Id']}/Items?Limit=100",token=s['Token'])
                allowed=kind=='public' or actor=='b' or phase=='Active';body=json.loads(raw) if code==200 else {}
                if allowed:n.check(phase+' '+actor+' actual '+kind+' section content positive',code==200 and any(x['Id']==identifier for x in body.get('Items',[])),Status=code,Result=body)
                else:n.check(phase+' '+actor+' revoked stored section has no private content',code==404 and raw==b'Items not found.' or code==200 and not body.get('Items') and body.get('TotalRecordCount')==0,Status=code)
    n.EVIDENCE['HomeSettingsSubjectsVerified']=True
    n.EVIDENCE['Scope']='Real stored native home definitions, private/public section content, actual searched userdata, forged subjects for save/delete/move and both clear-history aliases, foreign parent rejection, profile deletion and restart.'
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
