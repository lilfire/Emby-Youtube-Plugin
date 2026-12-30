"""Read exact native query contracts even when the candidate rejects the build."""
import importlib.util,pathlib,json
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('query_contract_setup',HERE/'Test-Playlists.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
original=n.check
def check(label,passed,**details):
    if label=='Linux production list gate and barrier installed':
        n.EVIDENCE['NativeQueryContracts']=n.call('PersonalChannelsFixture/DiscoveryStreams?Contracts=true')
        destination=n.BIN/'native-assemblies';destination.mkdir(exist_ok=True)
        for name in ('Emby.Api.dll','Emby.Server.Implementations.dll','MediaBrowser.Controller.dll','Emby.Server.MediaEncoding.dll','MediaBrowser.Model.dll'):
            n.docker('cp',n.NAME+':/system/'+name,str(destination/name))
    return original(label,passed,**details)
n.check=check
if __name__=='__main__':n.main()
