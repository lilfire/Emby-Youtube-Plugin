"""Observe actual native userdata and queue submission, separately from HTTP."""
import importlib.util,pathlib,json,time
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('playlist_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n

def follow(subjects):
    n.EVIDENCE['MutationRunnerSHA256']=m.digest(pathlib.Path(__file__))
    n.EVIDENCE['MutationFixtureSHA256']=m.digest(HERE/'MutationAudit.cs')
    n.EVIDENCE['Scope']='Observational native userdata and provider QueueRefresh submission; synthetic media. Findings are not isolation passes or proof of refresh completion.'
    public=n.call('Items?Recursive=true&SearchTerm=PublicInventoryVideo',token=subjects['a']['Token'])['Items'][0]['Id']
    rows=[];n.EVIDENCE['MutationEffects']=rows
    def state(item,actor):return n.call(f"PersonalChannelsFixture/MutationAudit?ItemId={item}&UserId={subjects[actor]['Id']}")
    def observe(label,path,token,item,method='POST',body=None):
        before={actor:state(item,actor) for actor in subjects}
        code,raw,_=n.request(path,body,token=token,method=method)
        after={actor:state(item,actor) for actor in subjects}
        rows.append(dict(Label=label,Status=code,Before=before,After=after,Changed=[a for a in subjects if before[a]['State']!=after[a]['State']],QueueDelta=after['a']['QueueCompleted']-before['a']['QueueCompleted'],ErrorBody=raw.decode(errors='replace')[:1000] if code>=400 else ''))
        return code
    for item in (public,subjects['a']['Video']):n.call('PersonalChannelsFixture/MutationAudit',dict(ItemId=item))
    a=subjects['a'];b=subjects['b']
    observe('Public A own favorite positive',f"Users/{a['Id']}/FavoriteItems/{public}",a['Token'],public)
    n.check('Native userdata readback works for ordinary public positive',state(public,'a')['State']['IsFavorite'] and not state(public,'b')['State']['IsFavorite'])
    observe('Public A forged B favorite',f"Users/{b['Id']}/FavoriteItems/{public}",a['Token'],public)
    observe('Public A forged B favorite delete',f"Users/{b['Id']}/FavoriteItems/{public}",a['Token'],public,method='DELETE')
    n.check('Public claimed B URL changes only authenticated A history',not state(public,'a')['State']['IsFavorite'] and not state(public,'b')['State']['IsFavorite'])
    observe('Public A forged B favorite from cleared state',f"Users/{b['Id']}/FavoriteItems/{public}",a['Token'],public)
    n.check('Public forged B set has actual A positive and B negative',state(public,'a')['State']['IsFavorite'] and not state(public,'b')['State']['IsFavorite'])
    observe('Public B own favorite positive',f"Users/{b['Id']}/FavoriteItems/{public}",b['Token'],public)
    n.check('Independent B public history positive',state(public,'a')['State']['IsFavorite'] and state(public,'b')['State']['IsFavorite'])
    observe('Public A own rating set',f"Users/{a['Id']}/Items/{public}/Rating?Likes=true",a['Token'],public)
    observe('Public A own rating delete',f"Users/{a['Id']}/Items/{public}/Rating",a['Token'],public,method='DELETE')
    observe('Private A own rating set',f"Users/{a['Id']}/Items/{a['Video']}/Rating?Likes=true",a['Token'],a['Video'])
    observe('Private B forged A favorite',f"Users/{a['Id']}/FavoriteItems/{a['Video']}",b['Token'],a['Video'])
    for target,item in (('public',public),('private-a',a['Video'])):
        for actor,token in (('owner-a',a['Token']),('foreign-b',b['Token']),('anonymous','')):
            observe(target+' refresh '+actor,f"Items/{item}/Refresh?Recursive=false&MetadataRefreshMode=FullRefresh&ImageRefreshMode=ValidationOnly",token,item)
            time.sleep(.5)
    n.EVIDENCE['NativePrivateRefreshSubmittedByUnauthenticatedActor']=any(r['Label']=='private-a refresh anonymous' and r['QueueDelta']>0 for r in rows)
    n.EVIDENCE['PublicForeignUserDataChanged']=any(r['Label'].startswith('Public A forged B') and 'b' in r['Changed'] for r in rows)
    n.EVIDENCE['RatingSetNoOp']=all(not r['Changed'] for r in rows if 'rating set' in r['Label'])
    n.check('Native rating set is confirmed no-op on public and private sources',n.EVIDENCE['RatingSetNoOp'] and all(r['Status']==200 for r in rows if 'rating set' in r['Label']))
    n.check('Private foreign userdata mutation remains denied without change',all(r['Status']==404 and not r['Changed'] for r in rows if r['Label']=='Private B forged A favorite'))
    n.check('Public claimed other user never changed B state',not n.EVIDENCE['PublicForeignUserDataChanged'])
    n.EVIDENCE['PrivateForeignRefreshQueued']=any(r['Label']=='private-a refresh foreign-b' and r['QueueDelta']>0 for r in rows)
    n.EVIDENCE['AnonymousRefreshRejected']=all(r['Status'] in (401,403,404) and r['QueueDelta']==0 for r in rows if r['Label'].endswith('refresh anonymous'))
    n.EVIDENCE['MutationIsolationVerified']=False

n.FOLLOW_UP=follow
if __name__=='__main__':n.main()
