"""Actual NativePublisher + encrypted profile + coordinated restore and larger load.
Uses only isolated synthetic servers; no real API key or Google requests.
"""
import importlib.util,pathlib
HERE=pathlib.Path(__file__).resolve().parent
origin=HERE.parent/'NextFive/Test-Native.py'
spec=importlib.util.spec_from_file_location('larger',origin)
m=importlib.util.module_from_spec(spec)
code=origin.read_text(encoding='utf-8-sig')
# Keep the previous harness unchanged and bind this follow-up to its adapted source.
code=code.replace("n=importlib.util.module_from_spec(spec)","n=importlib.util.module_from_spec(spec)")
code=code.replace("exec(compile(setup,spec.origin,'exec'),n.__dict__)","setup=setup.replace('Channels=[\"UC\" + owner * 22]', 'Channels=[\"UC\" + owner * 22], ApiKey=\"isolated-not-a-google-key\"')\nexec(compile(setup,spec.origin,'exec'),n.__dict__)")
# 1024 own movies + four public recommendation controls.
code=code.replace('Count=508','Count=1020').replace("==508","==1020").replace('516 <=','1028 <=').replace('<= 516+growth','<= 1028+growth').replace("['PrivateMoviesPerOwner']=512","['PrivateMoviesPerOwner']=1024")
code=code.replace("required=('data/library.db'","required=('data/youtube-personal/encryption.key','data/youtube-personal/publication-journal.json',*[f\"data/youtube-personal/{s['Id'].replace('-','')}.json\" for s in subjects.values()],'data/library.db'")
# Insert native publication before backup; verify real publisher output after restore.
code=code.replace('    original_media={}', '''    publications={}
    for actor,subject in subjects.items():
        publications[actor]=n.call('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=subject['Id']))
        n.check(f'{actor} actual NativePublisher activated synthetic encrypted-key profile',publications[actor]['HasKey'])
        status,raw,_=n.request(f"Videos/{publications[actor]['Video']}/stream.mp4?Static=true",token=subject['Token'])
        n.check(f'{actor} actual published owner bytes before backup',status==200 and hashlib.sha256(raw).hexdigest().upper()==publications[actor]['MediaSHA256'],Status=status)
        other=subjects['b' if actor=='a' else 'a']
        status,raw,_=n.request(f"Videos/{publications[actor]['Video']}/stream.mp4?Static=true",token=other['Token'])
        n.check(f'{actor} actual published foreign denial before backup',status==404,Status=status)
    original_media={}''')
code=code.replace("    similar('Restarted')", '''    similar('Restarted')
    for actor,subject in subjects.items():
        proof=n.call('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=subject['Id'],ProofOnly=True))
        n.check(f'{actor} restored encryption key decrypts exact synthetic secret',proof['HasKey'] and proof['KeySHA256']==publications[actor]['KeySHA256'])
        status,raw,_=n.request(f"Videos/{publications[actor]['Video']}/stream.mp4?Static=true",token=subject['Token'])
        n.check(f'{actor} actual published owner bytes after restore',status==200 and hashlib.sha256(raw).hexdigest().upper()==publications[actor]['MediaSHA256'],Status=status)
        other=subjects['b' if actor=='a' else 'a']
        status,raw,_=n.request(f"Videos/{publications[actor]['Video']}/stream.mp4?Static=true",token=other['Token'])
        n.check(f'{actor} actual published foreign denial after restore',status==404,Status=status)''')
code=code.replace("publications[actor]=n.call('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=subject['Id']))","status,raw,_=n.request('PersonalChannelsFixture/RecoveryPublish',dict(OwnerUserId=subject['Id']),n.ADMIN)\n        if status!=200:print('Publication diagnostic',status,raw.decode()[:2500],flush=True);raise RuntimeError('Publication failed')\n        publications[actor]=json.loads(raw)")
exec(compile(code,str(origin),'exec'),m.__dict__)
n=m.n
n.NAME='emby-youtube-recovery-load-2';n.RELAY=n.NAME+'-http';n.PORT=18121;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/recovery-load';n.OUTPUT=HERE/'RECOVERY-LOAD-EVIDENCE.json'
n.EVIDENCE['HarnessAdaptation']='Prior next-five harness: 1024 private Movies per owner, actual NativePublisher, synthetic encrypted secret, larger coordinated file readback. See this runner source.'
if __name__=='__main__':
 m.LOAD_SECONDS=180;n.DIAGNOSE=True;n.main()
