"""Measure real native clients on Windows against each isolated Emby runtime."""
import json
import re
from pathlib import Path
import subprocess
import sys
from urllib.parse import urlencode, urljoin, urlsplit, parse_qs,parse_qsl

HERE = Path(__file__).resolve().parent
WINDOWS = 'WindowsPlayer/bin/Release/net8.0-windows/WindowsPlayer.dll'
CONTROLS = ['ClientPlayback.py','VlcClient.py','WindowsPlayer/WindowsPlayer.csproj','WindowsPlayer/Program.cs',WINDOWS]
PLAYERS = {'VLC':[sys.executable, str(HERE/'VlcClient.py')], 'Windows MediaPlayer':['dotnet',str(HERE/WINDOWS)]}
STATIC = 'Videos/{id}/stream.mp4?Static=true'
HLS = 'Videos/{id}/master.m3u8?VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts'
CODECS = {
    'MPEG4': ('Videos/{id}/stream.mp4?Static=false&VideoCodec=mpeg4&AudioCodec=aac&VideoBitrate=2000000&AudioBitrate=128000',['mpeg4','aac']),
    'WebM': ('Videos/{id}/stream.webm?Static=false&VideoCodec=vp8&AudioCodec=vorbis&VideoBitrate=1000000&AudioBitrate=96000',['vp8','vorbis']),
    'MP3': ('Audio/{id}/universal?Container=mp3&AudioCodec=mp3&UserId={user}',['mp3']),
    'FLAC': ('Audio/{id}/stream.flac?Static=false&AudioCodec=flac&AudioBitrate=320000',['flac']),
}

