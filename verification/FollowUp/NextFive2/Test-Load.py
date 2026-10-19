"""180-second native HTTP/publication load with 1024 private Movies per owner."""
import importlib.util,pathlib,hashlib
HERE=pathlib.Path(__file__).resolve().parent
origin=HERE.parent/'NextFive/Test-Native.py'
spec=importlib.util.spec_from_file_location('larger',origin);m=importlib.util.module_from_spec(spec)
code=origin.read_text(encoding='utf-8-sig').replace('Count=508','Count=1020').replace('==508','==1020').replace('516 <=','1028 <=').replace('<= 516+growth','<= 1028+growth').replace("['PrivateMoviesPerOwner']=512","['PrivateMoviesPerOwner']=1024").replace("n.BIN.parent/'diagnostic-tools'","HERE/'bin/diagnostic-tools'")
# Assert adaptations still match the referenced harness.
assert 'Count=1020' in code and '1028 <= body' in code
exec(compile(code,str(origin),'exec'),m.__dict__)
n=m.n;n.NAME='emby-youtube-larger-load-2';n.RELAY=n.NAME+'-http';n.PORT=18121;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/load';n.OUTPUT=HERE/'LOAD-180-EVIDENCE.json'
n.EVIDENCE['FollowUpHarnessSHA256']={p.name:hashlib.sha256(p.read_bytes()).hexdigest().upper() for p in (pathlib.Path(__file__),origin)}
if __name__=='__main__':m.LOAD_SECONDS=180;n.DIAGNOSE=True;n.main()
