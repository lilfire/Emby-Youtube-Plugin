"""Follow actual native HTTP routes on Publisher-created synthetic media."""
import concurrent.futures
import csv
import json
import pathlib
import re
import subprocess
import time
import uuid
from urllib.parse import urlencode, urljoin, urlsplit, parse_qsl
from NativeProviders import PROFILE, OPTIONS

HERE = pathlib.Path(__file__).resolve().parent
ROUTES = HERE.parent/'ROUTES.csv'
CONTROLS = ['NativeRoutes.py','NativeProviders.py','../ROUTES.csv']
MARKER = 'FixtureBlueCaption'
CUES = ('1\n00:00:00,000 --> 00:00:02,000\n'+MARKER+'\n\n2\n00:00:03,000 --> 00:00:05,000\nEndOfCue\n').encode()
ENTITY = {'etag','content-range','content-disposition','last-modified','accept-ranges','location','content-location'}

def prepare(p,owner,source,session):
    if owner=='a':
        # The normal source has no subtitle track. Exercise actual registered
        # native subtitle playlists too, using a timed in-container track.
        args = ['-hide_banner','-loglevel','error','-f','lavfi','-i','color=c=blue:s=160x90:r=25:d=8',
            '-f','lavfi','-i','anullsrc=r=44100:cl=stereo','-f','srt','-i','pipe:0','-map','0:v','-map','1:a',
            '-map','2:s','-t','8','-c:v','libx264','-threads','2','-g','50','-pix_fmt','yuv420p','-c:a','aac',
            '-c:s','mov_text','-metadata:s:s:0','language=eng','-y',source]
        if p.a.platform=='Linux':
            assert source == '/config/d-native-media/a/PrivateNativeVideo_a_client.mp4'
            p.docker('exec','-i',p.a.container,'/bin/ffmpeg',*args,data=CUES)
        else:
            assert pathlib.Path(source).resolve()==p.fixture/'media/native-client/a/PrivateNativeVideo_a_client.mp4'
            subprocess.run([str(p.fixture/'server/system/ffmpeg.exe'),*args],input=CUES,check=True,timeout=30)
        options = p.call('System/Configuration/encoding')
        options['EncodingThreadCount'] = 2
        p.call('System/Configuration/encoding',method='POST',body=options)
    p.call('Sessions/Capabilities/Full',p.users[owner]['Token'],'POST',dict(Id=session,PlayableMediaTypes=['Video'],DeviceProfile=PROFILE))

def children(base,route,body):
    refs = []
    for line in body.decode('utf-8').splitlines():
        values = [line] if line and not line.startswith('#') else re.findall('URI="([^"]+)"',line)
        for value in values:
            url = urljoin(base+route,value)
            assert url.startswith(base)
            assert not any(k.lower() in ('api_key','x-emby-token') for k,_ in parse_qsl(urlsplit(url).query))
            refs.append(url[len(base):])
    return refs

def local_file(p,path,token,method='GET',extra=None):
    if p.a.platform=='Windows': return p.request(path,token,method=method,headers=extra)
    # Emby's raw-file route is local-only. Use native TCP on the isolated
    # container's loopback. Keep the request off argv and out of all logs.
    import http.client
    from docker_control import command
    headers = {'Host':'127.0.0.1:18180','Connection':'close'}
    if token: headers['X-Emby-Token']=token
    if extra: headers.update(extra)
    lines = [method+' /emby/'+path+' HTTP/1.1']+[key+': '+value for key,value in headers.items()]
    assert all('\r' not in v and '\n' not in v for v in lines)
    with subprocess.Popen(command(['exec','-i',p.a.container,'/bin/nc','-w','20','127.0.0.1','18180']),
            stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL) as process:
        class ResponseSocket:
            def makefile(self,*args): return process.stdout
        try:
            process.stdin.write(('\r\n'.join(lines)+'\r\n\r\n').encode())
            process.stdin.flush()
            with http.client.HTTPResponse(ResponseSocket(),method=method) as response:
                response.begin()
                assert response.length is not None or response.chunked
                result = (response.status,response.read(),None,dict(response.headers))
            process.stdin.close()
            assert process.wait(timeout=22)==0
            return result
        finally:
            if process.poll() is None:
                process.terminate()
                process.wait(timeout=5)

