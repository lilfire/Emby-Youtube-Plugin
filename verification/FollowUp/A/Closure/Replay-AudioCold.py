"""Diagnose the original Audio-create setup without public DTO materialization."""
import pathlib,os,hashlib
HERE=pathlib.Path(__file__).resolve().parent
original=HERE/'Test-PlaylistBoundaries.py'
source=original.read_text(encoding='utf-8')
block='''        public_song=n.call(f"Users/{s['Id']}/Items/{audio['p']}",token=s['Token'])
        n.check(actor+' real public Audio positive',public_song['Type']=='Audio' and public_song['Name']=='DiscoverySong_p')
'''
assert source.count(block)==1
source=source.replace(block,"        n.EVIDENCE['PublicAudioDTOMaterializedBeforeCreate']=False\n")
source=source.replace("if __name__=='__main__':n.main()",'')
exec(compile(source,str(original),'exec'))
n.NAME='emby-youtube-a-audio-cold-20261019';n.RELAY=n.NAME+'-http';n.PORT=18137;n.BASE=f'http://127.0.0.1:{n.PORT}/emby/'
n.EVIDENCE['AudioSetupAdaptation']='Original Audio setup without the added explicit public DTO positive/materialization; diagnostic only, never counted as that public positive.'
n.EVIDENCE['AudioDiagnosticSourceSHA256']=hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest().upper()
os.environ['A_CLOSURE_PLAYLIST_AUDIO_ONLY']='1'
n.main()
