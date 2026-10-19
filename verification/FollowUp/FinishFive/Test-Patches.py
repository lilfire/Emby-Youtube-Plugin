"""Actual native HTTP fail-closed behavior for conflicting/lost/restored source hooks."""
import importlib.util,pathlib,json,time,concurrent.futures
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('patches',HERE.parent/'PrivateInventory/LinuxBarrier/Test-NativeServer.py');n=importlib.util.module_from_spec(spec);spec.loader.exec_module(n)
n.NAME='emby-youtube-finish-five-patches';n.RELAY=n.NAME+'-http';n.PORT=18130;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/patches';n.OUTPUT=HERE/'PATCH-EVIDENCE.json'
def follow(subjects):
 def positive(label):
  for actor,s in subjects.items():
   other=subjects['b' if actor=='a' else 'a'];status,raw,_=n.request(f"Items?UserId={s['Id']}&Recursive=true&Limit=12&IncludeItemTypes=Video",token=s['Token']);body=json.loads(raw) if status==200 else {}
   n.check(label+' '+actor+' owner/public positive and foreign negative',status==200 and any(i['Id']==s['Video'] for i in body.get('Items',[])) and any(i['Name']=='PublicInventoryVideo' for i in body.get('Items',[])) and not n.has_reference(body,{other['Video'],other['Library']['ItemId'],other['Library']['Guid']}),Status=status)
 def closed(label):
  before=n.lists()
  for actor,s in subjects.items():
   status,raw,headers=n.request(f"Items?UserId={s['Id']}&Recursive=true&Limit=12",token=s['Token'])
   n.check(label+' '+actor+' native HTTP cannot downgrade to unversioned full scan',status==404 and b'PrivateNative' not in raw and b'PublicInventory' not in raw and not any(h.lower() in ('etag','last-modified','content-range') for h in headers),Status=status)
  n.check(label+' does not rebuild through an unverified barrier',n.lists()['SourceInventoryBuilds']==before['SourceInventoryBuilds'])
 positive('Before patch change');a=subjects['a'];before=n.lists()
 n.call('PersonalChannelsFixture/NativeListWriteGate',dict(OwnerUserId=a['Id']))
 with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
  f=pool.submit(n.request,f"Items?UserId={a['Id']}&Recursive=true&Limit=12",None,a['Token']);deadline=time.monotonic()+20
  while not n.call('PersonalChannelsFixture/NativeListWriteGate')['Reached']:
   if time.monotonic()>deadline:raise RuntimeError('Patch writer not reached')
   time.sleep(.05)
  state=n.call('PersonalChannelsFixture/DiscoveryPatch',dict(Mode='Conflict'));n.check('Actual additional skipping prefix invalidates native source barrier',not state['SourceBarrierInstalled'])
  closed('Competing patch')
  n.call('PersonalChannelsFixture/NativeListWriteGate',dict(Release=True));status,raw,_=f.result()
  n.check('Actual paused writer cannot use its source snapshot after patch conflict',status==404 and b'PrivateNative' not in raw,Status=status)
 state=n.call('PersonalChannelsFixture/DiscoveryPatch',dict(Mode='ClearConflict'));n.check('Removing conflict restores verified native hook chain',state['SourceBarrierInstalled'])
 positive('After conflict removal');n.check('Conflict removal does not resurrect old inventory',n.lists()['SourceInventoryBuilds']>before['SourceInventoryBuilds'])
 before=n.lists();state=n.call('PersonalChannelsFixture/DiscoveryPatch',dict(Mode='Lose'));n.check('Actual production source prefix loss is detected',not state['SourceBarrierInstalled']);closed('Lost production prefix')
 state=n.call('PersonalChannelsFixture/DiscoveryPatch',dict(Mode='Restore'));n.check('Exact production prefix restoration is verified',state['SourceBarrierInstalled']);positive('After prefix restoration')
 n.check('Restored prefix forces a fresh native inventory',n.lists()['SourceInventoryBuilds']>before['SourceInventoryBuilds'])
if __name__=='__main__':n.FOLLOW_UP=follow;n.main()
