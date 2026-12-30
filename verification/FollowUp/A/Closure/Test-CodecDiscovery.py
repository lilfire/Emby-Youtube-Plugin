"""Distinct native stream metadata proves aggregate source filtering."""
import importlib.util,pathlib,json,time
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('codec_discovery',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
def strings(value):
    if isinstance(value,str):return {value.lower()}
    if isinstance(value,dict):return set().union(*(strings(x) for x in value.values())) if value else set()
    if isinstance(value,list):return set().union(*(strings(x) for x in value)) if value else set()
    return set()
def follow(subjects):
    n.EVIDENCE['CodecRunnerSHA256']=m.digest(pathlib.Path(__file__))
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])['Items'][0]['Id']
    time.sleep(2)
    for owner,item in [('a',subjects['a']['Video']),('b',subjects['b']['Video']),('p',public)]:
        result=n.call('PersonalChannelsFixture/DiscoveryStreams',dict(ItemId=int(item)))
        n.check(owner+' actual stream metadata stored and read back',result['Saved'] and len(result['Readback']['Streams'])==3,Readback=result['Readback'])
    codes={
        'VideoCodecs':dict(a='h264',b='hevc',p='vp9'),
        'AudioCodecs':dict(a='aac',b='opus',p='vorbis'),
        'SubtitleCodecs':dict(a='srt',b='ass',p='webvtt'),
        'AudioLayouts':dict(a='stereo',b='5.1',p='mono'),
        'StreamLanguages':dict(a='eng',b='nor',p='jpn'),
        'ExtendedVideoTypes':dict(a='hdr10',b='dolbyvision',p='hyperloggamma')
    }
    n.EVIDENCE['CodecResponses']=rows=[]
    for phase in ('Active','Deleted','Restarted'):
        if phase=='Deleted':n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=subjects['a']['Profile']['Revision']),token=subjects['a']['Token'])
        if phase=='Restarted':
            n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates();n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        for actor,s in subjects.items():
            visible={'p'}|({actor} if actor=='b' or phase=='Active' else set())
            for route,by_owner in codes.items():
                expected={by_owner[x] for x in visible};forbidden={by_owner[x] for x in {'a','b','p'}-visible}
                for claim in subjects.values():
                    path=f"{route}?UserId={claim['Id']}&Recursive=true&Limit=100&EnableTotalRecordCount=true&StreamType=Audio"
                    code,raw,_=n.request(path,token=s['Token']);body=json.loads(raw) if code==200 else {}
                    rows.append(dict(Phase=phase,Actor=actor,Claim=claim['Owner'],Route=route,Status=code,Result=body))
                    values=strings(body)
                    items=body.get('Items',[]) if isinstance(body,dict) else body
                    n.check(phase+' '+actor+' '+route+' exact distinct source values claimed '+claim['Owner'],code==200 and expected.issubset(values) and not forbidden.intersection(values) and len(items)==len(expected),Status=code,Expected=sorted(expected),Result=body)
                    if isinstance(body,dict):n.check(phase+' '+actor+' '+route+' native total',body.get('TotalRecordCount')==len(expected),Total=body.get('TotalRecordCount'))
    n.EVIDENCE['DistinctCodecSourcesVerified']=True
    n.EVIDENCE['Scope']='Actual native MediaStreams2 metadata, SQL aggregates, distinct private A/B and public video/audio/subtitle codecs, layouts and languages; authenticated subject overrides, profile deletion and restart. Deliberately metadata-only fixtures, not decoder or playback proofs.'
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
