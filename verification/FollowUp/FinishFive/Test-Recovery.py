"""Repeat actual publisher/offline coordinated restore on the final candidate."""
import importlib.util,pathlib
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('recovery',HERE.parent/'NextFive2/Test-Recovery.py');m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
n=m.n;n.NAME='emby-youtube-finish-five-restore';n.RELAY=n.NAME+'-http';n.PORT=18125;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/';n.BIN=HERE/'bin/restore';n.OUTPUT=HERE/'RECOVERY-EVIDENCE.json'
if __name__=='__main__':n.FOLLOW_UP=m.follow;n.main()
