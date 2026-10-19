"""Actual native 61,136-person index, large A/B ownership and link-cache invalidation."""
import importlib.util,pathlib,json,time,concurrent.futures,statistics
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('scale',HERE.parent/'PrivateInventory/LinuxBarrier/Test-NativeServer.py');n=importlib.util.module_from_spec(spec)
code=pathlib.Path(spec.origin).read_text(encoding='utf-8-sig').replace('CollectionType="homevideos"','CollectionType="movies"').replace('IncludeItemTypes=Video','IncludeItemTypes=Movie')
exec(compile(code,spec.origin,'exec'),n.__dict__)
original_docker=n.docker
def capture_docker(*args):
 if args==('logs',n.NAME):
  try:(n.BIN/'plugin.log').write_text(original_docker('exec',n.NAME,'cat','/config/data/youtube-plugin.log'),encoding='utf-8')
  except Exception:pass
 return original_docker(*args)
n.docker=capture_docker
n.NAME='emby-youtube-finish-five-people-scale';n.RELAY=n.NAME+'-http';n.PORT=18127;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/person-scale';n.OUTPUT=HERE/'PERSON-SCALE-EVIDENCE.json'
def follow(subjects):
 public=next(x for x in n.call('Library/VirtualFolders/Query')['Items'] if x['Name']=='Public Inventory Fixture')
 for actor,s in subjects.items():
  created=n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=s['Id'],RootKey=int(s['Library']['ItemId']),Count=1023))
  n.check('Actual larger native collection '+actor,created['Registered'] and len(created['Items'])==1023)
 n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=subjects['a']['Id'],RootKey=int(public['ItemId']),Count=62,Public=True))
 for owner,root in [('a',subjects['a']['Library']),('b',subjects['b']['Library']),('p',public)]:
  n.call('PersonalChannelsFixture/DiscoverySeed',dict(RootKey=int(root['ItemId']),Owner=owner))
 n.call('PersonalChannelsFixture/DiscoveryPersonScale',dict(RootKey=int(public['ItemId']),Count=61136))
 started=time.monotonic()
 while True:
  status=n.call('PersonalChannelsFixture/DiscoveryPersonScale')
  if status['State']=='Ready':break
  if status['State']=='Failed' or time.monotonic()-started>600:raise RuntimeError('Native person setup '+status['State']+' '+status.get('Error',''))
  time.sleep(1)
 n.check('61,136 actual native public person links exist',status['Count']==61136,Count=status['Count'])
 n.EVIDENCE['PersonSetupSeconds']=round(time.monotonic()-started,2)
 samples=[]
 def items(actor,phase):
  s=subjects[actor];before=n.lists();t=time.monotonic();status,raw,_=n.request(f"Items?UserId={s['Id']}&Recursive=true&Limit=12",token=s['Token']);ms=(time.monotonic()-t)*1000;after=n.lists()
  data=json.loads(raw) if status==200 else {};other='b' if actor=='a' else 'a'
  n.check(phase+' '+actor+' native default Items positive and private negative',status==200 and len(data.get('Items',[]))==12 and ('DiscoveryPerson_'+other).encode() not in raw and ('NextFive_'+other+'_').encode() not in raw,Status=status,Milliseconds=round(ms,2),GraphBuilds=after['PersonGraphBuilds']-before['PersonGraphBuilds'],GraphHits=after['PersonGraphHits']-before['PersonGraphHits'])
  samples.append(dict(Actor=actor,Phase=phase,Milliseconds=round(ms,2)))
 items('a','Cold')
 cold=n.lists()
 for _ in range(3):
  for actor in subjects:items(actor,'Warm')
 warm=n.lists();n.check('Warm requests reuse actual production link graph, not permission results',warm['PersonGraphBuilds']==cold['PersonGraphBuilds'] and warm['PersonGraphHits']>=cold['PersonGraphHits']+6)
 n.EVIDENCE['Latency']=samples;n.EVIDENCE['PrivateMoviesPerOwner']=1024;n.EVIDENCE['NativePersons']=61136;n.EVIDENCE['WarmMedianMs']=round(statistics.median(x['Milliseconds'] for x in samples if x['Phase']=='Warm'),2)
if __name__=='__main__':n.FOLLOW_UP=follow;n.main()
