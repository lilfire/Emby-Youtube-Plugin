"""Five next open TODO entries, isolated follow-up. No production writes."""
import importlib.util,pathlib,json,time,urllib.parse,hashlib,argparse,concurrent.futures
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('native',HERE.parent/'PrivateInventory/LinuxBarrier/Test-NativeServer.py')
n=importlib.util.module_from_spec(spec)
setup=pathlib.Path(spec.origin).read_text(encoding='utf-8-sig').replace('CollectionType="homevideos"','CollectionType="movies"').replace('IncludeItemTypes=Video','IncludeItemTypes=Movie')
exec(compile(setup,spec.origin,'exec'),n.__dict__)
n.NAME='emby-youtube-next-five-2';n.RELAY=n.NAME+'-http';n.PORT=18120;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/native';n.OUTPUT=HERE/'NATIVE-EVIDENCE.json'
n.EVIDENCE['FollowUpHarnessSHA256']={pathlib.Path(__file__).name:hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest().upper()}

original_docker=n.docker
def capture_docker(*args):
 if args==('logs',n.NAME):
  try:(n.BIN/'plugin.log').write_text(original_docker('exec',n.NAME,'cat','/config/data/youtube-plugin.log'),encoding='utf-8')
  except Exception:pass
 return original_docker(*args)
n.docker=capture_docker