def raw_aliases(p,path):
    yield 'canonical',str(path)
    sep = '/' if p.a.platform=='Linux' else '\\'
    yield 'dot',str(path.parent)+sep+'.'+sep+path.name
    if p.a.platform=='Windows':
        import ctypes
        yield 'extended','\\\\?\\'+str(path)
        buffer = ctypes.create_unicode_buffer(32768)
        assert 0<ctypes.windll.kernel32.GetShortPathNameW(str(path),buffer,len(buffer))<len(buffer)
        if buffer.value.casefold()!=str(path).casefold(): yield 'short',buffer.value

def denied(status,data,headers,p,verb):
    names = [k for k in headers if k.lower() in ENTITY]
    media = any(k.lower()=='content-type' and (v.lower().startswith(('video/','audio/')) or 'mpegurl' in v.lower()) for k,v in headers.items())
    body = data.lower()
    leaked = len(data)>1024 or any(x in body for x in (b'#extm3u',b'ftyp',b'pythls_',b'pyt-live-',b'pyt-open-',
        b'youtube-personal',b'dnativea001',b'privatenativevideo',b'personalhlsreference',b'mediasources',b'transcodingurl',
        b'playSessionId'.lower(),b'webvtt',MARKER.lower().encode(),p.published['a']['VideoGuid'].lower().encode(),
        p.users['a']['Id'].lower().encode(),p.users['a']['Token'].lower().encode()))
    return status in (401,403,404) and not any([leaked,media,names]) and (not data if verb=='HEAD' else True)

def run(p):
    suite = Routes(p)
    suite.controls()

