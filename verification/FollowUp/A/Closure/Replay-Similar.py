"""Replay the existing seven-alias native Similar contract on the frozen DLL."""
import pathlib,importlib.util,hashlib,json
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('similar_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
origin=n.REPO/'verification/FollowUp/NextFive/Test-Native.py'
spec=importlib.util.spec_from_file_location('similar_previous',origin)
previous=importlib.util.module_from_spec(spec);spec.loader.exec_module(previous)
previous.n=n;previous.LOAD_SECONDS=0
n.NAME='emby-youtube-a-similar-20261016';n.RELAY=n.NAME+'-http';n.PORT=18135;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/'
n.EVIDENCE['SimilarHarnessSHA256']=m.digest(origin)
n.EVIDENCE['SimilarRunnerSHA256']=m.digest(pathlib.Path(__file__))
def follow(subjects):
    previous.follow(subjects)
    n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates();n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
    b=subjects['b'];a=subjects['a']
    body=n.call(f"Users/{b['Id']}/Items/{b['Video']}",token=b['Token'])
    n.check('Restarted independent B source positive',body['Id']==b['Video'])
    code,raw,headers=n.request(f"Users/{a['Id']}/Items/{a['Video']}",token=a['Token'])
    n.check('Restarted retired A source denied',code==404 and raw==b'Item not found.' and not any(h.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges') for h in headers),Status=code)
    items=n.call(f"Items?Recursive=true&IncludeItemTypes=Movie&SearchTerm=NextFive_b_&Limit=2",token=b['Token'])['Items']
    seed=items[0]['Id']
    for alias in ('Items','Movies','Shows','Trailers','Albums','Artists','Games'):
        body=n.call(f"{alias}/{seed}/Similar?UserId={b['Id']}&Limit=2",token=b['Token'])
        n.check('Restarted '+alias+' meaningful B owner/public Similar',len(body['Items'])==2 and body['TotalRecordCount']==2 and all(not i['Name'].startswith('NextFive_a_') for i in body['Items']))
        code,raw,headers=n.request(f"{alias}/{seed}/Similar?UserId={a['Id']}&Limit=2",token=a['Token'])
        n.check('Restarted '+alias+' foreign seed denied',code==404 and b'NextFive_' not in raw and not any(h.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges') for h in headers),Status=code)
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