def follow(subjects):
 seeded={}
 public=next(x for x in n.call('Library/VirtualFolders/Query')['Items'] if x['Name']=='Public Inventory Fixture')
 for actor,s in subjects.items():
  seeded[actor]=n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=s['Id'],RootKey=int(s['Library']['ItemId']),Count=12))['Items']
 for owner,root in [('a',subjects['a']['Library']),('b',subjects['b']['Library']),('p',public)]:
  n.check('Native metadata seed '+owner,n.call('PersonalChannelsFixture/DiscoverySeed',dict(RootKey=int(root['ItemId']),Owner=owner))['Updated']>0)
 # Native metadata index creation changes the source version; only setup readiness retries.
 for s in subjects.values():
  deadline=time.monotonic()+30
  while n.request(f"Items?UserId={s['Id']}&Recursive=true&IncludeItemTypes=Movie&Limit=12",token=s['Token'])[0]!=200:
   if time.monotonic()>deadline:raise RuntimeError('Readiness failed')
   time.sleep(.2)
 public_items=n.call(f"Items?ParentId={public['ItemId']}&Recursive=true&IncludeItemTypes=Movie",token=subjects['a']['Token'])['Items']
 def matrix(phase,deleted=False):
  for actor,s in subjects.items():
   other='b' if actor=='a' else 'a';visible={'p'}|({actor} if not(deleted and actor=='a') else set())
   for claim in ('a','b'):
    for route,prefix in [('Years',''),('OfficialRatings','DiscoveryRating_'),('Persons','Discovery')]:
     before=n.lists();status,raw,headers=n.request(f"{route}?UserId={subjects[claim]['Id']}&Recursive=true&IncludeItemTypes=Movie&EnableTotalRecordCount=true&Limit=100",token=s['Token']);after=n.lists()
     if status!=200:print('DIAGNOSTIC',phase,actor,route,status,raw[:600],n.call('PersonalChannelsFixture/DiscoveryDiagnostic'),flush=True)
     data=json.loads(raw) if status==200 else {}; names=[x['Name'] for x in data.get('Items',[])]
     expected=({str(2001 if x=='a' else 2002 if x=='b' else 2003) for x in visible} if route=='Years' else {'DiscoveryRating_'+x for x in visible} if route=='OfficialRatings' else {'Discovery'+kind+'_'+x for x in visible for kind in ('Person','Director')}|{'DiscoverySharedPerson'})
     n.check(f'{phase} {actor} {route} claim {claim} source-bound content/count',status==200 and set(names)==expected and data['TotalRecordCount']==len(expected) and after['Queries']>before['Queries'] and after['Writes']>before['Writes'],Status=status,Names=names,Total=data.get('TotalRecordCount'))
     if route=='Persons':category_sources={str(x['Id']):x['Name'] for x in [*data['Items'],*public_items,*([] if deleted and actor=='a' else seeded[actor]+[dict(Id=s['Video'],Name='PrivateNativeVideo_'+actor+'_client')])]}
     for start,limit in [(0,1),(1,1),(20,1),(0,0)]:
      status,raw,_=n.request(f"{route}?UserId={subjects[claim]['Id']}&Recursive=true&IncludeItemTypes=Movie&EnableTotalRecordCount=true&Limit={limit}&StartIndex={start}",token=s['Token'])
      body=json.loads(raw) if status==200 else {};page=body.get('Items',[])
      # Native total for a page beyond the end may be zero.
      n.check(f'{phase} {actor} {route} page {start}/{limit} claim {claim}',status==200 and len(page)==min(limit,max(0,len(expected)-start)) and all(x['Name'] in expected for x in page) and body['TotalRecordCount'] in (len(expected),0) and (start>0 or body['TotalRecordCount']==len(expected)),Status=status,Total=body.get('TotalRecordCount'))
    for person in ('a','b','p'):
     for kind in ('Person','Director'):
      name='Discovery'+kind+'_'+person
      status,raw,headers=n.request(f"Persons/{name}?UserId={subjects[claim]['Id']}",token=s['Token'])
      good=(status==200 and json.loads(raw)['Name']==name) if person in visible and claim==actor else status==404 and name.encode() not in raw
      n.check(f'{phase} {actor} direct {name} claim {claim}',good,Status=status)
    before=n.lists();status,raw,_=n.request(f"Movies/Recommendations?UserId={subjects[claim]['Id']}&CategoryLimit=100&ItemLimit=4",token=s['Token']);after=n.lists()
    data=json.loads(raw) if status==200 else [];items=[x for c in data for x in c.get('Items',[])]
    foreign=subjects[other];foreign_refs={foreign['Video'],foreign['Library']['ItemId'],foreign['Library']['Guid'],*[x['Id'] for x in seeded[other]],*[x['Guid'] for x in seeded[other]]}
    safe=not n.has_reference(data,foreign_refs) and all(not any(('Discovery'+kind+'_'+other).encode() in raw for kind in ('Person','Director')) for _ in [0]) and not ('NextFive_'+other+'_').encode() in raw and not ('PrivateNativeVideo_'+other+'_client').encode() in raw
    if deleted:safe=safe and (actor!='a' or b'NextFive_a_' not in raw)
    n.check(f'{phase} {actor} recommendations claim {claim} positive and negative',status==200 and len(items)>0 and safe and all(c.get('BaselineItemName')==category_sources.get(str(c['CategoryId'])) for c in data) and all(len(c.get('Items',[]))<=4 for c in data) and after['Queries']>before['Queries'] and after['Writes']>before['Writes'],Status=status,Categories=len(data),Items=len(items),CategorySources=[dict(Type=c.get('RecommendationType'),Source=c.get('BaselineItemName'),SourceId=c.get('CategoryId'),Count=len(c.get('Items',[]))) for c in data])
   status,raw,_=n.request('Movies/Recommendations?UserId='+s['Id']+'&ParentId='+subjects[other]['Library']['ItemId'],token=s['Token'])
   n.check(f'{phase} {actor} foreign recommendation parent',status==404 or status==200 and json.loads(raw)==[],Status=status)
  for route in ('Years','OfficialRatings','Persons','Persons/DiscoveryPerson_a','Movies/Recommendations'):
   status,raw,_=n.request(route)
   n.check(phase+' anonymous '+route,status in (401,403,404) and b'DiscoveryPerson' not in raw and b'NextFive_' not in raw,Status=status)
 # Exercise recommendation category sources from actual owner userdata.
 for actor,s in subjects.items():
  for kind in ('PlayedItems','FavoriteItems'):
   status,raw,_=n.request(f"Users/{s['Id']}/{kind}/{s['Video']}",{},s['Token'])
   n.check(f'{actor} native recommendation {kind} seed',status==200,Status=status)
 matrix('Active')
 matrix('Repeated')
 # Mutate native source metadata while each completed HTTP writer is paused.
 # This exercises the source barrier, rather than a synthetic prefix-only race.
 a=subjects['a']
 for route in ('Years?Recursive=true&IncludeItemTypes=Movie','OfficialRatings?Recursive=true&IncludeItemTypes=Movie','Persons?Recursive=true&IncludeItemTypes=Movie','Movies/Recommendations?CategoryLimit=100&ItemLimit=4'):
  n.call('PersonalChannelsFixture/NativeListWriteGate',dict(OwnerUserId=a['Id']))
  with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
   future=pool.submit(n.request,route,None,a['Token'])
   deadline=time.monotonic()+15
   while not n.call('PersonalChannelsFixture/NativeListWriteGate')['Reached']:
    if time.monotonic()>deadline:
     if future.done():print('Writer diagnostic',future.result(),n.call('PersonalChannelsFixture/DiscoveryDiagnostic'),flush=True)
     raise RuntimeError('Writer not reached '+route)
    time.sleep(.05)
   moved=n.call('PersonalChannelsFixture/DiscoveryMove',{})
   for actor in ('a','b'):
    response,body,_=n.request(f"Users/{subjects[actor]['Id']}/Items/{moved['Id']}",token=subjects[actor]['Token'])
    n.check(f'Changed private identity/source conflict denies {actor}',response==404 and b'NextFive_' not in body,Status=response)
   n.call('PersonalChannelsFixture/NativeListWriteGate',dict(Release=True))
   status,raw,headers=future.result()
   n.check('Actual source mutation invalidates paused '+route.split('?')[0]+' writer',status==404 and b'Discovery' not in raw and b'NextFive_' not in raw and not any(h.lower() in ('etag','last-modified','content-range','content-disposition') for h in headers),Status=status)
  n.check('Native source fields restored after paused '+route.split('?')[0],n.call('PersonalChannelsFixture/DiscoveryMove',dict(Restore=True))['Restored'])
 # Repeated requests are evidence of rechecking, not proof of a native cache hit.
 a=subjects['a'];profile=n.call('YouTubePlugin/MyProfile',token=a['Token'])
 n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=profile['Revision']),a['Token'])
 matrix('Deleted',True)
 n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates();n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
 # Allow the production startup sort-name repair (scheduled at ten seconds)
 # to finish before the strict HTTP availability matrix. No matrix call retries.
 time.sleep(12)
 matrix('Restarted',True)

if __name__=='__main__':
 n.FOLLOW_UP=follow;n.main()
