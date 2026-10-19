"""Actual NativePublisher, encrypted profiles and consistent offline restore."""
import importlib.util,pathlib,json,time,hashlib,subprocess,tarfile
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('native',HERE.parent/'PrivateInventory/LinuxBarrier/Test-NativeServer.py');n=importlib.util.module_from_spec(spec)
setup=pathlib.Path(spec.origin).read_text(encoding='utf-8-sig').replace('Channels=["UC" + owner * 22]','Channels=["UC" + owner * 22], ApiKey="isolated-not-a-google-key"')
exec(compile(setup,spec.origin,'exec'),n.__dict__)
n.NAME='emby-youtube-publisher-recovery-2';n.RELAY=n.NAME+'-http';n.PORT=18122;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/recovery';n.OUTPUT=HERE/'RECOVERY-EVIDENCE.json'
n.EVIDENCE['FollowUpHarnessSHA256']={pathlib.Path(__file__).name:hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest().upper()}

def follow(subjects):
 publications={}
 for actor,s in subjects.items():
  status,raw,_=n.request('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=s['Id']),n.ADMIN)
  if status!=200:print('Publisher diagnostic',status,raw.decode()[:1500],flush=True);raise RuntimeError('Publisher failed')
  publications[actor]=json.loads(raw)
  n.check(actor+' actual NativePublisher published and activated',publications[actor]['HasKey'] and int(publications[actor]['Video'])>0)
 def controls(phase):
  for actor,s in subjects.items():
   p=publications[actor];other=subjects['b' if actor=='a' else 'a']
   proof=n.call('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=s['Id'],ProofOnly=True))
   n.check(phase+' '+actor+' exact decrypted synthetic key',proof['HasKey'] and proof['KeySHA256']==p['KeySHA256'])
   for viewer,allowed in [(s,True),(other,False)]:
    status,raw,headers=n.request(f"Videos/{p['Video']}/stream.mp4?Static=true",token=viewer['Token'])
    good=status==200 and hashlib.sha256(raw).hexdigest().upper()==p['MediaSHA256'] if allowed else status==404 and b'restore00' not in raw and not any(h.lower() in ('etag','last-modified','content-range','content-disposition') for h in headers)
    n.check(f'{phase} {actor} native bytes '+('owner' if allowed else 'foreign'),good,Status=status)
   status,raw,_=n.request(f"Users/{s['Id']}/Items/{p['Video']}",token=s['Token'])
   n.check(phase+' '+actor+' native owner metadata',status==200,Status=status)
 controls('Before backup')
 n.docker('stop','--time','15',n.NAME)
 status,raw,_=n.request(f"Videos/{publications['a']['Video']}/stream.mp4?Static=true",token=subjects['a']['Token'])
 n.check('Complete service stop blocks new owner delivery',status>=500,Status=status)
 backup=n.BIN/'coordinated-config.tar'
 try:
  with backup.open('wb') as out:subprocess.run(['docker','cp',n.NAME+':/config','-'],stdout=out,stderr=subprocess.PIPE,check=True)
  with tarfile.open(backup) as archive:
   required=['data/library.db','data/users.db','data/youtube-personal/encryption.key','data/youtube-personal/publication-journal.json','data/youtube-personal/publication-journal.required','data/youtube-personal/native-reference-bindings.json','data/youtube-personal/native-reference-bindings.required','data/youtube-personal/private-source-scopes.json','data/youtube-personal/private-source-scopes.required',*[f"data/youtube-personal/{s['Id'].replace('-','')}.json" for s in subjects.values()]]
   names=archive.getnames();n.check('Coordinated snapshot contains native users/library, keys, profiles, journal, ledger and scope pair',all('config/'+x in names for x in required))
   # Verify every regular file, including media/buffer/configuration, at the stopped boundary.
   before={member.name:hashlib.sha256(archive.extractfile(member).read()).hexdigest() for member in archive if member.isfile()}
  identity=json.loads(n.docker('inspect',n.NAME))[0]
  n.check('Only owned synthetic volume is replaced',identity['Config']['Labels']['purpose']==n.NAME and all(m['Type']=='volume' for m in identity['Mounts']))
  n.docker('rm','--volumes',n.NAME)
  n.docker('create','--name',n.NAME,'--label','purpose='+n.NAME,'--network',n.NAME,'--memory','1536m','--cpus','2','--volume','/config','--env','UID=0','--env','GID=0',n.IMAGE)
  with backup.open('rb') as inp:subprocess.run(['docker','cp','-',n.NAME+':/'],stdin=inp,stdout=subprocess.PIPE,stderr=subprocess.PIPE,check=True)
  with subprocess.Popen(['docker','cp',n.NAME+':/config','-'],stdout=subprocess.PIPE,stderr=subprocess.PIPE) as proc:
   with tarfile.open(fileobj=proc.stdout,mode='r|') as archive:after={member.name:hashlib.sha256(archive.extractfile(member).read()).hexdigest() for member in archive if member.isfile()}
   proc.stdout.close();assert proc.wait()==0
  n.check('Fresh stopped restore reads back every regular file byte-identically',before==after,VerifiedFiles=len(before))
 finally:backup.unlink(missing_ok=True)
 n.check('Sensitive archive removed',not backup.exists())
 n.docker('start',n.NAME);n.wait_ready();n.wait_gates();n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
 controls('After restore')
 n.EVIDENCE['Publisher']='Actual production NativePublisher + PublicationJournal; synthetic local buffered media; no downloader/Google.'

if __name__=='__main__':n.FOLLOW_UP=follow;n.main()
