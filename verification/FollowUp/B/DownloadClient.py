"""Small real native Sync client with an atomic disk cache and offline reads.

Passwords come from EMBY_DOWNLOAD_PASSWORD, never command-line arguments.
This is a verification CLI client, not an official Emby application.
"""
import argparse, hashlib, json, os, pathlib, sys, time, urllib.request, urllib.error, urllib.parse

p=argparse.ArgumentParser()
p.add_argument('--server')
p.add_argument('--username')
p.add_argument('--device-id',default='b-download-client')
p.add_argument('--source')
p.add_argument('--quality',choices=['Original','Custom'],default='Original')
p.add_argument('--cache',type=pathlib.Path,required=True)
p.add_argument('--offline',action='store_true')
p.add_argument('--wait',type=int,default=120)
a=p.parse_args()
cache=a.cache.resolve()
manifest=cache/'download.json'
stage='Startup'

def write_manifest(value):
 cache.mkdir(parents=True,exist_ok=True,mode=0o700)
 temporary=cache/('download-'+str(os.getpid())+'.tmp')
 with temporary.open('x',encoding='utf-8') as stream:
  json.dump(value,stream,indent=2);stream.flush();os.fsync(stream.fileno())
 os.replace(temporary,manifest)

def checked_file(relative):
 path=(cache/relative).resolve()
 if not path.is_relative_to(cache) or pathlib.Path(relative).is_absolute():raise ValueError('Invalid cache entry')
 return path

try:
 if a.offline:
  state=json.loads(manifest.read_text())
  if state.get('Stage')!='Cached':raise ValueError('No complete offline download')
  path=checked_file(state['File'])
  digest=hashlib.sha256(path.read_bytes()).hexdigest().upper()
  if digest!=state['SHA256'] or path.stat().st_size!=state['Length']:raise ValueError('Cached media changed')
  print(json.dumps(dict(Offline=True,Bytes=state['Length'],SHA256=digest,Verified=True)))
  raise SystemExit(0)
 if not a.server or not a.username or not a.source:raise ValueError('Server, username and source are required online')
 server=urllib.parse.urlsplit(a.server)
 if server.scheme not in ('http','https') or not server.netloc or server.query or server.fragment or server.username:raise ValueError('Invalid server origin')
 base=a.server.rstrip('/')+'/'
 token=None
 def api(path,body=None,headers=None):
  global stage
  stage=path.split('?',1)[0].split('/')[0]+'/'+path.split('?',1)[0].split('/')[1] if '/' in path else path
  request_headers={'X-Emby-Token':token} if token else {}
  if headers:request_headers.update(headers)
  data=None
  if body is not None:data=json.dumps(body).encode();request_headers['Content-Type']='application/json'
  request=urllib.request.Request(base+path,data=data,headers=request_headers)
  with urllib.request.urlopen(request,timeout=30) as response:
   data=response.read()
   return json.loads(data) if data else None
 auth='MediaBrowser '+','.join(key+'="'+value.replace('"','')+'"' for key,value in {
  'Client':'B Download Client','Device':'Disk cache client','DeviceId':a.device_id,'Version':'1'}.items())
 login=api('Users/AuthenticateByName',{'Username':a.username,'Pw':os.environ.get('EMBY_DOWNLOAD_PASSWORD','')},{'Authorization':auth})
 token=login['AccessToken'];owner=login['User']['Id']
 if manifest.exists():raise ValueError('Use a new cache directory for a new download')
 api('Sessions/Capabilities/Full',{'Id':login['SessionInfo']['Id'],'SupportsSync':True,'PlayableMediaTypes':['Video'],
  'DeviceProfile':{'Name':'B native MPEG4 client','DirectPlayProfiles':[],
   'TranscodingProfiles':[{'Container':'mp4','Type':'Video','VideoCodec':'mpeg4','AudioCodec':'aac','Context':'Static','Protocol':'http'}]}})
 created=api('Sync/Jobs',{'TargetId':a.device_id,'UserId':owner,'ItemIds':[a.source],'Quality':a.quality,
  'Profile':'General','Bitrate':100000,'Container':'mp4','VideoCodec':'mpeg4','AudioCodec':'aac'})
 job=str(created.get('Job',created)['Id'])
 if not job.isdecimal():raise ValueError('Invalid native job identity')
 state=dict(Owner=owner,DeviceId=a.device_id,Source=a.source,JobId=job,Quality=a.quality,Stage='Queued')
 write_manifest(state)
 until=time.monotonic()+a.wait;ready=None
 while time.monotonic()<until:
  try:items=api('Sync/Items/Ready?TargetId='+urllib.parse.quote(a.device_id,safe=''))
  except urllib.error.HTTPError as error:
   if error.code not in (404,409,503):raise
   time.sleep(.2);continue
  matches=[entry for entry in items if str(entry['SyncJobId'])==job]
  if len(matches)==1:ready=matches[0];break
  if len(matches)>1:raise ValueError('Ambiguous native job item')
  time.sleep(.2)
 if ready is None:raise TimeoutError('Native job did not become ready')
 item=str(ready['SyncJobItemId'])
 if not item.isdecimal():raise ValueError('Invalid native job-item identity')
 filename=job+'-'+item+'.mp4'
 target=checked_file(filename);partial=checked_file(filename+'.part')
 digest=hashlib.sha256();length=0
 try:
  stage='MediaBody'
  request=urllib.request.Request(base+'Sync/JobItems/'+item+'/File',headers={'X-Emby-Token':token})
  with urllib.request.urlopen(request,timeout=30) as response, partial.open('xb') as stream:
   expected=int(response.headers['Content-Length']) if response.headers.get('Content-Length') else None
   while True:
    block=response.read(65536)
    if not block:break
    stream.write(block);digest.update(block);length+=len(block)
   stream.flush();os.fsync(stream.fileno())
   if length==0 or expected is not None and expected!=length:raise IOError('Incomplete media body')
  os.replace(partial,target)
 except Exception:
  if partial.exists():partial.unlink()
  raise
 state.update(Stage='Cached',ItemId=item,File=filename,Length=length,SHA256=digest.hexdigest().upper(),ReportedTransferred=False)
 write_manifest(state)
 api('Sync/JobItems/'+item+'/Transferred',{})
 state['ReportedTransferred']=True;write_manifest(state)
 print(json.dumps(dict(Downloaded=True,ReportedTransferred=True,Bytes=length,SHA256=state['SHA256'])))
except Exception as error:
 print(json.dumps(dict(Completed=False,ErrorType=type(error).__name__,Stage=stage,Status=getattr(error,'code',None))))
 raise SystemExit(1)
