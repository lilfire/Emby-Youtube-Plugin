"""Native mutation alias matrix with stored state, actual and claimed subjects."""
import importlib.util,pathlib,json
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('playlist_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n

def follow(subjects):
    n.EVIDENCE['UserDataRunnerSHA256']=m.digest(pathlib.Path(__file__))
    n.EVIDENCE['MutationFixtureSHA256']=m.digest(HERE/'MutationAudit.cs')
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])['Items'][0]['Id']
    targets={'public':public,**{a:s['Video'] for a,s in subjects.items()}}
    def state():
        return {actor+':'+target:n.call(f"PersonalChannelsFixture/MutationAudit?ItemId={item}&UserId={s['Id']}")['State'] for actor,s in subjects.items() for target,item in targets.items()}
    cases=[('FavoriteItems','set','POST'),('FavoriteItems','clear','DELETE'),('FavoriteItems','postdelete','POST'),
           ('PlayedItems','set','POST'),('PlayedItems','clear','DELETE'),('PlayedItems','postdelete','POST'),
           ('Rating','set','POST'),('Rating','clear','DELETE'),('Rating','postdelete','POST'),('UserData','update','POST')]
    for phase in ('Active','Deleted','Restarted'):
        if phase=='Deleted':n.call('YouTubePlugin/MyProfile/Delete',dict(ExpectedRevision=subjects['a']['Profile']['Revision']),token=subjects['a']['Token'])
        if phase=='Restarted':
            n.docker('restart','--time','15',n.NAME);n.wait_ready();n.wait_gates()
            n.call('PersonalChannelsFixture/ProductionServiceGate',dict(DisableExperimentalGuard=True))
        for actor,s in subjects.items():
            other='b' if actor=='a' else 'a'
            for target,item in targets.items():
                for claim in (actor,other):
                    allowed=target=='public' or target==actor and claim==actor and (actor=='b' or phase=='Active')
                    for family,action,method in cases:
                        path=f"Users/{subjects[claim]['Id']}/"+(f'Items/{item}/{family}' if family in ('Rating','UserData') else f'{family}/{item}')
                        if action=='postdelete':
                            if allowed:n.call(path.replace(subjects[claim]['Id'],s['Id']),token=s['Token'],method='POST')
                            path+='/Delete'
                        if family=='Rating' and action=='set':path+='?Likes=true'
                        before=state()
                        body=dict(ItemId=item,PlayCount=23,Played=True,PlaybackPositionTicks=76543210) if family=='UserData' else None
                        code,raw,headers=n.request(path,body,token=s['Token'],method=method)
                        after=state();key=actor+':'+target
                        stable=all(before[k]==after[k] for k in before if k!=key)
                        if allowed:
                            actual=after[key]
                            matches=(actual['IsFavorite']==(action=='set') if family=='FavoriteItems' else
                                     actual['Played']==(action=='set') if family=='PlayedItems' else
                                     actual==before[key] if family=='Rating' else
                                     actual['PlayCount']==23 and actual['Played'] and actual['PlaybackPositionTicks']==76543210)
                            safe=code in (200,204) and matches and stable
                        else:
                            entity=any(k.lower() in ('etag','last-modified','content-range','content-disposition','accept-ranges') for k in headers)
                            safe=code==404 and raw==b'Item not found.' and before==after and not entity
                        n.check(f'{phase} {actor} {family} {action} target {target} claimed {claim}',safe,
                            Status=code,ExpectedAllowed=allowed,OtherStateStable=stable,Before=before[key],After=after[key])
    n.EVIDENCE['Scope']='Native userdata readback across Favorite/Played/Rating DELETE and POST aliases plus UpdateUserData; public and private positives, spoofed subjects, revocation and restart. Native rating-set is a verified no-op, not supported rating persistence.'
    n.EVIDENCE['UserDataSubjectIsolationVerified']=True

n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
