"""Restore an actual NativePublisher Preparing root beside an active owner."""
import importlib.util,pathlib
HERE=pathlib.Path(__file__).resolve().parent
origin=HERE.parent/'NextFive2/Test-Recovery.py'
spec=importlib.util.spec_from_file_location('pending',origin);m=importlib.util.module_from_spec(spec)
code=origin.read_text(encoding='utf-8-sig')
code=code.replace("  status,raw,_=n.request('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=s['Id']),n.ADMIN)","""  if actor=='a':
   proof=n.call('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=s['Id'],ProofOnly=True))
   root=n.call('PersonalChannelsFixture/NativeContextCreate',dict(OwnerUserId=s['Id'],Name='RecoveryPendingSyntheticA'))
   publications[actor]=dict(**proof,Root=str(root['InternalId']),Pending=True)
   n.check('Actual NativePublisher leaves root Preparing before interrupted publication',root['Exists'] and proof['HasKey'])
   continue
  status,raw,_=n.request('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=s['Id']),n.ADMIN)""")
needle="   for viewer,allowed in [(s,True),(other,False)]:"
code=code.replace(needle,"""   if p.get('Pending'):
    for viewer,label in [(s,'owner'),(other,'foreign')]:
     status,raw,_=n.request(f"Users/{viewer['Id']}/Items/{p['Root']}",token=viewer['Token'])
     n.check(phase+' Preparing root remains denied '+label,status==404 and b'RecoveryPending' not in raw,Status=status)
     status,raw,_=n.request(f"Items?UserId={viewer['Id']}&ParentId={p['Root']}&Recursive=true&Limit=12",token=viewer['Token'])
     n.check(phase+' Preparing content remains denied '+label,status==404 or status==200 and not json.loads(raw).get('Items'),Status=status)
    continue
"""+needle)
code=code.replace("Videos/{publications['a']['Video']}/stream.mp4?Static=true","Users/{subjects['a']['Id']}/Items/{publications['a']['Root']}")
exec(compile(code,str(origin),'exec'),m.__dict__)
n=m.n;n.NAME='emby-youtube-finish-five-pending-restore';n.RELAY=n.NAME+'-http';n.PORT=18126;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/pending-restore';n.OUTPUT=HERE/'PENDING-RECOVERY-EVIDENCE.json'
if __name__=='__main__':n.FOLLOW_UP=m.follow;n.main()
