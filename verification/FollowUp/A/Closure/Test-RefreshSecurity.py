"""Native refresh authorization at request and actual queue boundaries."""
import importlib.util,pathlib,json,time
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('mutation_setup',HERE/'Test-MutationEffects.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n

def follow(subjects):
    m.follow(subjects)
    n.EVIDENCE['RefreshRunnerSHA256']=m.m.digest(pathlib.Path(__file__))
    rows=n.EVIDENCE['MutationEffects']
    n.check('Actual owner refresh reached provider queue',any(r['Label']=='private-a refresh owner-a' and r['Status']==204 and r['QueueDelta']==1 for r in rows))
    n.check('Actual foreign private refresh never reached provider queue',any(r['Label']=='private-a refresh foreign-b' and r['Status']==404 and r['QueueDelta']==0 and r['ErrorBody']=='Item not found.' for r in rows))
    n.check('Actual anonymous refresh never reached provider queue',all(r['QueueDelta']==0 and r['Status'] in (401,403,404) for r in rows if r['Label'].endswith('refresh anonymous')))
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])['Items'][0]['Id']
    for s in subjects.values():n.call('PersonalChannelsFixture/MutationAudit',dict(ItemId=s['Video']))
    def state(s):return n.call(f"PersonalChannelsFixture/MutationAudit?ItemId={s['Video']}&UserId={s['Id']}")
    def refresh(label,item,s,allowed):
        before={a:state(x)['QueueCompleted'] for a,x in subjects.items()}
        code,raw,headers=n.request(f'Items/{item}/Refresh?Recursive=false&MetadataRefreshMode=FullRefresh&ImageRefreshMode=ValidationOnly',token=s['Token'],method='POST')
        after={a:state(x)['QueueCompleted'] for a,x in subjects.items()}
        entity=[k for k in headers if k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges')]
        n.check(label,code==204 if allowed else code==404 and raw==b'Item not found.' and before==after and not entity,Status=code,Before=before,After=after,EntityHeaders=entity)
        time.sleep(.5)
    a=subjects['a'];b=subjects['b']
    n.call('PersonalChannelsFixture/MutationAudit',dict(SwapFrom=int(a['Video']),SwapTo=int(b['Video'])))
    try:
        refresh('Native expanded source swap rejected at actual queue helper',a['Video'],a,False)
        n.check('Source substitution actually ran after API authorization',state(a)['Swapped']==1)
    finally:n.call('PersonalChannelsFixture/MutationAudit',dict(ClearSwap=True))
    for fault,restore in (('Lose','Restore'),('Compete','ClearCompetitor')):
        injected=n.call('PersonalChannelsFixture/MutationAudit',dict(Patch=fault))
        try:
            n.check('Refresh hook rejects '+fault,not injected['Installed'])
            refresh('Owner fails closed with '+fault,a['Video'],a,False)
            refresh('Public fails closed with '+fault,public,a,False)
        finally:
            restored=n.call('PersonalChannelsFixture/MutationAudit',dict(Patch=restore))
            n.check('Refresh hook restored after '+fault,restored['Installed'])
        refresh('Owner positive after '+fault,a['Video'],a,True)
    refresh('B independent own refresh positive',b['Video'],b,True)
    for actor,s in subjects.items():
        refresh('Private recursive folder explicitly unsupported '+actor,s['Library']['ItemId'],s,False)
    n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=a['Profile']['Revision']),token=a['Token'])
    for phase in ('Deleted','Restarted'):
        if phase=='Restarted':
            n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates()
            n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
            for s in subjects.values():n.call('PersonalChannelsFixture/MutationAudit',dict(ItemId=s['Video']))
        refresh(phase+' A revoked refresh',a['Video'],a,False)
        refresh(phase+' B foreign A refresh',a['Video'],b,False)
        refresh(phase+' B own positive',b['Video'],b,True)
        refresh(phase+' public positive',public,b,True)
    n.EVIDENCE['RefreshLeafIsolationVerified']=True
    n.EVIDENCE['RefreshRecursivePrivateFoldersSupported']=False
    n.EVIDENCE['Scope']='Native leaf refresh, actual provider queue observations, API source swap, missing/competing queue patch, private folder denial, profile deletion and restart; synthetic media.'

n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
