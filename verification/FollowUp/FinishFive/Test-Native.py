"""Remaining original five TODO controls on actual isolated native Emby."""
import importlib.util,pathlib,json,time,urllib.parse,hashlib,concurrent.futures
HERE=pathlib.Path(__file__).resolve().parent
origin=HERE.parent/'NextFive2/Test-Native.py'
spec=importlib.util.spec_from_file_location('previous',origin);m=importlib.util.module_from_spec(spec);code=origin.read_text(encoding='utf-8-sig').replace("{kind}/{s['Video']}","{kind}/{seeded[actor][0 if kind=='PlayedItems' else 1]['Id']}")
exec(compile(code,str(origin),'exec'),m.__dict__)
n=m.n;n.NAME='emby-youtube-finish-five';n.RELAY=n.NAME+'-http';n.PORT=18123;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/native';n.OUTPUT=HERE/'NATIVE-EVIDENCE.json'
original_follow=m.follow
original_call=n.call
subjects_saved=None
seeded=False
ran=False

people={}
metadata_ids={}

def extra_matrix(deleted=False):
 global seeded
 subjects=subjects_saved
 if not seeded:
  public=next(x for x in original_call('Library/VirtualFolders/Query')['Items'] if x['Name']=='Public Inventory Fixture')
  for owner,root in [('a',subjects['a']['Library']),('b',subjects['b']['Library']),('p',public)]:
   original_call('PersonalChannelsFixture/DiscoveryMusic',dict(RootKey=int(root['ItemId']),Owner=owner))
  for actor,s in subjects.items():
   for media in ('Trailer','LiveTvProgram'):
    original_call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=s['Id'],RootKey=int(s['Library']['ItemId']),MediaKind=media,Count=2))
  for media in ('Trailer','LiveTvProgram'):
   original_call('PersonalChannelsFixture/NextFiveSeed',dict(OwnerUserId=subjects['a']['Id'],RootKey=int(public['ItemId']),MediaKind=media,Count=2,Public=True))
  for actor,s in subjects.items():
   deadline=time.monotonic()+30
   while n.request(f"Persons?UserId={s['Id']}&Recursive=true&IncludeItemTypes=Movie",token=s['Token'])[0]!=200:
    if time.monotonic()>deadline:raise RuntimeError('Music setup did not settle')
    time.sleep(.2)
   for p in original_call(f"Persons?UserId={s['Id']}&Recursive=true&IncludeItemTypes=Movie",token=s['Token'])['Items']:
    people[p['Name']]=p['Id']
  seeded=True
  time.sleep(2)
 original_call('PersonalChannelsFixture/DiscoveryCredits')
 phase='Deleted/restarted' if deleted else 'Active'
 for actor,s in subjects.items():
  visible={'p'}|({actor} if not(deleted and actor=='a') else set())
  expected_by_route={
   'Artists':{x.upper()+kind+'_Private' for x in visible for kind in ('Artist','AlbumArtist')}|{'SharedArtist_PublicAndPrivate'},
   'Artists/AlbumArtists':{x.upper()+'AlbumArtist_Private' for x in visible},
   'MusicGenres':{'DiscoveryMusicGenre_'+x for x in visible}|{'DiscoverySharedMusicGenre'}
  }
  for claim in subjects:
   for route,expected in expected_by_route.items():
    base=f"{route}?UserId={subjects[claim]['Id']}&Recursive=true&EnableTotalRecordCount=true"
    status,raw,_=n.request(base+'&Limit=100',token=s['Token']);body=json.loads(raw) if status==200 else {};items=body.get('Items',[])
    n.check(f'{phase} {actor} {route} claim {claim} exact names and count',status==200 and {x['Name'] for x in items}==expected and body['TotalRecordCount']==len(expected),Status=status,Names=[x['Name'] for x in items],Total=body.get('TotalRecordCount'))
    for item in items:metadata_ids[item['Name']]=item['Id']
    for start,limit in [(0,1),(1,1),(40,1),(0,0)]:
     status,raw,_=n.request(base+f'&StartIndex={start}&Limit={limit}',token=s['Token']);body=json.loads(raw) if status==200 else {};page=body.get('Items',[])
     n.check(f'{phase} {actor} {route} page {start}/{limit} claim {claim}',status==200 and len(page)==min(limit,max(0,len(expected)-start)) and all(x['Name'] in expected for x in page) and body['TotalRecordCount'] in (len(expected),0),Status=status)
   status,raw,_=n.request(f"Artists/Prefixes?UserId={subjects[claim]['Id']}&Recursive=true",token=s['Token'])
   body=json.loads(raw) if status==200 else []
   n.check(f'{phase} {actor} native artist prefix content claim {claim}',status==200 and {x['Name'] for x in body}=={x.upper() for x in visible}|{'S'},Status=status,Prefixes=body)
  for owner in ('a','b','p'):
   for route,name in [('Artists',owner.upper()+'Artist_Private'),('Artists',owner.upper()+'AlbumArtist_Private'),('MusicGenres','DiscoveryMusicGenre_'+owner)]:
    status,raw,_=n.request(route+'/'+urllib.parse.quote(name)+f"?UserId={s['Id']}",token=s['Token'])
    n.check(f'{phase} {actor} direct {name}',status==200 and json.loads(raw)['Name']==name if owner in visible else status==404 and name.encode() not in raw,Status=status)
    if name in metadata_ids:
     status,raw,_=n.request(f"Users/{s['Id']}/Items/{metadata_ids[name]}",token=s['Token'])
     n.check(f'{phase} {actor} metadata ID {name}',status==200 and json.loads(raw)['Name']==name if owner in visible else status==404 and name.encode() not in raw,Status=status)
   name='DiscoveryPerson_'+owner
   before=original_call('PersonalChannelsFixture/DiscoveryCredits')['Calls'].get(name,0)
   status,raw,_=n.request(f"Persons/{people[name]}/Credits",token=s['Token'])
   after=original_call('PersonalChannelsFixture/DiscoveryCredits')['Calls'].get(name,0)
   body=json.loads(raw) if status==200 else []
   expected={'SyntheticActorCredit_'+name,'SyntheticDirectorCredit_'+name}
   n.check(f'{phase} {actor} Credits {owner} actual grouped positive/negative',status==200 and {i['Name'] for c in body for i in c['Items']}==expected and {c['PersonType'] for c in body}=={'Actor','Director'} and after==before+1 if owner in visible else status==404 and after==before and name.encode() not in raw,Status=status,ProviderInvoked=after>before)
  status,raw,_=n.request(f"Years?UserId={s['Id']}&Limit=100",token=s['Token']);body=json.loads(raw) if status==200 else {}
  n.check(f'{phase} {actor} nonrecursive Years native positive',status==200 and len(body.get('Items',[]))>0 and all(x.get('Name') for x in body['Items']),Status=status,Names=[x['Name'] for x in body.get('Items',[])])
 for route in ('Artists','Artists/AlbumArtists','MusicGenres','Artists/Prefixes','Persons/'+people['DiscoveryPerson_a']+'/Credits'):
  status,raw,_=n.request(route)
  n.check(phase+' anonymous '+route.split('?')[0],status in (401,403,404) and b'SyntheticActorCredit_' not in raw and b'Artist_Private' not in raw,Status=status)
 for actor,s in subjects.items():
  status,raw,_=n.request(f"Movies/Recommendations?UserId={s['Id']}&CategoryLimit=100&ItemLimit=100",token=s['Token']);body=json.loads(raw) if status==200 else []
  types={i['Type'] for c in body for i in c['Items']}
  n.check(f'{phase} {actor} recommendation native extra media positive/negative',status==200 and ({'Movie'} if deleted and actor=='a' else {'Movie','Trailer','Program'}).issubset(types) and not any(('NextFive_'+('b' if actor=='a' else 'a')+'_').encode() in raw for _ in [0]),Status=status,MediaTypes=sorted(types))


