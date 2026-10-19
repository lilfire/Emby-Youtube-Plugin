"""Repeat native 180-second load on current candidate without overwriting earlier evidence."""
import importlib.util,pathlib
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('load',HERE.parent/'NextFive2/Test-Load.py');m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
n=m.n;n.NAME='emby-youtube-finish-five-load';n.RELAY=n.NAME+'-http';n.PORT=18124;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/load';n.OUTPUT=HERE/'LOAD-EVIDENCE.json'
if __name__=='__main__':m.m.LOAD_SECONDS=180;n.DIAGNOSE=False;n.main()
