"""Isolated native follow-up for the next five TODO entries; no production access."""
import threading, argparse, importlib.util, pathlib, json, time, concurrent.futures, statistics, subprocess, tarfile, hashlib
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('native',HERE.parent/'PrivateInventory/LinuxBarrier/Test-NativeServer.py')
n=importlib.util.module_from_spec(spec)
# Setup adapter: this matrix needs actual native Movie collections for Similar.
# The common fixture otherwise creates homevideo roots and only queries Videos.
setup=pathlib.Path(spec.origin).read_text(encoding='utf-8-sig').replace('CollectionType="homevideos"','CollectionType="movies"').replace('IncludeItemTypes=Video','IncludeItemTypes=Movie')
exec(compile(setup,spec.origin,'exec'),n.__dict__)
n.EVIDENCE['FixtureSetupAdaptation']='Common isolated setup uses movies roots and Movie queries instead of homevideos/Video; production code and native HTTP are real.'

n.NAME='emby-youtube-next-five';n.RELAY=n.NAME+'-http';n.PORT=18119;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/native';n.OUTPUT=HERE/'NATIVE-EVIDENCE.json'
LOAD_SECONDS=0
original_docker=n.docker
def diagnostic_docker(*args):
    if args==('logs',n.NAME):
        try:(n.BIN/'plugin.log').write_text(original_docker('exec',n.NAME,'cat','/config/data/youtube-plugin.log'),encoding='utf-8')
        except Exception:pass
    return original_docker(*args)
n.docker=diagnostic_docker
original_capture=n.capture_slow_request
capture_gate=threading.Lock()
def capture_once(path,token):
    if not capture_gate.acquire(blocking=False):return
    row=dict(Route=path.split('?')[0]);n.EVIDENCE.setdefault('SlowRequests',[]).append(row)
    try:
        assemblies=list((n.BIN.parent/'diagnostic-tools').glob('**/dotnet-stack.dll'))
        assert assemblies
        pid=n.docker('exec',n.NAME,'/bin/sh','-c','pidof EmbyServer').split()[0]
        command=['docker','run','--rm','--name',n.NAME+'-stacks','--label','purpose='+n.NAME,'--network','none','--pid','container:'+n.NAME,'--env',f'TMPDIR=/proc/{pid}/root/tmp','--mount',f'type=bind,source={assemblies[0].parent},target=/tools,readonly','mcr.microsoft.com/dotnet/runtime:8.0','dotnet','/tools/dotnet-stack.dll','report','--process-id',pid]
        result=subprocess.run(command,text=True,encoding='utf-8',errors='replace',capture_output=True,timeout=20)
        (n.BIN/'slow-request-stacks.txt').write_text(result.stdout+result.stderr,encoding='utf-8')
        row['StackExitCode']=result.returncode
        row['RelevantStacks']=[block for block in result.stdout.split('\n\n') if 'YouTubePlugin' in block or 'NextFiveSeed' in block]
    except Exception as error:row['DiagnosticErrorType']=type(error).__name__
    finally:capture_gate.release()
n.capture_slow_request=capture_once
original_request=n.request
def diagnostic_request(path,body=None,token=None,method=None):
    watchdog=None
    if n.DIAGNOSE and body is not None and path=='PersonalChannelsFixture/NextFiveSeed':
        watchdog=threading.Timer(4,capture_once,args=(path,token));watchdog.start()
    try:return original_request(path,body,token,method)
    finally:
        if watchdog:watchdog.cancel()
n.request=diagnostic_request

