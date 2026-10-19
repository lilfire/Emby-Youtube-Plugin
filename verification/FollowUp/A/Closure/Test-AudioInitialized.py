"""Audio controls after a meaningful public native playlist infrastructure control.

Does not retry a failed create. General cold native Audio availability is separate.
"""
import importlib.util,pathlib,os,time
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('initialized_audio',HERE/'Test-PlaylistBoundaries.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
os.environ['A_CLOSURE_PLAYLIST_AUDIO_ONLY']='1'
original=n.FOLLOW_UP

def follow(subjects):
    a=subjects['a']
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=a['Token'])['Items'][0]['Id']
    pid=n.call('Playlists',dict(Name='A-closure-public-infrastructure',UserId=a['Id'],Ids=public,MediaType='Video',IsPublic=True),token=a['Token'])['Id']
    deadline=time.monotonic()+15;last=None;since=time.monotonic()
    while True:
        barrier=n.call('PersonalChannelsFixture/PlaylistGateStatus')['Barrier']
        if barrier['Writers'] or barrier['Waiting'] or barrier['Version']!=last:since=time.monotonic()
        last=barrier['Version']
        if time.monotonic()-since>=1:break
        if time.monotonic()>deadline:raise RuntimeError('Native infrastructure did not settle')
        time.sleep(.1)
    body=n.call(f"Playlists/{pid}/Items?UserId={a['Id']}",token=a['Token'])
    n.check('Native public playlist infrastructure positive',body['TotalRecordCount']==1 and [i['Id'] for i in body['Items']]==[public])
    original(subjects)
    n.EVIDENCE['AudioInfrastructurePrecondition']='Successful native public Video playlist creation, exact persisted content and quiet source barrier before Audio setup. No failed request retried.'
n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
