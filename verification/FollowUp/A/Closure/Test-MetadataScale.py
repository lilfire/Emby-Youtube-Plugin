"""Isolated >1024 distinct metadata witnesses; production DLL is an explicit input."""
import importlib.util,pathlib,json,time,concurrent.futures
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('metadata_scale_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
n.NAME='emby-youtube-a-metadata-scale-20261019';n.RELAY=n.NAME+'-http';n.PORT=18131;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/'
captured=n.docker
def diagnostic_docker(*args):
 if args==('logs',n.NAME):
  state=json.loads(m.original_docker('inspect',n.NAME))[0]['State']
  if not state['Running']:
   n.EVIDENCE['StoppedBeforeArtifactReadback']=dict(ExitCode=state['ExitCode'],OOMKilled=state['OOMKilled'])
   return m.original_docker(*args)
 return captured(*args)
n.docker=diagnostic_docker

def follow(subjects):
 public=next(f for f in n.call('Library/VirtualFolders/Query')['Items'] if f['Name']=='Public Inventory Fixture')
 groups={}
 for kind in ('Genre','Studio','Tag'):
  result=n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=subjects['a']['Id'],RootKey=int(public['ItemId']),Count=1100,Public=True))
  groups[kind]=result['Items'];n.check('1100 real public '+kind+' witness Movies created',len(result['Items'])==1100)
 admin=next(u['Id'] for u in n.call('Users') if u['Policy']['IsAdministrator'])
 def update(pair):
  kind,i,item=pair
  body=n.call('Users/'+admin+'/Items/'+item['Id']+'?Fields=Genres,Studios,Tags')
  body.update(Genres=['ScaleDistinctGenre_'+str(i)] if kind=='Genre' else [],GenreItems=None,Studios=[dict(Name='ScaleDistinctStudio_'+str(i))] if kind=='Studio' else [],Tags=['ScaleDistinctTag_'+str(i)] if kind=='Tag' else [],TagItems=None)
  n.call('Items/'+item['Id'],body)
 with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:list(pool.map(update,[(kind,i,item) for kind,items in groups.items() for i,item in enumerate(items)]))
 n.check('3300 disjoint native metadata witnesses saved through public API',True)
 for _ in range(4):
  result=n.call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=subjects['a']['Id'],RootKey=int(public['ItemId']),Count=2000,Public=True))
  n.check('2000 extra common native metadata sources created',len(result['Items'])==2000)
 n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates()
 n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
 n.EVIDENCE['ActualRestartAfterSetup']=True
 deadline=time.monotonic()+120;last=None;since=time.monotonic()
 while True:
  barrier=n.call('PersonalChannelsFixture/PlaylistGateStatus')['Barrier']
  if barrier['Writers'] or barrier['Waiting'] or barrier['Version']!=last:since=time.monotonic()
  last=barrier['Version']
  if time.monotonic()-since>=2.5:break
  if time.monotonic()>deadline:raise RuntimeError('Synthetic metadata writes did not settle')
  time.sleep(.2)
 n.call('PersonalChannelsFixture/DiscoveryTiming',{})
 n.EVIDENCE['MetadataScaleSamples']=samples=[]
 for repeat in range(4):
  for actor,s in subjects.items():
   before=n.lists();started=time.monotonic();code,raw,_=n.request(f"Items?UserId={s['Id']}&Recursive=true&Limit=12",token=s['Token']);ms=round((time.monotonic()-started)*1000,2);after=n.lists()
   body=json.loads(raw) if code==200 else {};other=subjects['b' if actor=='a' else 'a']
   timing=n.call('PersonalChannelsFixture/DiscoveryTiming')['Timings']
   row=dict(Actor=actor,Repeat=repeat,Status=code,Milliseconds=ms,Timings=timing,InventoryBuilds=after['SourceInventoryBuilds']-before['SourceInventoryBuilds'],InventoryHits=after['SourceInventoryHits']-before['SourceInventoryHits']);samples.append(row)
   n.check(f'Metadata scale Items {actor}/{repeat}',code==200 and len(body.get('Items',[]))==12 and not any(i['Id']==other['Video'] for i in body.get('Items',[])),**row)
 for actor,s in subjects.items():
  for route in ('Genres','Studios','Tags'):
   code,raw,_=n.request(f'{route}?UserId='+s['Id']+'&Recursive=true&Limit=2000&IncludeItemTypes=Movie&EnableTotalRecordCount=true',token=s['Token'])
   body=json.loads(raw) if code==200 else {};prefix={'Genres':'ScaleDistinctGenre_','Studios':'ScaleDistinctStudio_','Tags':'ScaleDistinctTag_'}[route]
   matching=[i for i in body.get('Items',[]) if i['Name'].startswith(prefix)]
   n.EVIDENCE.setdefault('MetadataScaleResponses',[]).append(dict(Actor=actor,Route=route,Status=code,Returned=len(body.get('Items',[])),Matching=len(matching),Total=body.get('TotalRecordCount'),SyntheticNames=[i['Name'] for i in body.get('Items',[])][:5]))
   n.check('All distinct public metadata remains positive '+actor+' '+route,code==200 and len(matching)==1100,Status=code,Matching=len(matching),Total=body.get('TotalRecordCount'))
 a=subjects['a'];policy=n.call('Users/'+a['Id'])['Policy'];restricted=dict(policy,EnableAllFolders=False,EnabledFolders=[a['Library']['Guid']])
 n.call('Users/'+a['Id']+'/Policy',restricted)
 body=n.call('Items?UserId='+a['Id']+'&Recursive=true&Limit=12',token=a['Token'])
 n.check('Reused hints cannot bypass changed native folder visibility',any(i['Id']==a['Video'] for i in body['Items']) and not any(i['Name'].startswith('NextFive_p_') for i in body['Items']))
 for route in ('Genres','Studios','Tags'):
  body=n.call(route+'?UserId='+a['Id']+'&Recursive=true&IncludeItemTypes=Movie&Limit=2000',token=a['Token'])
  n.check('Restricted account does not inherit public metadata hints '+route,not any(i['Name'].startswith('ScaleDistinct') for i in body['Items']))
 n.call('Users/'+a['Id']+'/Policy',policy)
 body=n.call('Studios?UserId='+a['Id']+'&Recursive=true&IncludeItemTypes=Movie&Limit=2000',token=a['Token'])
 n.check('Restored native visibility re-resolves real source links',len([i for i in body['Items'] if i['Name'].startswith('ScaleDistinctStudio_')])==1100)
 n.EVIDENCE['Scope']='11301 actual public Movies: 3300 disjoint sources for 1100 distinct Genre/Studio/Tag values each and 8000 common metadata sources, plus independent private A/B. Native visibility policy revoked/restored after hints exist; test-only synchronous timing patches. No Google or production performance claim.'

n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