def follow(subjects):
    seeds={}
    for actor,s in subjects.items():
        status,raw,_=n.request('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=s['Id'],RootKey=int(s['Library']['ItemId']),Count=4),n.ADMIN)
        if status!=200: print('Seed response:',status,raw.decode()[:1500],flush=True);raise RuntimeError('Seed failed')
        seeds[actor]=json.loads(raw)['Items']
    public_root=next(x for x in n.call('Library/VirtualFolders/Query')['Items'] if x['Name']=='Public Inventory Fixture')
    public_seeds=n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=subjects['a']['Id'],RootKey=int(public_root['ItemId']),Public=True,Count=4))['Items']
    # Setup readiness only: native metadata index creation can invalidate a cold inventory.
    for actor,s in subjects.items():
        deadline=time.monotonic()+20
        while True:
            status,raw,_=n.request(f"Items?UserId={s['Id']}&Recursive=true&IncludeItemTypes=Movie&Limit=12",token=s['Token'])
            if status==200:
                print('Seeded native movies',actor,json.loads(raw).get('TotalRecordCount'),flush=True);break
            if time.monotonic()>deadline:raise RuntimeError('Seed readiness HTTP '+str(status))
            time.sleep(.2)
    def similar(phase):
        for actor,s in subjects.items():
            other='b' if actor=='a' else 'a'
            for route in ('Items','Movies','Shows','Trailers','Albums','Artists','Games'):
                for seed_owner in (actor,other):
                    for claim in (actor,other):
                        before=n.lists();status,raw,headers=n.request(f"{route}/{seeds[seed_owner][0]['Id']}/Similar?UserId={subjects[claim]['Id']}&Limit=2",token=s['Token']);after=n.lists()
                        body=json.loads(raw) if status==200 else {};items=body.get('Items',[])
                        safe=all(x['Name'].startswith('NextFive_'+actor+'_') or x['Name'].startswith('NextFive_p_') or x['Name']=='PublicInventoryVideo' for x in items)
                        expected=(seed_owner==actor and not(phase=='Deleted' and actor=='a'))
                        good=status==200 and len(items)==2 and body['TotalRecordCount']==2 and safe if expected else status==404 and b'NextFive_' not in raw and not any(h.lower() in ('etag','last-modified','content-range') for h in headers)
                        if not good: print('Similar diagnostic',status,raw.decode()[:1000],flush=True)
                        n.check(f'{phase} {actor} {route} seed {seed_owner} claim {claim}',good,Status=status,Count=len(items),ServiceDelta=after['Requests']-before['Requests'],QueryDelta=after['Queries']-before['Queries'],WriteDelta=after['Writes']-before['Writes'])
        for actor,s in subjects.items():
            if phase=='Deleted' and actor=='a':continue
            for start,limit,count in ((0,0,1),(0,1,1),(1,1,1),(1000,2,0)):
                body=n.call(f"Items/{seeds[actor][0]['Id']}/Similar?UserId={s['Id']}&Limit={limit}&StartIndex={start}",token=s['Token'])
                n.check(f'{phase} {actor} Similar page {start}/{limit}',len(body['Items'])==count and body['TotalRecordCount']==count,Total=body['TotalRecordCount'])
    similar('Active')
    public=public_seeds[0]['Id']
    for actor,s in subjects.items():
        body=n.call(f"Items/{public}/Similar?UserId={s['Id']}&Limit=12",token=s['Token'])
        other='b' if actor=='a' else 'a'
        n.check(f'{actor} public Similar seed with positive authorized content',len(body['Items'])>0 and all(not x['Name'].startswith('NextFive_'+other+'_') and x['Name']!='PrivateNativeVideo_'+other+'_client' for x in body['Items']),Count=len(body['Items']))
    status,raw,_=n.request(f"Items/{seeds['a'][0]['Id']}/Similar?Limit=2")
    n.check('Anonymous Similar rejects private seed',status in (401,403,404) and b'NextFive_' not in raw,Status=status)

    n.call('PersonalChannelsFixture/NextFiveSeedSwap',dict(SourceKey=int(seeds['a'][0]['Id']),ForeignKey=int(seeds['b'][0]['Id'])))
    try:
        status,raw,_=n.request(f"Items/{seeds['a'][0]['Id']}/Similar?Limit=2",token=subjects['a']['Token'])
        n.check('Actual query rejects a seed substituted after service authorization',status==404 and b'NextFive_' not in raw,Status=status)
    finally:n.call('PersonalChannelsFixture/NextFiveSeedSwap',dict(Remove=True))
    original_media={}
    for actor,s in subjects.items():
        status,raw,_=n.request(f"Videos/{s['Video']}/stream.mp4?Static=true",token=s['Token'])
        n.check(f'{actor} actual native media owner positive before stop',status==200 and len(raw)>100,Bytes=len(raw))
        original_media[actor]=hashlib.sha256(raw).hexdigest()
        other=subjects['b' if actor=='a' else 'a']
        status,raw,_=n.request(f"Videos/{s['Video']}/stream.mp4?Static=true",token=other['Token'])
        n.check(f'{actor} actual native media foreign negative before stop',status==404,Status=status)
    # A stopped native server denies new requests even for known media references.
    n.docker('stop','--time','15',n.NAME)
    status,raw,_=n.request(f"Videos/{subjects['a']['Video']}/stream.mp4?Static=true",token=subjects['b']['Token'])
    n.check('Temporary complete service stop prevents media delivery',status>=500 and b'PrivateNative' not in raw,Status=status)
    backup=n.BIN/'coordinated-config.tar'
    try:
        with backup.open('wb') as out: subprocess.run(['docker','cp',n.NAME+':/config','-'],stdout=out,stderr=subprocess.PIPE,check=True)
        with tarfile.open(backup) as archive:
            names=archive.getnames()
            required=('data/library.db','data/users.db','data/youtube-personal/private-source-scopes.json','data/youtube-personal/private-source-scopes.required','data/youtube-personal/native-reference-bindings.json')
            n.check('Stopped coordinated backup contains native DB, identity and classification authority',all('config/'+x in names for x in required))
            before={name:hashlib.sha256(archive.extractfile(name).read()).hexdigest() for name in names if name in ['config/'+x for x in required]}
        identity=json.loads(n.docker('inspect',n.NAME))[0]
        n.check('Restore target is the owned synthetic server with no host mounts',identity['Config']['Labels']['purpose']==n.NAME and all(m['Type']=='volume' for m in identity['Mounts']))
        n.docker('rm','--volumes',n.NAME)
        n.docker('create','--name',n.NAME,'--label',f'purpose={n.NAME}','--network',n.NAME,'--memory','1536m','--cpus','2','--volume','/config','--env','UID=0','--env','GID=0',n.IMAGE)
        with backup.open('rb') as source: subprocess.run(['docker','cp','-',n.NAME+':/'],stdin=source,stdout=subprocess.PIPE,stderr=subprocess.PIPE,check=True)
        # Readback while still stopped, before native startup may checkpoint DBs.
        with subprocess.Popen(['docker','cp',n.NAME+':/config','-'],stdout=subprocess.PIPE,stderr=subprocess.PIPE) as proc:
            with tarfile.open(fileobj=proc.stdout,mode='r|') as archive:
                after={}
                for member in archive:
                    if member.name in before:after[member.name]=hashlib.sha256(archive.extractfile(member).read()).hexdigest()
            proc.stdout.close();assert proc.wait()==0
        n.check('Restore into fresh volume reads back exact native/authority bytes',before==after,VerifiedFiles=len(before))
    finally:
        backup.unlink(missing_ok=True)
    n.check('Sensitive local backup removed',not backup.exists())
    n.docker('start',n.NAME);n.wait_ready();n.wait_gates();n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
    similar('Restarted')
    for actor,s in subjects.items():
        status,raw,_=n.request(f"Videos/{s['Video']}/stream.mp4?Static=true",token=s['Token'])
        n.check(f'{actor} restored native media owner exact bytes',status==200 and hashlib.sha256(raw).hexdigest()==original_media[actor],Bytes=len(raw))
        other=subjects['b' if actor=='a' else 'a']
        status,raw,_=n.request(f"Videos/{s['Video']}/stream.mp4?Static=true",token=other['Token'])
        n.check(f'{actor} restored native media foreign negative',status==404,Status=status)

    for actor,s in subjects.items():
        created=n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=s['Id'],RootKey=int(s['Library']['ItemId']),Count=508))
        n.check(f'{actor} larger private synthetic native collection registered',created['Registered'] and len(created['Items'])==508)
        seeds[actor].extend(created['Items'])
    samples=[]
    def measure(actor,kind,growth=0):
        s=subjects[actor];path=(f"Items?UserId={s['Id']}&Recursive=true&IncludeItemTypes=Movie&SearchTerm=NextFive&Limit=12&EnableTotalRecordCount=true" if kind=='Items' else f"Users/{s['Id']}/Items/Latest?IncludeItemTypes=Movie&Limit=12&GroupItems=false" if kind=='Latest' else f"Users/{s['Id']}/Views?AllowDynamicChildren=false")
        t=time.perf_counter();status,raw,headers=n.request(path,token=s['Token']);ms=(time.perf_counter()-t)*1000
        body=json.loads(raw) if status==200 else {};items=body if isinstance(body,list) else body.get('Items',[])
        other=subjects['b' if actor=='a' else 'a']
        foreign_refs={str(other['Video']),str(other['Library']['ItemId']),other['Library']['Guid'],*[x['Id'] for x in seeds[other['Owner']]],*[x['Guid'] for x in seeds[other['Owner']]]}
        good=status==200 and ('NextFive_'+other['Owner']) not in raw.decode() and other['Library']['Name'] not in raw.decode() and not n.has_reference(body,foreign_refs)
        if kind=='Items':good=good and len(items)==12 and 516 <= body['TotalRecordCount'] <= 516+growth and all(x['Name'].startswith('NextFive_'+actor+'_') or x['Name'].startswith('NextFive_p_') for x in items)
        availability=good
        if status==404:
            good=b'NextFive_' not in raw and b'PrivateNative' not in raw and not any(h.lower() in ('etag','last-modified','content-range') for h in headers)
        n.check(f'Load {actor} {kind} isolation',good,Status=status,AvailabilityPass=availability,Milliseconds=round(ms,2),Count=len(items),Total=body.get('TotalRecordCount') if isinstance(body,dict) else None)
        return dict(Actor=actor,Route=kind,Status=status,AvailabilityPass=availability,Ms=round(ms,2))
    samples.append(dict(Phase='Cold-after-native-publication',**measure('a','Items')))
    for actor in subjects:samples.append(dict(Phase='Warm',**measure(actor,'Items')))
    with concurrent.futures.ThreadPoolExecutor(max_workers=6) as pool:
        for round_index in range(5):
            futures=[pool.submit(measure,actor,kind) for actor in subjects for kind in ('Items','Views','Latest')]
            samples.extend(dict(Phase='Parallel',Round=round_index,**f.result()) for f in futures)
    if LOAD_SECONDS:
        started=time.monotonic();next_publish=started+10;growth=0
        with concurrent.futures.ThreadPoolExecutor(max_workers=6) as pool:
            while time.monotonic()-started<LOAD_SECONDS:
                publish=time.monotonic()>=next_publish
                if publish:growth+=1
                pending=[pool.submit(measure,actor,kind,growth) for actor in subjects for kind in ('Items','Views','Latest')]
                if publish:
                    for actor,subject in subjects.items():
                        created=n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=subject['Id'],RootKey=int(subject['Library']['ItemId']),Count=1))
                        n.check(f'Sustained native publication {actor} round {growth}',created['Registered'])
                        seeds[actor].extend(created['Items'])
                    next_publish=time.monotonic()+15
                samples.extend(dict(Phase='Sustained-native-publication',**f.result()) for f in pending)
        n.EVIDENCE['SustainedSeconds']=round(time.monotonic()-started,2)
        n.EVIDENCE['AddedMoviesPerOwner']=growth
    n.EVIDENCE['AvailabilityFailures']=sum(not x['AvailabilityPass'] for x in samples)
    n.EVIDENCE['Latency']=samples;n.EVIDENCE['PrivateMoviesPerOwner']=512
    if LOAD_SECONDS:
        # Lifecycle/writer timing has its own complete baseline matrix. Keep the
        # sustained load independent from rearming that timing adapter.
        for actor,subject in subjects.items():
            status,raw,_=n.request(f"Users/{subject['Id']}/Items/{subject['Video']}",token=subject['Token'])
            n.check(f'Post-load {actor} direct owner positive',status==200 and json.loads(raw)['Name']=='PrivateNativeVideo_'+actor+'_client',Status=status)
            other=subjects['b' if actor=='a' else 'a']
            status,raw,headers=n.request(f"Users/{other['Id']}/Items/{subject['Video']}",token=other['Token'])
            n.check(f'Post-load {actor} direct foreign negative',status==404 and b'PrivateNative' not in raw and not any(h.lower() in ('etag','last-modified','content-range') for h in headers),Status=status)
        return
    # Writer race: a completed native response must be rechecked after revocation.
    a=subjects['a'];n.call('PersonalChannelsFixture/NativeListWriteGate',dict(OwnerUserId=a['Id']))
    with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
        f=pool.submit(n.request,f"Items/{seeds['a'][0]['Id']}/Similar?UserId={a['Id']}&Limit=2",None,a['Token'])
        deadline=time.monotonic()+10
        while not n.call('PersonalChannelsFixture/NativeListWriteGate')['Reached']:
            assert time.monotonic()<deadline;time.sleep(.05)
        profile=n.call('YouTubePlugin/MyProfile',token=a['Token'])
        n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=profile['Revision']),token=a['Token'])
        n.call('PersonalChannelsFixture/NativeListWriteGate',dict(Release=True))
        status,raw,headers=f.result()
        n.check('Similar actual writer rejects result after profile deletion',status==404 and b'NextFive_' not in raw and not any(h.lower() in ('etag','last-modified','content-range') for h in headers),Status=status)
    # Retest a small page against the larger B collection after A revocation.
    similar('Deleted')
n.FOLLOW_UP=follow
if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--load-seconds',type=int,default=0);parser.add_argument('--diagnose',action='store_true')
    options=parser.parse_args();assert 0<=options.load_seconds<=600;LOAD_SECONDS=options.load_seconds
    n.DIAGNOSE=options.diagnose
    if LOAD_SECONDS:n.OUTPUT=HERE/('SUSTAINED-EVIDENCE.json' if n.DIAGNOSE else 'LOAD-EVIDENCE.json')
    n.main()




