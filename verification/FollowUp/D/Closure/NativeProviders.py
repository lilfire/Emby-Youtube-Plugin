"""Native provider, sustained readers and owner-scoped FFmpeg stop controls."""
import concurrent.futures
import json
import os
import pathlib
import subprocess
import time
import uuid
from urllib.parse import urlencode

CONTROLS = ['NativeProviders.py']
PROFILE = dict(Name='D native media',DirectPlayProfiles=[
    dict(Container='mp4',Type='Video',VideoCodec='h264',AudioCodec='aac')],
    TranscodingProfiles=[dict(Container='mp4',Type='Video',VideoCodec='mpeg4',AudioCodec='aac',
                                Context='Streaming',Protocol='http')])
STOP_ROUTES = {'DELETE':'Videos/ActiveEncodings','POST':'Videos/ActiveEncodings/Delete'}
OPTIONS = dict(EnableDirectPlay=True, EnableDirectStream=True, EnableTranscoding=True, DeviceProfile=PROFILE)
VIDEO = '&VideoCodec=mpeg4&AudioCodec=aac&VideoBitrate=2000000&AudioBitrate=128000&MaxWidth=128&MaxHeight=72&AllowVideoStreamCopy=false&AllowAudioStreamCopy=false'

def prepare(p, owner, source, session, size='320x180'):
    if owner == 'a':
        options = p.call('System/Configuration/encoding')
        options['EncodingThreadCount'] = 2
        p.call('System/Configuration/encoding',method='POST',body=options)
        p.check('Native fixture bounds encoding threads',p.call('System/Configuration/encoding')['EncodingThreadCount']==2)
        command = ['-hide_banner','-loglevel','error','-f','lavfi','-i','testsrc2=s='+size+':r=25:d=30',
            '-f','lavfi','-i','anullsrc=r=44100:cl=stereo','-t','30','-c:v','libx264','-threads','2','-preset','ultrafast',
            '-crf','18','-pix_fmt','yuv420p','-c:a','aac','-y',source]
        if p.a.platform=='Linux':
            assert source == '/config/b-fixture-media/a/PrivateNativeVideo_a_client.mp4'
            p.docker('exec',p.a.container,'/bin/ffmpeg',*command)
        else:
            assert pathlib.Path(source).resolve()==p.fixture/'media/native-client/a/PrivateNativeVideo_a_client.mp4'
            subprocess.run([str(p.fixture/'server/system/ffmpeg.exe'),*command],check=True,timeout=30)
    p.call('Sessions/Capabilities/Full',p.users[owner]['Token'],'POST',dict(Id=session,PlayableMediaTypes=['Video'],DeviceProfile=PROFILE))

def encoder_pids(p, target):
    # Inspect only owned FFmpeg output/input paths. No command lines leave the fixture.
    if p.a.platform == 'Linux':
        processes = p.docker('top',p.a.container,'-eo','pid,comm,args').decode().splitlines()[1:]
        return {int(row[0]) for line in processes if len(row:=line.split(maxsplit=2))==3 and row[1]=='ffmpeg' and target in row[2]}
    query = """Get-CimInstance Win32_Process -Filter "Name='ffmpeg.exe'" | Where-Object {
        $_.ExecutablePath -eq $env:D_FFMPEG -and $_.CommandLine -and
        $_.CommandLine.IndexOf($env:D_OWNED_INPUT,[StringComparison]::OrdinalIgnoreCase) -ge 0
    } | Select-Object -ExpandProperty ProcessId"""
    output = subprocess.check_output(['powershell.exe','-NoProfile','-NonInteractive','-Command',query],
        env=dict(os.environ,D_FFMPEG=str(p.fixture/'server/system/ffmpeg.exe'),D_OWNED_INPUT=target),timeout=8,text=True)
    return {int(line) for line in output.splitlines() if line.strip()}

