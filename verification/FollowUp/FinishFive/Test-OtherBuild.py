"""Actual unsupported native startup on current candidate; no retained private data claim."""
import importlib.util,pathlib
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('other',HERE.parent/'NextFive/Test-OtherBuild.py');m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
n=m.n;n.NAME='emby-youtube-finish-five-other-build';n.RELAY=n.NAME+'-http';n.PORT=18128;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/other-build';n.OUTPUT=HERE/'OTHER-BUILD-NATIVE-EVIDENCE.json'
if __name__=='__main__':n.main()