def run(probe):
    a, b = (probe.users[k] for k in ('a','b'))
    published = {k:str(probe.published[k]['VideoId']) for k in ('a','b')}
    published['public'] = str(next(x for x in probe.state['Libraries'] if x['Owner']=='a')['VideoId'])
    tokens = {'a':a['Token'],'b':b['Token'],'anonymous':None,'retired':a['Token']}
    issued = []
    assert len(set(published.values())) == 3 and a['Hash'] != b['Hash']
    def record(label, condition, **details):
        probe.rows.append(dict(Label=label,Pass=bool(condition),**details))

    def play(engine, item, actor, route='Direct', color=None, seek=False):
        template = STATIC if route=='Direct' else HLS if route=='HLS' else CODECS[route][0]
        url = probe.base + template.format(id=published[item],user=a['Id'])
        if tokens[actor]:
            url += '&'+urlencode({'api_key':tokens[actor]})
        status,body,_,headers = probe.request(url[len(probe.base):],None)
        validators = any(k.lower() in ('etag','content-range','content-disposition','last-modified','accept-ranges') for k in headers)
        hls_steps = []
        current, content = url, body
        while route == 'HLS' and content.startswith(b'#EXTM3U') and len(hls_steps)<3:
            child_uri = next(x for x in content.decode().splitlines() if x and not x.startswith('#'))
            current = urljoin(current,child_uri)
            assert current.startswith(probe.base)
            keys = parse_qs(urlsplit(current).query)
            assert keys.get('api_key') == [tokens['a']] and keys.get('PersonalHlsReference')
            issued.append(current[len(probe.base):])
            stripped = current.split('?')[0][len(probe.base):]+'?'+urlencode([(k,v) for k,v in
                parse_qsl(urlsplit(current).query) if k.lower()!='api_key'])
            for name, target, credential in [('anonymous',stripped,None),('foreign',stripped,tokens['b']),
                                               ('conflict',issued[-1],tokens['b'])]:
                denial, refused, _, fields = probe.request(target,credential)
                record('Query HLS child rejects missing or conflicting identity',denial in (401,403,404)
                    and not refused.startswith(b'#EXTM3U') and len(refused)<1024
                    and not any(k.lower() in ('etag','content-range','last-modified','accept-ranges','content-disposition') for k in fields),
                    Actor=name,Status=denial,Depth=len(hls_steps)+1)
            code,content,_,_ = probe.request(current[len(probe.base):],None)
            hls_steps.append(dict(OwnerQuery='api_key' in keys,Protected='PersonalHlsReference' in keys,
                                  Status=code,Playlist=content.startswith(b'#EXTM3U'),Bytes=len(content)))
        gate = probe.call('FollowUpB/LiveGate')
        try:
            child = subprocess.run(PLAYERS[engine], input=json.dumps(dict(Url=url,Seek=seek)).encode(),
                capture_output=True,timeout=25)
            result = json.loads(child.stdout) if child.returncode==0 else dict(Exit=child.returncode)
            if engine == 'VLC':
                result['ClientDiagnostics'] = [s for s in ['401 Unauthorized','403 Forbidden','404 Not Found',
                    'HTTP error','cannot open','cannot access','connection failed','no suitable',
                    'cannot peek','adaptive demux error','adaptive demux warning','adaptive demux debug',
                    'cannot read','cannot seek','no data'] if s.encode() in child.stderr]
                if route=='HLS' and color and not result.get('Frames'):
                    # Allow-list only protocol structure. Never log full player diagnostics.
                    grammar = r'(?i)(?:\b(?:HEAD|GET|HTTP|POST|range|adaptive|error|warning|failed|404|200|206|401|403|Connection|emby|videos|audio|master|main|hls1|ts|m3u8|api_key|personalhlsreference|segmentcontainer|audiocodec|videocodec|playsessionid|deviceid)\b|[/&?=])'
                    result['Structure'] = [''.join(re.findall(grammar,x)) for x in child.stderr.decode(errors='ignore').splitlines()
                        if 'http://' in x or 'GET ' in x or '404 ' in x or 'Range:' in x or 'HEAD ' in x][-25:]
                    result['GateBefore'] = gate
                    result['GateAfter'] = probe.call('FollowUpB/LiveGate')
        except subprocess.TimeoutExpired:
            result = dict(Timeout=True)
        except (ValueError,UnicodeError):
            result = dict(InvalidOutput=True)
        ok = result.get('Engine') == engine
        if ok:
            if color:
                ok = status==200 and result['Colors'].get(color,0) >= 4
                if not seek:
                    ok = ok and result['DisplaySpanMs'] >= 600 and result['Frames'] >= 15
                ok = ok and not result['Colors'].get('blue' if color=='red' else 'red')
                if seek:
                    ok = ok and result['ProgressMs'] >= 4200 and 200 <= (result['BeforeSeekMs'] or 0) <= 1800
                    ok = ok and 0 < result['SeekElapsedMs'] < 2500 and result.get('FramesAfterSeek',result.get('SamplesAfterSeek',0)) >= 3
            else:
                ok = status in (401,403,404) and not validators and not body.startswith(b'#EXTM3U') and len(body)<1024
                ok = ok and not result['Colors'] and result['ProgressMs']==0 and result['LengthMs']==0 and (
                    any(s in result.get('States',[]) for s in (6,7)) or 'Failed' in result.get('Events',[]))
        record('Native client playback',ok,Client=engine,Item=item,Actor=actor,Route=route,ExpectedColor=color,Seek=seek,Result=result,
               HTTPStatus=status,Validators=validators,HTTPBytes=len(body),HlsSteps=hls_steps)

    for engine in PLAYERS:
        play(engine,'a','a',color='blue',seek=True)
        play(engine,'a','b')
        play(engine,'a','anonymous')
    for name,(route,expected) in CODECS.items():
        path = route.format(id=published['a'],user=a['Id'])
        for actor in ('a','b','anonymous'):
            status,body,_,headers = probe.request(path,tokens[actor])
            entity = [key for key in headers if key.lower() in ('etag','content-range','last-modified','accept-ranges','content-disposition')]
            decoded = probe.decode_transport(body,len(probe.rows)) if status==200 and body else None
            ok = (status==200 and decoded and decoded['Decoded'] and sorted(x['Codec'] for x in decoded['Streams']) == sorted(expected)
                if actor=='a' else status in (401,403,404) and not entity and not body.startswith(b'#EXTM3U') and len(body)<1024)
            record('Native codec transport',ok,Route=name,Actor=actor,ExpectedCodecs=expected,Status=status,
                   DecodedResponse=decoded,Bytes=len(body),EntityHeaders=entity)
    for route in ('MPEG4','WebM','HLS'):
        play('VLC','a','a',route,color='blue')
    url = probe.base+HLS.format(id=published['a'])
    for depth in (1,2):
        status,playlist,_,fields = probe.request(url[len(probe.base):],tokens['a'],headers={'Accept-Encoding':'gzip, deflate, br'})
        probe.check('Private HLS playlist remains readable with compression negotiation',
            status==200 and playlist.startswith(b'#EXTM3U') and fields.get('Content-Encoding','identity')=='identity'
            and 'no-store' in fields.get('Cache-Control',''),Status=status,Depth=depth,Bytes=len(playlist),
            Encoding=fields.get('Content-Encoding','identity'),CacheControl=fields.get('Cache-Control',''))
        links = [urljoin(url,x) for x in playlist.decode().splitlines() if x and not x.startswith('#')]
        probe.check('Header authentication stays out of HLS URIs',bool(links) and tokens['a'].encode() not in playlist
            and all(u.startswith(probe.base) and 'PersonalHlsReference=' in u
                and not {'api_key','x-emby-token'} & {k.lower() for k in parse_qs(urlsplit(u).query)} for u in links),
            Depth=depth,Links=len(links))
        url = links[0]
    view = probe.call('YouTubePlugin/MyProfile',a['Token'])
    deleted = probe.call('YouTubePlugin/MyProfile/Delete',a['Token'],'POST',{'ExpectedRevision':view['Revision']})
    probe.check('Profile deleted before retrying identical player URIs',deleted['State']=='Deleted')
    for depth,target in enumerate(issued,1):
        status,body,_,fields = probe.request(target,None)
        probe.check('Issued query HLS link is denied after deletion',status in (401,403,404)
            and not body.startswith(b'#EXTM3U') and len(body)<1024
            and not any(k.lower() in ('etag','content-range','last-modified','accept-ranges','content-disposition') for k in fields),
            Status=status,Depth=depth)
    for route in ('MPEG4','WebM','HLS'):
        play('VLC','a','retired',route)
    for engine in PLAYERS:
        play(engine,'a','retired')
        play(engine,'b','b',color='red',seek=True)
        play(engine,'public','b',color='blue',seek=True)
    for item,owner in (('b','b'),('public','a')):
        status,body,_,_ = probe.request(STATIC.format(id=published[item]),tokens['b'])
        probe.check('Surviving exact owner or ordinary source',status==200 and probe.digest(body)==probe.users[owner]['Hash'],
                    Item=item,Status=status,Bytes=len(body),SHA256=probe.digest(body))
    failed = sum(not row['Pass'] for row in probe.rows)
    assert not failed, f'{failed} client or codec observations failed'