class Routes:
    def __init__(self,p):
        self.p = p
        self.id = str(p.published['a']['VideoId'])
        self.guid = p.published['a']['VideoGuid']
        self.token = dict(a=p.users['a']['Token'],b=p.users['b']['Token'],anonymous=None,serverkey=p.admin,
            forged=p.users['b']['Token'],retired=p.users['a']['Token'])
        self.user = p.users['a']['Id']
        self.source = p.file_read(p.published['a']['VideoPath'])
        self.public = next(x for x in p.state['Libraries'] if x['Owner']=='a')
        self.stale = []
        self.covered = set()
        self.declared = {(x['Route'],x['Verbs']) for x in csv.DictReader(ROUTES.open(encoding='utf-8-sig'))}
        self.artifacts = p.fixture/'received-routes'
        self.artifacts.mkdir(exist_ok=False)
        self.media_id = None
        self.cookies = []

    def note(self,label,passed,**info):
        self.p.rows.append(dict(Label=label,Pass=bool(passed),**info))

    def fetch(self,target,actor,verb='GET',body=None,headers=None):
        if actor=='forged':
            target+=('&' if '?' in target else '?')+urlencode(dict(UserId=self.user,DeviceId='d-native-a'))
        if target.startswith('Items/File?'):
            return local_file(self.p,target,self.token[actor],verb,headers)
        return self.p.request(target,self.token[actor],verb,body,headers)

    def negative(self,route,target,verb,actor,case,body=None,headers=None):
        status,payload,_,fields = self.fetch(target,actor,verb,body,headers)
        verdict = denied(status,payload,fields,self.p,verb)
        self.note('Private denial',verdict,Route=route,Verb=verb,Actor=actor,Case=case,Status=status,
            Bytes=len(payload),EntityHeaders=[k for k in fields if k.lower() in ENTITY],
            BodySHA256=self.p.digest(payload))

    def probe(self,route,target,case,verb='GET',body=None,headers=None):
        assert (route,verb) in self.declared, (route,verb)
        self.covered.add((route,verb))
        status,content,result,fields = self.fetch(target,'a',verb,body,headers)
        meta = dict(Route=route,Verb=verb,Actor='a',Case=case,Status=status,Bytes=len(content),
            ContentType=fields.get('Content-Type'),ContentLength=fields.get('Content-Length'),
            EntityHeaders=[k for k in fields if k.lower() in ENTITY])
        self.stale.append((route,target,verb,case,body,headers))
        for actor in ('b','anonymous','serverkey','forged'):
            self.negative(route,target,verb,actor,case,body,headers)
        if verb=='GET':
            for field,value in [('UserId',self.p.users['b']['Id']),('DeviceId','different-device')]:
                conflict = re.sub(r'(?i)([?&])'+field+'=[^&]*',r'\1',target).rstrip('?&')
                conflict += ('&' if '?' in conflict else '?')+urlencode({field:value})
                self.negative(route,conflict,verb,'a',case+'-conflict-'+field,body,headers)
        if verb!='HEAD' and route!='/Items/File':
            for actor in ('a','b','anonymous','serverkey'):
                code,payload,_,option = self.fetch(target,actor,'OPTIONS')
                self.note('Native OPTIONS',code in (200,204,401,403,404,405) and not payload
                    and not any(k.lower() in ENTITY for k in option) and not option.get('Content-Type','').startswith(('audio/','video/')),
                    Route=route,Case=case,Verb='OPTIONS',Actor=actor,Status=code,Bytes=len(payload))
        return status,content,result,fields,meta

    def head(self,route,target,case,expected=None):
        code,data,_,fields,meta = self.probe(route,target,case,'HEAD')
        self.note('Owner HEAD',code==200 and not data and (expected is None or int(fields.get('Content-Length','-1'))==expected),
            ExpectedLength=expected,**meta)

    def original(self,route,target,case):
        code,data,_,fields,meta = self.probe(route,target,case)
        self.note('Owner exact original',code==200 and data==self.source,ExpectedSHA256=self.p.digest(self.source),
            SHA256=self.p.digest(data),**meta)
        if (route,'HEAD') in self.declared:
            self.head(route,target,case,len(self.source))

    def discovery(self):
        for verb in ('GET','POST'):
            body = dict(UserId=self.user,AutoOpenLiveStream=False,**OPTIONS) if verb=='POST' else None
            route = '/Items/{Id}/PlaybackInfo'
            target = 'Items/'+self.id+'/PlaybackInfo'+('?UserId='+self.user if verb=='GET' else '')
            code,data,result,fields,meta = self.probe(route,target,'discovery',verb,body)
            sources = (result or {}).get('MediaSources') or []
            authorized = [x for x in sources if x.get('Path')==self.p.published['a']['VideoPath'] and x.get('Id')]
            self.note('Owner native discovery',code==200 and len(authorized)==len(sources)==1,
                SourceCount=len(sources),MatchedCount=len(authorized),**meta)
            if authorized:
                self.media_id = authorized[0]['Id']
                self.original('/Videos/{Id}/stream.{Container}','Videos/'+self.id+'/stream.mp4?'+urlencode(
                    dict(Static='true',MediaSourceId=self.media_id)), 'discovered-'+verb)
        assert self.media_id

    def basics(self):
        for family in ('Audio','Videos'):
            for suffix,address in (('stream.{Container}','stream.mp4?Static=true'),('stream','stream?Static=true'),
                                    ('{StreamFileName}','original'),('{StreamFileName}','original.mp4')):
                route = '/'+family+'/{Id}/'+suffix
                for kind,item in [('numeric',self.id),('guid',self.guid)]:
                    self.original(route,family+'/'+item+'/'+address,kind+'-'+address.split('?')[0])
            for false_selector,value in [('MediaSourceId','mediasource_'+str(self.p.published['b']['VideoId'])),
                    ('UserId',self.p.users['b']['Id']),('LiveStreamId',uuid.uuid4().hex)]:
                target=family+'/'+self.id+'/stream.mp4?Static=true&'+urlencode({false_selector:value})
                self.negative('/'+family+'/{Id}/stream.{Container}',target,'GET','a','other-'+false_selector)
        for kind,item in [('numeric',self.id),('guid',self.guid)]:
            self.original('/Items/{Id}/Download','Items/'+item+'/Download',kind)
        for suffix,path in [('universal','universal?Container=mp3&AudioCodec=mp3'),('universal.{Container}','universal.mp3?AudioCodec=mp3')]:
            target = 'Audio/'+self.id+'/'+path
            route = '/Audio/{Id}/'+suffix
            code,data,_,_,meta = self.probe(route,target,'universal')
            decoded = self.p.decode_transport(data,len(self.p.rows)) if code==200 else None
            self.note('Owner universal audio',decoded and decoded['Decoded'] and [x['Codec'] for x in decoded['Streams']]==['mp3'],
                      DecodedResponse=decoded,**meta)
            self.head(route,target,'universal')
            self.negative(route,target+'&UserId='+self.p.users['b']['Id'],'GET','a','other-UserId')

    def raw_file(self):
        p = self.p
        source = (pathlib.PurePosixPath if p.a.platform=='Linux' else pathlib.Path)(p.published['a']['VideoPath'])
        path = 'Items/File?'
        for variant,filename in raw_aliases(p,source):
            self.original('/Items/File',path+urlencode(dict(Id=filename)),variant)
        canonical = path+urlencode(dict(Id=str(source)))
        code,buf,_,fields,meta=self.probe('/Items/File',canonical,'suffix',headers={'Range':'bytes=-128'})
        self.note('Raw original suffix',code==206 and buf==self.source[-128:] and fields.get('Content-Range')==
            'bytes '+str(len(self.source)-128)+'-'+str(len(self.source)-1)+'/'+str(len(self.source)),
            SHA256=p.digest(buf),ExpectedSHA256=p.digest(self.source[-128:]),ContentRange=fields.get('Content-Range'),**meta)
        if p.a.platform=='Linux':
            code,data,_,fields = p.request(canonical,self.token['a'])
            self.note('Linux local-only file route refuses nonlocal origin',denied(code,data,fields,p,'GET'),Status=code,Bytes=len(data))

    def playlist(self,family,kind,target,case,head=True):
        route = '/'+family+'/{Id}/'+kind+'.m3u8'
        status,data,_,headers,meta = self.probe(route,target,case)
        links = children(self.p.base,target,data) if status==200 and data.startswith(b'#EXTM3U') else []
        self.note('Owner HLS playlist',links and all('PersonalHlsReference=' in s for s in links)
            and 'no-store' in headers.get('Cache-Control','') and self.token['a'].encode() not in data,
            References=len(links),**meta)
        if (route,'HEAD') in self.declared and head:
            self.head(route,target,case)
        return links

    def segment(self,family,route,link,case,text=False):
        p = self.p
        code,data,_,headers,meta = self.probe(route,link,case)
        artifact = self.artifacts/(str(len(p.rows))+('.vtt' if text else '.bin'))
        artifact.write_bytes(data if code==200 else b'')
        ok = code==200 and data and 'no-store' in headers.get('Cache-Control','')
        if text: ok = ok and data.startswith(b'WEBVTT') and MARKER.encode() in data and b'EndOfCue' in data
        self.note('Owner HLS segment',ok,Artifact=artifact.relative_to(p.fixture).as_posix(),
            SHA256=p.digest(data),Caption=text,**meta)
        if (route,'HEAD') in self.declared:
            self.head(route,link,case,len(data))
        stripped = re.sub(r'([?&])PersonalHlsReference=[^&]*', r'\1', link).rstrip('?&')
        self.negative(route,stripped,'GET','a',case+'-no-reference')
        self.negative(route,link+'&AudioBitrate=17','GET','a',case+'-changed-query')
        return data,artifact.relative_to(p.fixture).as_posix()

    def captions(self,session=None):
        kind='live_subtitles' if session else 'subtitles'
        params=dict(CurrentSubtitleStreamIndex=2,MediaSourceId=self.media_id,ManifestSubtitles='vtt')
        if session: params['PlaySessionId']=session
        base='Videos/'+self.id+'/'+kind+'.m3u8?'
        target = base+urlencode(params)
        links = self.playlist('Videos',kind,target,kind)
        if links:
            route = '/Videos/{Id}/hls1/{PlaylistId}/{SegmentId}.{SegmentContainer}'
            self.segment('Videos',route,links[0],kind,True)
        invalid = dict(params,PlaySessionId=uuid.uuid4().hex) if session else dict(params,CurrentSubtitleStreamIndex=0)
        self.negative('/Videos/{Id}/'+kind+'.m3u8',base+urlencode(invalid),'GET','a','wrong-session' if session else 'not-a-caption')

    def hls(self,family,container,live_hls):
        p = self.p
        kind = 'live' if live_hls else 'master'
        tag = family+'-'+kind+'-'+container
        query = dict(AudioCodec='aac',SegmentContainer=container,SegmentLength=3)
        if family=='Videos': query['VideoCodec']='h264'
        if live_hls: query['PlaySessionId']=uuid.uuid4().hex
        links = self.playlist(family,kind,family+'/'+self.id+'/'+kind+'.m3u8?'+urlencode(query),tag)
        if not links: return
        if not live_hls:
            links = self.playlist(family,'main',links[0],tag)
        if not links: return
        route='/'+family+'/{Id}/'+('hls' if live_hls else 'hls1')+'/{PlaylistId}/{SegmentId}.{SegmentContainer}'
        # Ask for the last fragment before init, concurrently with the other
        # references. This used to wait forever for a missing native callback.
        if not live_hls:
            requests=list(reversed(links))
            with concurrent.futures.ThreadPoolExecutor(max_workers=len(requests)) as pool:
                pending=[pool.submit(self.fetch,target,'a') for target in requests]
                outcome = [future.result(timeout=30) for future in pending]
            self.note('Concurrent out-of-order adaptive fetch',len(outcome)>=3 and all(x[0]==200 and x[1] for x in outcome),
                Case=tag,Responses=len(outcome),StatusCodes=[x[0] for x in outcome],
                ReverseOrderSHA256=[p.digest(x[1]) for x in outcome])
        parts=[]
        for index,url in enumerate(links):
            assert ('/hls/' if live_hls else '/hls1/') in url
            parts.append(self.segment(family,route,url,tag+'-'+str(index)))
        merged = b''.join(part[0] for part in parts)
        decoded = p.decode_transport(merged,'joined-'+str(len(p.rows))) if merged else None
        expected = ['aac','h264'] if family=='Videos' else ['aac']
        shape = container=='ts' or (parts[0][0][4:8]==b'ftyp' and b'moov' in parts[0][0] and all(
            b'moof' in x[0] and b'mdat' in x[0] for x in parts[1:]))
        self.note('Decoded full HLS rendition',decoded and decoded['Decoded'] and shape and
            sorted(v['Codec'] for v in decoded['Streams'])==expected,Case=tag,DecodedResponse=decoded,
            ExpectedCodecs=expected,FragmentStructure=shape,Parts=[x[1] for x in parts])
        if live_hls and family=='Videos' and container=='mp4':
            self.captions(query['PlaySessionId'])

    def surviving(self):
        for kind,id,source in [('b',self.p.published['b']['VideoId'],self.p.file_read(self.p.published['b']['VideoPath'])),
                               ('public',self.public['VideoId'],self.source)]:
            status,data,_,_=self.fetch('Videos/'+str(id)+'/stream.mp4?Static=true','b')
            self.note('Surviving original control',status==200 and data==source,Item=kind,Status=status,
                SHA256=self.p.digest(data),Bytes=len(data))

    def controls(self):
        p = self.p
        self.discovery()
        self.basics()
        self.raw_file()
        self.surviving()
        self.captions()
        for container in ('mp4','ts'):
            for family in ('Videos','Audio'):
                for live_hls in (False,True):
                    self.hls(family,container,live_hls)
        active = p.call('YouTubePlugin/MyProfile',self.token['a'])
        deleted = p.call('YouTubePlugin/MyProfile/Delete',self.token['a'],'POST',dict(ExpectedRevision=active['Revision']))
        p.check('Production profile retired with issued references outstanding',deleted['State']=='Deleted')
        for route,target,verb,case,body,headers in self.stale:
            self.negative(route,target,verb,'retired',case,body,headers)
        self.surviving()
        stop = {('/Videos/ActiveEncodings','DELETE'),('/Videos/ActiveEncodings/Delete','POST')}
        self.note('Declared route coverage excluding provider stop controls',len(self.declared)==38 and self.covered==self.declared-stop,
            Covered=len(self.covered),Remaining=sorted(self.declared-self.covered))
        failed = sum(not x['Pass'] for x in p.rows)
        assert not failed, f'{failed} native route controls failed'
