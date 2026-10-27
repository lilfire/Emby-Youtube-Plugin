"""Generate a large, genuinely encoded fixture instead of padding derived bytes."""
import argparse, hashlib, json, pathlib, subprocess
p=argparse.ArgumentParser(); p.add_argument('--destination',type=pathlib.Path,required=True)
p.add_argument('--audio-seconds',type=int,choices=range(12,121),default=12); a=p.parse_args()
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve()
dest=a.destination.resolve(); assert dest.parent==storage and dest.name.startswith('d-derived-assets-20261027-') and not dest.exists()
for parent in dest.parents: assert not parent.is_symlink() and not (hasattr(parent,'is_junction') and parent.is_junction())
dest.mkdir(); tool=storage/'d-closure-pressure-20261027-05/server/system/ffmpeg.exe'; probe=tool.with_name('ffprobe.exe')
output=dest/'PrivateNativeVideo_noise_client.mp4'
command=[str(tool),'-hide_banner','-loglevel','error','-f','lavfi','-i','color=c=blue:s=640x360:r=25:d=12,noise=alls=100:allf=t+u',
    '-f','lavfi','-i',f'sine=frequency=440:sample_rate=48000:duration={a.audio_seconds}','-c:v','libx264','-preset','ultrafast','-crf','0','-threads','2',
    '-pix_fmt','yuv420p','-g','100','-c:a','aac','-ac','2','-movflags','+faststart',str(output)]
subprocess.run(command,check=True,timeout=90)
metadata=json.loads(subprocess.check_output([str(probe),'-v','error','-show_streams','-show_format','-of','json',str(output)]))
decoded=subprocess.run([str(tool),'-v','error','-i',str(output),'-f','null','-'],capture_output=True,timeout=30)
assert decoded.returncode==0 and output.stat().st_size>8*1024*1024
proof=dict(Completed=True,Bytes=output.stat().st_size,SHA256=hashlib.sha256(output.read_bytes()).hexdigest().upper(),DecodeExit=decoded.returncode,
    Streams=[dict(Type=s['codec_type'],Codec=s['codec_name']) for s in metadata['streams']],Duration=metadata['format']['duration'],
    GeneratorSHA256=hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest().upper(),FFmpegSHA256=hashlib.sha256(tool.read_bytes()).hexdigest().upper())
(dest/'asset.json').write_text(json.dumps(proof,indent=2)+'\n'); print(json.dumps(proof))
