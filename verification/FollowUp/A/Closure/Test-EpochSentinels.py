"""Untracked native object mutations remain rejected at the final HTTP writer."""
import importlib.util,pathlib,json,time,concurrent.futures
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('playlist_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
def follow(subjects):
    n.EVIDENCE['SentinelRunnerSHA256']=m.digest(pathlib.Path(__file__))
    n.EVIDENCE['MutationFixtureSHA256']=m.digest(HERE/'MutationAudit.cs')
    a=subjects['a'];b=subjects['b']
    def positive(label):
        body=n.call(f"Items?UserId={a['Id']}&Recursive=true&Limit=12",token=a['Token'])
        n.check(label,any(i['Id']==a['Video'] for i in body['Items']) and any(i['Name']=='PublicInventoryVideo' for i in body['Items']) and not n.has_reference(body,{b['Video'],b['Library']['Guid'],str(b['Library']['ItemId'])}))
    positive('Before direct native memory mutations')
    for field in ('Id','InternalId','ParentId','Path','Name'):
        n.call('PersonalChannelsFixture/NativeListWriteGate',dict(OwnerUserId=a['Id']))
        with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
            future=pool.submit(n.request,f"Items?UserId={a['Id']}&Recursive=true&Limit=12",None,a['Token'])
            deadline=time.monotonic()+15
            while not n.call('PersonalChannelsFixture/NativeListWriteGate')['Reached']:
                if time.monotonic()>deadline:raise RuntimeError('Actual writer not reached')
                time.sleep(.05)
            barrier=n.call('PersonalChannelsFixture/PlaylistGateStatus')['Barrier'];before=n.lists()
            changed=False
            try:
                proof=n.call('PersonalChannelsFixture/MutationAudit',dict(ItemId=int(b['Video']),MemoryField=field));changed=True
                after=n.call('PersonalChannelsFixture/PlaylistGateStatus')['Barrier']
                n.check('Direct cached object mutation bypasses write version '+field,proof['Changed'] and after['Version']==barrier['Version'] and after['Writers']==0)
                n.call('PersonalChannelsFixture/NativeListWriteGate',dict(Release=True))
                code,raw,headers=future.result()
                entity=[k for k in headers if k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges')]
                n.check('Final full topology sentinel rejects '+field,code==404 and raw==b'Items not found.' and not entity and n.lists()['WritesDenied']==before['WritesDenied']+1,Status=code,EntityHeaders=entity)
            finally:
                n.call('PersonalChannelsFixture/NativeListWriteGate',dict(Release=True))
                if changed:n.call('PersonalChannelsFixture/MutationAudit',dict(RestoreMemory=True))
        positive('After restoring '+field)
    n.EVIDENCE['FinalSentinelIsolationVerified']=True
    n.EVIDENCE['Scope']='Actual cached native B source object changed after A result creation, before production final writer; no SQL or barrier version mutation. Five identity/source fields, writer denial, restored owner/public positives. Synthetic media.'
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
