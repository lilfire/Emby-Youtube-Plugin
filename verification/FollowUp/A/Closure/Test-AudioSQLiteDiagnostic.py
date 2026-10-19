"""Observe native SQLite failure without changing the frozen production DLL."""
import pathlib,importlib.util,os
HERE=pathlib.Path(__file__).resolve().parent
spec=importlib.util.spec_from_file_location('audio_diagnostic',HERE/'Test-PlaylistBoundaries.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);n=m.n
os.environ['A_CLOSURE_PLAYLIST_AUDIO_ONLY']='1'
original=n.check
installed=False
def check(label,passed,**details):
 global installed
 if label=='Linux production list gate and barrier installed' and not installed:
  n.call('PersonalChannelsFixture/AudioSqliteCapture',{});installed=True
 if 'Audio create reaches actual native result' in label:
  n.EVIDENCE.setdefault('AudioSQLiteObservations',[]).append(n.call('PersonalChannelsFixture/AudioSqliteCapture'))
 return original(label,passed,**details)
n.check=check
if __name__=='__main__':n.main()