def cached_controls(label):
 before=original_call('PersonalChannelsFixture/DiscoveryCache',dict(Mode='Cached'))
 for actor,s in subjects_saved.items():
  state=n.lists();status,raw,headers=n.request(f"Movies/Recommendations?UserId={s['Id']}&CategoryLimit=100&ItemLimit=100",token=s['Token']);after=n.lists()
  cache=original_call('PersonalChannelsFixture/DiscoveryCache',dict(Mode='Cached'))
  n.check(f'{label} cached native DTO shortcut {actor} denied without fresh source query',status==404 and cache['Hits']>before['Hits'] and state['Queries']==after['Queries'] and b'NextFive_' not in raw and b'Discovery' not in raw,Status=status,CacheHits=cache['Hits'],FreshNativeQueries=after['Queries']-state['Queries'])
 original_call('PersonalChannelsFixture/DiscoveryCache',dict(Mode='Off'))

def call(path,body=None,token=None,method=None):
 global ran
 if path=='YouTubePlugin/MyProfile/Delete' and not ran:
  ran=True;extra_matrix()
  a=subjects_saved['a']
  original_call('PersonalChannelsFixture/DiscoveryCache',dict(Mode='Capture'))
  status,raw,_=n.request(f"Movies/Recommendations?UserId={a['Id']}&CategoryLimit=100&ItemLimit=100",token=a['Token'])
  cache=original_call('PersonalChannelsFixture/DiscoveryCache',dict(Mode='Off'))
  n.check('Cache adapter captures real nonempty native recommendations under owner authority',status==200 and cache['Items']>0,Status=status,NativeItems=cache['Items'])
  cached_controls('Active')
  original_call('PersonalChannelsFixture/NativeListWriteGate',dict(OwnerUserId=a['Id']))
  with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
   future=pool.submit(n.request,f"Persons/{people['DiscoveryPerson_a']}/Credits",None,a['Token'])
   deadline=time.monotonic()+15
   while not original_call('PersonalChannelsFixture/NativeListWriteGate')['Reached']:
    if time.monotonic()>deadline:raise RuntimeError('Credits writer not reached')
    time.sleep(.05)
   result=original_call(path,body,token,method)
   cached_controls('Revoked')
   original_call('PersonalChannelsFixture/NativeListWriteGate',dict(Release=True))
   status,raw,headers=future.result()
   n.check('Credits actual HTTP writer rejects revocation after provider response',status==404 and b'SyntheticActorCredit_' not in raw and not any(h.lower() in ('etag','last-modified','content-range','content-disposition') for h in headers),Status=status)
   return result
 return original_call(path,body,token,method)
n.call=call

def follow(subjects):
 global subjects_saved
 subjects_saved=subjects
 original_follow(subjects)
 extra_matrix(True)
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
