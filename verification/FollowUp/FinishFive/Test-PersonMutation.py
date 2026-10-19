"""Native people-link version invalidation and fresh owner authority."""
import importlib.util,pathlib,json,time,concurrent.futures
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('mutation',HERE.parent/'PrivateInventory/LinuxBarrier/Test-NativeServer.py');n=importlib.util.module_from_spec(spec);code=pathlib.Path(spec.origin).read_text(encoding='utf-8-sig').replace('CollectionType="homevideos"','CollectionType="movies"').replace('IncludeItemTypes=Video','IncludeItemTypes=Movie');exec(compile(code,spec.origin,'exec'),n.__dict__)
n.NAME='emby-youtube-finish-five-person-mutation';n.RELAY=n.NAME+'-http';n.PORT=18129;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/person-mutation';n.OUTPUT=HERE/'PERSON-MUTATION-EVIDENCE.json'
def follow(subjects):
 public=next(x for x in n.call('Library/VirtualFolders/Query')['Items'] if x['Name']=='Public Inventory Fixture')
 for owner,root in [('a',subjects['a']['Library']),('b',subjects['b']['Library']),('p',public)]:n.call('PersonalChannelsFixture/DiscoverySeed',dict(RootKey=int(root['ItemId']),Owner=owner))
 def persons(actor):
  s=subjects[actor];status,raw,_=n.request(f"Persons?UserId={s['Id']}&Recursive=true&IncludeItemTypes=Movie&Limit=100&EnableTotalRecordCount=true",token=s['Token']);data=json.loads(raw) if status==200 else {}
  n.check(actor+' actual native persons page',status==200 and data.get('TotalRecordCount',101)<=100,Status=status)
  return {x['Name'] for x in data['Items']}
 for actor in subjects:
  names=persons(actor);other='b' if actor=='a' else 'a'
  n.check(actor+' original native person owner/public positive and foreign negative','DiscoveryPerson_'+actor in names and 'DiscoveryPerson_p' in names and 'DiscoveryPerson_'+other not in names)
 before=n.lists();a=subjects['a'];n.call('PersonalChannelsFixture/NativeListWriteGate',dict(OwnerUserId=a['Id']))
 with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
  future=pool.submit(n.request,f"Persons?UserId={a['Id']}&Recursive=true&IncludeItemTypes=Movie&Limit=100",None,a['Token']);deadline=time.monotonic()+20
  while not n.call('PersonalChannelsFixture/NativeListWriteGate')['Reached']:
   if time.monotonic()>deadline:raise RuntimeError('Person writer not reached')
   time.sleep(.05)
  n.call('PersonalChannelsFixture/DiscoveryPersonScale',dict(RootKey=int(a['Library']['ItemId']),DetachOwner=True))
  n.call('PersonalChannelsFixture/NativeListWriteGate',dict(Release=True));status,raw,headers=future.result()
  n.check('Actual UpdatePeople invalidates paused final HTTP writer',status==404 and b'DiscoveryPerson_' not in raw,Status=status)
 for actor in subjects:
  names=persons(actor);n.check(actor+' changed native person links visible only to owner',('ScaleReplacedPerson_a' in names)==(actor=='a') and 'DiscoveryPerson_a' not in names)
 n.check('Actual native UpdatePeople forces new topology',n.lists()['PersonGraphBuilds']>before['PersonGraphBuilds'])
 profile=n.call('YouTubePlugin/MyProfile',token=a['Token']);n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=profile['Revision']),a['Token'])
 names=persons('a');n.check('Fresh owner authority revokes cached links but retains public person','ScaleReplacedPerson_a' not in names and 'DiscoveryPerson_p' in names)
if __name__=='__main__':n.FOLLOW_UP=follow;n.main()
