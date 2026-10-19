"""Start the explicitly unsupported Emby build in a fresh isolated native server.
No retained private database, production access or support approval is implied.
"""
import importlib.util,pathlib,time
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('other_build',HERE.parent/'PrivateInventory/LinuxBarrier/Test-NativeServer.py')
n=importlib.util.module_from_spec(spec)
setup=pathlib.Path(spec.origin).read_text(encoding='utf-8-sig')
start=setup.index('        public_folder = MEDIA')
end=setup.index('    except BaseException',start)
setup=setup[:start]+'''        EVIDENCE['ServerVersion']=call('System/Info')['Version']
        check('Actual running native server is the other build',EVIDENCE['ServerVersion']=='4.10.0.40')
        EVIDENCE['Supported']=False
        EVIDENCE['RetainedPrivateDataVerified']=False
        EVIDENCE['Completed']=True
        return
'''+setup[end:]
old='check("Linux production list gate and barrier installed", state["Installed"] and state["SourceBarrierInstalled"],'
assert old in setup
setup=setup.replace(old,'check("Other running native build rejects unaudited list/barrier contract", not state["Installed"] and not state["SourceBarrierInstalled"],')
setup=setup.replace('info.get("Version") == "4.10.1.0"','info.get("Version") == "4.10.0.40"')
exec(compile(setup,spec.origin,'exec'),n.__dict__)
n.NAME='emby-youtube-nextfive-other-build';n.RELAY=n.NAME+'-http';n.PORT=18129;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/'
n.IMAGE='emby/embyserver@sha256:3aafff933d3f28d23ed0bc201022abe71c0aa80deb17177566c726b9bbc686c6'
n.EVIDENCE['Image']=n.IMAGE
n.BIN=HERE/'bin/other-build';n.OUTPUT=HERE/'OTHER-BUILD-NATIVE-EVIDENCE.json'
n.EVIDENCE['Scope']='Actual fresh Linux Emby 4.10.0.40 startup and production contract rejection; no retained private data, no support approval'
def ready():
    deadline=time.monotonic()+45
    while time.monotonic()<deadline:
        try:
            result=n.lists()
            if result['Error']!='NotInitialized':return result
        except RuntimeError:pass
        time.sleep(.2)
    raise RuntimeError('Other build gate initialization deadline')
n.wait_gates=ready
if __name__=='__main__':n.main()
