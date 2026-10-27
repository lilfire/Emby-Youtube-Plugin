"""Task-local Docker client selection; direct Linux CLI avoids a stalled Windows pipe."""
import hashlib, json, pathlib, re, subprocess, sys
ROOT=pathlib.Path(__file__).resolve().parent
CONTROL=ROOT/'bin/native-docker-control.json'
_control=None
def control():
    global _control
    if _control is not None: return _control
    if not CONTROL.exists(): return None
    value=json.loads(CONTROL.read_text(encoding='utf-8-sig'))
    binary=pathlib.Path(value['WindowsCLI']).resolve(strict=True)
    storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
    assert binary.is_relative_to(storage/'d-linux-image-20261027-01/cli')
    assert hashlib.sha256(binary.read_bytes()).hexdigest().upper()==value['CLISHA256']
    assert re.fullmatch(r'/mnt/host/d/[A-Za-z0-9_./-]+',value['LinuxCLI'])
    pid=value['DaemonPID']; assert isinstance(pid,int) and pid>1
    name=subprocess.check_output(['wsl','-d','docker-desktop','--exec','cat',f'/proc/{pid}/comm'],text=True,timeout=10).strip()
    assert name=='dockerd','Recorded Docker daemon must still be the same process'
    _control=value; return value
def host_path(value):
    match=re.fullmatch(r'/run/desktop/mnt/host/([a-zA-Z])/(.*)',value)
    return pathlib.Path(match[1].upper()+':/'+match[2]) if match else pathlib.Path(value)
def _mount(value):
    parts=value.split(',')
    for index,part in enumerate(parts):
        key,sep,path=part.partition('=')
        if key in ('source','src') and sep and re.match(r'^[a-zA-Z]:[/\\]',path):
            parts[index]=key+'=/run/desktop/mnt/host/'+path[0].lower()+'/'+path[3:].replace('\\','/')
    return ','.join(parts)
def command(args):
    selected=control(); args=list(args)
    if not selected: return ['docker',*args]
    for index,arg in enumerate(args):
        if index and args[index-1]=='--mount': args[index]=_mount(arg)
    return ['wsl','-d','docker-desktop','--exec',selected['LinuxCLI'],'-H',f"unix:///proc/{selected['DaemonPID']}/root/run/docker.raw.sock",*args]
if __name__=='__main__':
    raise SystemExit(subprocess.run(command(sys.argv[1:])).returncode)
