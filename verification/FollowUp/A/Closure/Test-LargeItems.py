"""Mixed native GetItems pages, independent IDs/counts, sorts and userdata filters."""
import importlib.util,pathlib,json,time,urllib.parse,datetime
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('playlist_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
n.NAME='emby-youtube-a-large-items-20261016';n.RELAY=n.NAME+'-http';n.PORT=18131;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/'

def follow(subjects):
    n.EVIDENCE['LargeItemsRunnerSHA256']=m.digest(pathlib.Path(__file__))
    public_root=next(f for f in n.call('Library/VirtualFolders/Query')['Items'] if f['Name']=='Public Inventory Fixture')
    seeds={}
    for actor,s in subjects.items():
        result=n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=s['Id'],RootKey=int(s['Library']['ItemId']),Count=512))
        n.check('Actual private native Movie seed '+actor,result['Registered'] and len(result['Items'])==512)
        seeds[actor]=result['Items']
    seeds['public']=n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=subjects['a']['Id'],RootKey=int(public_root['ItemId']),Count=128,Public=True))['Items']
    public_original=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])['Items'][0]
    played={x['Id'] for x in seeds['a'][:10]+seeds['public'][:5]}
    favorites={x['Id'] for x in seeds['a'][20:27]+seeds['public'][20:23]}
    a=subjects['a']
    for item in played:n.call(f"Users/{a['Id']}/PlayedItems/{item}",token=a['Token'],method='POST')
    for item in favorites:n.call(f"Users/{a['Id']}/FavoriteItems/{item}",token=a['Token'],method='POST')
    def quiet():
        deadline=time.monotonic()+20;last=None;since=time.monotonic()
        while True:
            status=n.call('PersonalChannelsFixture/PlaylistGateStatus')
            if 'Barrier' not in status:
                time.sleep(2);return # Frozen baseline predates this diagnostic.
            barrier=status['Barrier']
            if barrier['Writers'] or barrier['Waiting'] or barrier['Version']!=last:since=time.monotonic()
            last=barrier['Version']
            if time.monotonic()-since>=.75:return
            if time.monotonic()>deadline:raise RuntimeError('Native seed metadata did not settle')
            time.sleep(.05)
    def query(path,s,expected,sort,order,label):
        expected_ids={x['Id'] for x in expected};before=n.lists()
        full=n.call(path+'&Limit=2000&StartIndex=0',token=s['Token'])
        actual=full['Items'];ids=[x['Id'] for x in actual]
        names=[x['Name'] for x in actual]
        monotonic=names==sorted(names,reverse=order=='Descending') if sort=='SortName' else (
            [x['DateCreated'] for x in actual]==sorted([x['DateCreated'] for x in actual],reverse=order=='Descending'))
        n.check(label+' exact set/count and independent sort',set(ids)==expected_ids and len(ids)==len(expected_ids) and full['TotalRecordCount']==len(expected_ids) and monotonic,Total=full['TotalRecordCount'],Expected=len(expected_ids),Sort=sort,Order=order)
        sizes=(1,31,127)
        for size in sizes:
            # All pages for size127; boundaries and middle for the other sizes.
            starts=range(0,len(ids)+size,size) if size==127 else sorted({0,size,max(0,len(ids)//2),max(0,len(ids)-1),len(ids),len(ids)+5})
            joined=[]
            for start in starts:
                code,raw,_=n.request(path+f'&Limit={size}&StartIndex={start}',token=s['Token'])
                page=json.loads(raw) if code==200 else {}
                got=[x['Id'] for x in page.get('Items',[])]
                # Both frozen baseline and candidate return native total zero
                # beyond the last row. Nonempty pages retain the full count.
                expected_total=len(expected_ids) if start<len(ids) else 0
                diagnostic=n.call('PersonalChannelsFixture/PlaylistGateStatus') if code!=200 else None
                n.check(label+f' page {start}/{size}',code==200 and got==ids[start:start+size] and page['TotalRecordCount']==expected_total,Status=code,Total=page.get('TotalRecordCount'),ExpectedTotal=expected_total,Size=len(got),Diagnostic=diagnostic)
                if size==127:joined+=got
            if size==127:n.check(label+' all pages have no duplicates or missing rows',joined==ids and len(joined)==len(set(joined)))
        n.check(label+' native query and writer reached',n.lists()['Queries']>before['Queries'] and n.lists()['Writes']>before['Writes'])
    for phase in ('Active','Deleted','Restarted'):
        if phase=='Deleted':n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=a['Profile']['Revision']),token=a['Token'])
        if phase=='Restarted':
            n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates()
            n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        quiet()
        for actor,s in subjects.items():
            allowed=seeds['public']+[public_original]+(seeds[actor]+[dict(Id=s['Video'],Name=f'PrivateNativeVideo_{actor}_client')] if actor=='b' or phase=='Active' else [])
            for route in ('Items',f"Users/{s['Id']}/Items"):
                for sort,order in (('SortName','Ascending'),('SortName','Descending'),('DateCreated','Ascending'),('DateCreated','Descending')):
                    base=route+'?'+urllib.parse.urlencode(dict(UserId=s['Id'],Recursive='true',IncludeItemTypes='Movie',EnableTotalRecordCount='true',Fields='DateCreated',SortBy=sort+',SortName' if sort!='SortName' else sort,SortOrder=order))
                    query(base,s,allowed,sort,order,phase+' '+actor+' '+route+' '+sort+' '+order)
            for filt,matching in (('IsPlayed',played),('IsUnplayed',None),('IsFavorite',favorites)):
                selected=[x for x in allowed if ((x['Id'] in played) if filt=='IsPlayed' else (x['Id'] not in played) if filt=='IsUnplayed' else x['Id'] in favorites)] if actor=='a' else ([] if filt!='IsUnplayed' else allowed)
                base=f"Items?UserId={s['Id']}&Recursive=true&IncludeItemTypes=Movie&EnableTotalRecordCount=true&SortBy=SortName&SortOrder=Ascending&Filters={filt}"
                query(base,s,selected,'SortName','Ascending',phase+' '+actor+' '+filt)
            mixed=seeds['a'][:20]+seeds['b'][:20]+seeds['public'][:20]
            permitted={x['Id'] for x in allowed};mixed_expected=[x for x in mixed if x['Id'] in permitted]
            base=f"Items?UserId={subjects['b' if actor=='a' else 'a']['Id']}&Ids={','.join(x['Id'] for x in mixed)}&EnableTotalRecordCount=true&SortBy=SortName&SortOrder=Ascending"
            query(base,s,mixed_expected,'SortName','Ascending',phase+' '+actor+' mixed explicit IDs and forged UserId')
    n.EVIDENCE['Scope']='512 private Movies per owner and 128 public Movies; exact mixed IDs and totals before pages, SortName/DateCreated both orders, both GetItems aliases, played/unplayed/favorite filters, forged subject, profile deletion and restart. At-rest support; no load claim.'
    n.EVIDENCE['LargeItemsIsolationVerified']=True

n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