def run(p):
    matrix = ProviderTests(p)
    p.check('Native file provider attached',p.call('FollowUpB/LiveFixture',method='POST',body={'Action':'Attach'})['Attached'])
    try:
        p.check('Live bridge installed',p.call('FollowUpB/LiveGate',method='POST',body={})['Installed'])
        matrix.controls()
    finally:
        p.cleanup['ProviderDetached'] = p.call('FollowUpB/LiveFixture',method='DELETE')['Removed']

class ProviderTests:
    def __init__(self,p):
        self.p = p
        self.tokens = {k:x['Token'] for k,x in p.users.items()} | {'anonymous':None,'serverkey':p.admin}
        self.ordinary = next(x for x in p.state['Libraries'] if x['Owner']=='a')
        self.item = {k:str(v['VideoId']) for k,v in p.published.items()} | {'public':str(self.ordinary['VideoId'])}
        self.ledger_path = ('/config/data/youtube-personal/live-provenance/sync-provenance.json' if p.a.platform=='Linux'
            else str(p.fixture/'data/data/youtube-personal/live-provenance/sync-provenance.json'))
        self.initial = {k:p.file_read(x['VideoPath']) for k,x in p.published.items()}
        self.initial['public'] = self.initial['a']
        self.initial_hash = {k:p.digest(x) for k,x in self.initial.items()}
        self.actor = {'a':'a','b':'b','public':'b'}

    def ledger(self):
        return json.loads(self.p.file_read(self.ledger_path))['Entries']

    def refused(self,label,path,actor,method='GET',body=None,**meta):
        status,content,_,headers = self.p.request(path,self.tokens[actor],method,body)
        entities = [k for k in headers if k.lower() in ('content-range','content-disposition','accept-ranges','last-modified','etag')]
        leaked = any(x in content.lower() for x in (b'pyt-open-',b'pyt-live-',b'ftyp',b'youtube-personal',
            b'privatenativevideo',b'#extm3u',b'personalhlsreference',b'mediasources',b'b-native-live-'))
        self.p.check(label,status in (401,403,404) and len(content)<1024 and not entities and not leaked,
                     Status=status,Bytes=len(content),EntityHeaders=entities,Leaked=leaked,Actor=actor,Verb=method,**meta)

    def offer(self,owner,negative=False):
        p = self.p
        user = p.users[self.actor[owner]]
        if owner == 'public':
            native = p.call('FollowUpB/LiveFixture?Action=PublicSource&ItemId='+self.item[owner])
            session = uuid.uuid4().hex
        else:
            status,_,result,_ = p.request('Items/'+self.item[owner]+'/PlaybackInfo',user['Token'],'POST',
                dict(UserId=user['Id'],AutoOpenLiveStream=False,**OPTIONS))
            matches = [x for x in (result or {}).get('MediaSources',[]) if x.get('RequiresOpening') and x.get('OpenToken','').startswith('pyt-open-v1-')]
            p.check('One private native provider offer',status==200 and len(matches)==1 and result.get('PlaySessionId'),
                    Item=owner,Status=status,OfferCount=len(matches))
            native,session = matches[0],uuid.UUID(result['PlaySessionId']).hex
        request = dict(ItemId=int(self.item[owner]),UserId=user['Id'],OpenToken=native['OpenToken'],PlaySessionId=session,
                       AllowVideoStreamCopy=True,AllowAudioStreamCopy=True,**OPTIONS)
        if negative:
            other = 'b' if owner=='a' else 'a'
            for actor in [other,'serverkey','anonymous']:
                attempt = dict(request,UserId=p.users[actor]['Id']) if actor==other else request
                self.refused('Foreign provider open', 'LiveStreams/Open', actor, 'POST', attempt,Item=owner)
            self.refused('Foreign consumer claim','LiveStreams/Open',owner,'POST',dict(request,PlaySessionId=uuid.uuid4().hex),Item=owner)
            raw = p.call('FollowUpB/LiveFixture?Action=RawReferences&ItemId='+self.item[owner])['NativeOpenToken']
            assert raw and raw!=request['OpenToken']
            for value in (raw,raw.upper()):
                for item in (owner,'public'):
                    self.refused('Raw provider token rejected','LiveStreams/Open',owner,'POST',
                        dict(request,ItemId=int(self.item[item]),OpenToken=value),Item=item)
        return request

    def open(self,owner,negative=False):
        p = self.p
        request = self.offer(owner,negative)
        status,_,result,_ = p.request('LiveStreams/Open',self.tokens[self.actor[owner]],'POST',request)
        source = (result or {}).get('MediaSource') or {}
        reference = source.get('LiveStreamId') or ''
        p.check('Real native provider opens',status==200 and reference
            and (reference.startswith('pyt-live-v1-') == (owner!='public'))
            and (owner=='public' or source['Path']==p.published[owner]['VideoPath']),Item=owner,Status=status)
        consumer = request['PlaySessionId']
        params = dict(MediaSourceId=source['Id'],LiveStreamId=reference,PlaySessionId=consumer)
        path = 'Videos/'+self.item[owner]+'/stream.mp4?Static=true&'+urlencode(params)
        close = dict(LiveStreamId=reference,PlaySessionId=consumer)
        entry = dict(Owner=owner,Path=path,Close=close,Request=request,Consumer=consumer)
        if negative:
            other = 'b' if owner=='a' else 'a'
            self.refused('Consumed offer cannot replay','LiveStreams/Open',owner,'POST',request,Item=owner)
            self.info(entry)
            for actor in (other,'anonymous','serverkey'):
                self.refused('Live provider bytes isolated',path,actor,Item=owner)
                self.refused('Live provider conversion isolated',path.replace('Static=true','Static=false')+VIDEO,actor,Item=owner)
                self.refused('Live metadata isolated','LiveStreams/MediaInfo?PlaySessionId='+consumer,actor,'POST',
                    dict(LiveStreamId=reference),Item=owner)
                self.refused('Live close isolated','LiveStreams/Close',actor,'POST',close,Item=owner)
            self.refused('Live stream requires bound consumer',path.replace(consumer,uuid.uuid4().hex),owner,Item=owner)
            raw = p.call('FollowUpB/LiveFixture?Action=RawReferences&ItemId='+self.item[owner])['NativeLiveId']
            assert raw and raw!=reference
            for raw_id in (raw,raw.upper()):
                self.refused('Raw live provider ID rejected','LiveStreams/MediaInfo?PlaySessionId='+consumer,owner,
                    'POST',dict(LiveStreamId=raw_id),Item=owner)
                self.refused('Raw live provider close rejected','LiveStreams/Close',owner,'POST',dict(close,LiveStreamId=raw_id),Item=owner)
        return entry

    def info(self,entry):
        owner = entry['Owner']
        status,_,info,_ = self.p.request('LiveStreams/MediaInfo?PlaySessionId='+entry['Consumer'],self.tokens[owner],
            'POST',dict(LiveStreamId=entry['Close']['LiveStreamId']))
        self.p.check('Owner receives live metadata',status==200 and info['LiveStreamId']==entry['Close']['LiveStreamId']
            and info['Path']==self.p.published[owner]['VideoPath'],Status=status,Item=owner)

    def exact(self,entry):
        owner = entry['Owner']
        status,data,_,headers = self.p.request(entry['Path'],self.tokens[self.actor[owner]])
        self.p.check('Owner receives exact live provider bytes',status==200 and data==self.initial[owner]
             and (owner=='public' or 'no-store' in headers.get('Cache-Control','')),Status=status,Item=owner,
             Bytes=len(data),SHA256=self.p.digest(data),ExpectedSHA256=self.initial_hash[owner])

    def close(self,entry):
        owner = entry['Owner']
        status,_,_,_ = self.p.request('LiveStreams/Close',self.tokens[self.actor[owner]],'POST',entry['Close'])
        self.p.check('Native provider closes',status in (200,204),Item=owner,Status=status)

    def after(self,entry,reason):
        owner = entry['Owner']
        self.refused('Former provider byte link invalid',entry['Path'],owner,Reason=reason)
        self.refused('Former provider conversion invalid',entry['Path'].replace('Static=true','Static=false')+VIDEO,owner,Reason=reason)
        self.refused('Former provider metadata invalid','LiveStreams/MediaInfo?PlaySessionId='+entry['Consumer'],owner,
            'POST',dict(LiveStreamId=entry['Close']['LiveStreamId']),Reason=reason)
        self.refused('Former provider close invalid','LiveStreams/Close',owner,'POST',entry['Close'],Reason=reason)
        self.refused('Former provider open invalid','LiveStreams/Open',owner,'POST',entry['Request'],Reason=reason)

    def positive(self,entry):
        self.exact(entry)
        p = self.p
        owner = entry['Owner']
        status,data,_,headers = p.request(entry['Path'],self.tokens[owner],headers={'Range':'bytes=4-23'})
        p.check('Provider range contains exact requested bytes',status==206 and data==self.initial[owner][4:24]
            and headers.get('Content-Range')=='bytes 4-23/'+str(len(self.initial[owner])),Item=owner,
            Status=status,ContentRange=headers.get('Content-Range'),Bytes=len(data),SHA256=p.digest(data))
        status,data,_,headers = p.request(entry['Path'].replace('Static=true','Static=false')+VIDEO,self.tokens[owner])
        decoded = p.decode_transport(data,len(p.rows)) if status==200 else None
        attested = any(e['State']=='Ready' and 'NativeLiveProgressive|' in e['Identity']['Profile']
            and any(v['Sha256']==p.digest(data) for v in e['Outputs']) for e in self.ledger())
        p.check('Provider FFmpeg output matches its durable attestation',status==200 and attested and decoded
            and decoded['Decoded'] and sorted(x['Codec'] for x in decoded['Streams'])==['aac','mpeg4'],
            Item=owner,Status=status,Bytes=len(data),OutputAttested=attested,DecodedResponse=decoded)

    def wait_pids(self,target,wanted,seconds=8):
        deadline = time.monotonic()+seconds
        while True:
            active = encoder_pids(self.p,target)
            if len(active)==wanted or time.monotonic()>=deadline: return active
            time.sleep(.06)

    def proof(self,entry):
        return self.p.call('FollowUpB/LiveFixture?Action=EncodingState&ItemId='+self.item[entry['Owner']])

    def start_encoder(self,pool,entry):
        p = self.p
        item = entry['Owner']
        public = item=='public'
        actor = self.actor[item]
        device = 'd-native-'+actor
        timing = p.call('FollowUpB/LiveFixture',method='POST',body=dict(
            Action='RealtimePublicEncoding' if public else 'RealtimeEncoding',ItemId=int(self.item[item])))
        p.check('Real-time FFmpeg enabled for active control',timing['RealtimeInputConfigured'] and timing['ActualNativeEncoder'],Item=item)
        query = dict(DeviceId=device,PlaySessionId=entry['Consumer'])
        route = entry['Path'].replace('Static=true','Static=false')+VIDEO+'&DeviceId='+device
        future = pool.submit(p.request,route,self.tokens[actor])
        if public:
            target = self.ordinary['Folder'].rstrip('/')+'/PrivateNativeVideo_a_client.mp4'
            if p.a.platform=='Windows': target=str(pathlib.Path(target))
        else:
            deadline = time.monotonic()+8
            state = self.proof(entry)
            while state['ActiveNativeEncoders']!=1 and not future.done() and time.monotonic()<deadline:
                time.sleep(.05)
                state = self.proof(entry)
            p.check('One real native encoder active on frozen input',
                not future.done() and state['ActiveNativeEncoders']==1 and state['FrozenInputsAndOwnedOutputs'],
                Active=state['ActiveNativeEncoders'],Frozen=state['FrozenInputsAndOwnedOutputs'],
                Pending=not future.done(),EarlyStatus=future.result()[0] if future.done() else None)
            active = [e for e in self.ledger() if e['State']=='Preparing' and e['Identity']['Profile'].startswith('NativeLiveProgressive|')]
            p.check('One preparing private encoder in native ledger',len(active)==1,Count=len(active))
            target = active[0]['Directory']+('/' if p.a.platform=='Linux' else '\\')+'output.mp4'
        pids = self.wait_pids(target,1)
        p.check('OS sees the specific owned FFmpeg process',len(pids)==1 and not future.done(),Item=item,
            Count=len(pids),PIDs=sorted(pids),Pending=not future.done())
        return dict(Future=future,Target=target,PIDs=pids,Query=query)

    def finished(self,entry,active,action):
        p = self.p
        public = entry['Owner']=='public'
        remaining = self.wait_pids(active['Target'],0)
        status,data,_,headers = active['Future'].result(timeout=12)
        live_count = 0 if public else self.proof(entry)['ActiveNativeEncoders']
        p.check('The captured FFmpeg process exited',not remaining and live_count==0,Item=entry['Owner'],
            Action=action,PIDs=sorted(active['PIDs']),RemainingPIDs=sorted(remaining),Active=live_count)
        if not public:
            p.check('Interrupted native conversion returns no incomplete media',
                status in (401,403,404) and len(data)<1024 and b'ftyp' not in data and not data.startswith(b'#EXTM3U')
                and not any(k.lower() in ('content-disposition','etag','last-modified','accept-ranges','content-range') for k in headers),
                Action=action,Status=status,Bytes=len(data))

    def stop(self,pool,entry,verb):
        p = self.p
        owner = entry['Owner']
        active = self.start_encoder(pool,entry)
        path = STOP_ROUTES[verb]+'?'
        query = active['Query']
        if owner!='public':
            for actor,selector,claims in [('b','missing device',{'PlaySessionId':query['PlaySessionId']}),
                ('b','missing consumer',{'DeviceId':query['DeviceId']}),('b','forged device',dict(query,DeviceId='d-native-b')),
                ('b','copied pair',query),('anonymous','copied pair',query),('serverkey','copied pair',query)]:
                self.refused('Unauthorized encoder stop refused',path+urlencode(claims),actor,verb,Selector=selector)
                state = self.proof(entry)
                p.check('Unauthorized stop leaves actual encoder active',state['ActiveNativeEncoders']==1
                    and not active['Future'].done(),Verb=verb,Actor=actor,Selector=selector,Active=state['ActiveNativeEncoders'])
            p.check('Exact FFmpeg process survives all foreign stop calls',
                encoder_pids(p,active['Target'])==active['PIDs'],Verb=verb,PIDs=sorted(active['PIDs']))
            self.exact(self.b)
        started = time.monotonic()
        status,_,_,_ = p.request(path+urlencode(query),self.tokens[self.actor[owner]],verb)
        p.check('Owner stops actual encoder',status in (200,204),Item=owner,Verb=verb,
            Status=status,ElapsedMs=int(1000*(time.monotonic()-started)))
        self.finished(entry,active,verb)
        if owner=='public':
            self.close(entry)
        else:
            self.after(entry,verb)
            self.exact(self.b)

    def revoke(self,pool):
        p = self.p
        a = self.open('a')
        self.exact(a)
        unused = self.offer('a')
        active = self.start_encoder(pool,a)
        def pause(action):
            return p.call('FollowUpB/LivePause',method='POST',body=dict(Action=action,OwnerUserId=p.users['a']['Id']))
        pause('Arm')
        try:
            transfer = pool.submit(p.request,a['Path'],self.tokens['a'])
            deadline = time.monotonic()+7
            while True:
                state = pause('State')
                if state['Paused'] or transfer.done() or time.monotonic()>=deadline: break
                time.sleep(.05)
            p.check('Reader and encoder simultaneously active at 64 KiB',state['Paused'] and state['Position']==65536
                and not state['TimedOut'] and not transfer.done() and not active['Future'].done()
                and self.proof(a)['ActiveNativeEncoders']==1,Position=state['Position'],Paused=state['Paused'],
                EncoderPending=not active['Future'].done(),ReaderPending=not transfer.done())
            revision = p.call('YouTubePlugin/MyProfile',self.tokens['a'])['Revision']
            started = time.monotonic()
            deletion = pool.submit(p.call,'YouTubePlugin/MyProfile/Delete',self.tokens['a'],'POST',dict(ExpectedRevision=revision))
            p.check('Mutation completes during blocked real live reads',deletion.result(timeout=5)['State']=='Deleted',
                ElapsedMs=int(1000*(time.monotonic()-started)))
            self.exact(self.b)
            self.public_control()
        finally:
            pause('Release')
        status,data,_,headers = transfer.result(timeout=8)
        saved = p.fixture/'received-transports/reader-prefix.bin'
        assert not saved.exists()
        saved.write_bytes(data)
        p.check('Only the already authorized prefix crossed TCP',status==200 and 0<len(data)<=65536
            and data==self.initial['a'][:len(data)] and headers.get('ClientReadAborted')=='true',
            Status=status,Bytes=len(data),SHA256=p.digest(data),ExpectedSHA256=p.digest(self.initial['a'][:len(data)]),
            Artifact=saved.relative_to(p.fixture).as_posix(),ReadAborted=headers.get('ClientReadAborted')=='true')
        state = pause('State')
        p.check('Real provider pause released normally',state['Released'] and not state['TimedOut'] and not state['Paused'])
        self.finished(a,active,'DeleteProfile')
        self.after(a,'DeleteProfile')
        self.refused('Unused offer revoked with profile','LiveStreams/Open','a','POST',unused)
        self.exact(self.b)

    def public_control(self):
        p = self.p
        status,data,_,_ = p.request('Videos/'+self.item['public']+'/stream.mp4?Static=true',self.tokens['b'])
        p.check('Ordinary library remains byte-exact',status==200 and data==self.initial['public'],
            Status=status,Bytes=len(data),SHA256=p.digest(data))

    def controls(self):
        p = self.p
        assert len(self.initial['a'])>131072
        self.public_control()
        public = self.open('public')
        self.exact(public)
        self.close(public)
        self.b = self.open('b',negative=True)
        self.positive(self.b)
        first = self.open('a',negative=True)
        self.positive(first)
        self.close(first)
        self.after(first,'Close')
        with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
            for verb in STOP_ROUTES:
                self.stop(pool,self.open('a'),verb)
                self.stop(pool,self.open('public'),verb)
            self.revoke(pool)
        self.info(self.b)
        self.close(self.b)
        self.after(self.b,'Close')
        self.public_control()
        public = self.open('public')
        self.exact(public)
        self.close(public)
        deadline = time.monotonic()+12
        while True:
            gate = p.call('FollowUpB/LiveGate')
            rows = self.ledger()
            if gate['ActiveConsumers']==0 and all(x['State']=='Purged' for x in rows): break
            if time.monotonic()>=deadline: break
            time.sleep(.1)
        p.check('No outstanding live leases or conversions',gate['ActiveConsumers']==0 and len(rows)>=10
            and all(x['State']=='Purged' for x in rows),ActiveConsumers=gate['ActiveConsumers'],
            LedgerCount=len(rows),Unpurged=sum(x['State']!='Purged' for x in rows))
        provider = p.call('FollowUpB/LiveFixture')
        for item in ('a','b','public'):
            opens = provider['ProviderOpenCalls'].get(self.item[item],0)
            closes = provider['ProviderCloseCalls'].get(self.item[item],0)
            p.check('Native provider actually opened and closed',opens==closes and opens==dict(a=4,b=1,public=4)[item],
                Item=item,Opens=opens,Closes=closes)
