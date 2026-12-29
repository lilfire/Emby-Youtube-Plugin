"""Disposable Emby 4.10.1.0 and synthetic YouTube over TLS. Run from an isolated worktree."""
import hashlib, json, pathlib, secrets, shutil, subprocess, sys, time, urllib.error, urllib.request

HERE = pathlib.Path(__file__).resolve().parent
WORK = HERE / 'bin/settings'
DLL = HERE.parents[2] / 'bin/Release/net6.0/Emby.YouTubePlugin.dll'
PLUGIN = '/config/plugins/' + DLL.name
IMAGE = 'emby/embyserver:4.10.1.0'
STATE = WORK / 'local.json'
ID = 'b2c3d4e5f6a74b5c9d0e1f2a3b4c5d6e'
PROFILE = 'YouTubePlugin/MyProfile'
SEARCH = PROFILE + '/ChannelSearch'
CONFIG = 'YouTubePlugin/SaveConfiguration'
STATUS = 'YouTubePlugin/PersonalServerStatus'
JOB = 'YouTubePlugin/MyJob'
data = json.loads(STATE.read_text()) if STATE.exists() else {}
name = data.get('name', 'emby-i-settings-' + secrets.token_hex(4))
mock = name + '-api'


def docker(*args):
    return subprocess.run(['docker', *args], check=True, capture_output=True, text=True, encoding='utf8', errors='replace').stdout.strip()


def request(path, body=None, actor='admin', status=200):
    headers = {'Authorization': 'MediaBrowser Client="Settings", Device="Isolated", DeviceId="i-'+actor+'", Version="1"'}
    if actor in data:
        headers['X-Emby-Token'] = data[actor]['AccessToken']
    if body is not None:
        headers['Content-Type'] = 'application/json'
    url = data['base'] + '/emby/' + path
    try:
        response = urllib.request.urlopen(urllib.request.Request(url, None if body is None else json.dumps(body).encode(), headers), timeout=4 if path == "System/Info/Public" else 25)
    except urllib.error.HTTPError as exc:
        response = exc
    with response:
        assert response.status in (status if isinstance(status, tuple) else (status,)), (path.split('?')[0], response.status)
        if response.status >= 400:
            return response.status
        raw = response.read()
        if path == SEARCH:
            assert 'no-store' in response.headers.get('Cache-Control', '')
            assert all(x not in raw for x in [b'server-test', b'bad-test', b'fixture private detail'])
        return json.loads(raw) if raw else None


def wait(probe, seconds=55):
    for _ in range(seconds * 4):
        try:
            if result := probe():
                return result
        except (OSError, AssertionError, ValueError):
            pass
        time.sleep(.25)
    raise RuntimeError('Fixture not ready')


def verify():
    original = hashlib.sha256(DLL.read_bytes()).hexdigest()
    docker('cp', name + ':' + PLUGIN, str(WORK / 'installed.dll'))
    assert data['sha'] == original == hashlib.sha256((WORK / 'installed.dll').read_bytes()).hexdigest()
    print('Build and installed', original, flush=True)


def ready():
    info = wait(lambda: request('System/Info/Public', actor='anonymous'))
    assert info['Version'] == '4.10.1.0'
    if 'admin' in data:
        wait(lambda: request(STATUS))
    return info


def restart():
    verify()
    docker('restart', '-t', '12', name)
    data['base'] = 'http://' + docker('port',name,'8096/tcp')
    STATE.write_text(json.dumps(data))
    print(data['base'],flush=True)
    ready()
    verify()


def create():
    assert not STATE.exists()
    data.clear()
    cert = WORK / 'c'
    cert.mkdir(parents=True, exist_ok=True)
    openssl = shutil.which('openssl') or 'C:/Program Files/Git/usr/bin/openssl.exe'
    def ssl(*args):
        subprocess.run([openssl, *args], cwd=cert, check=True, capture_output=True)
    ssl('req','-x509','-newkey','rsa:2048','-nodes','-days','2','-keyout','ca.key','-out','ca.crt','-subj','/CN=I fixture')
    ssl('req','-newkey','rsa:2048','-nodes','-keyout','server.key','-out','server.csr','-subj','/CN=www.googleapis.com')
    (cert / 'ext').write_text('subjectAltName=DNS:www.googleapis.com\n')
    ssl('x509','-req','-in','server.csr','-CA','ca.crt','-CAkey','ca.key','-CAcreateserial','-days','2','-extfile','ext','-out','server.crt')
    data.update(name=name, sha=hashlib.sha256(DLL.read_bytes()).hexdigest())
    STATE.write_text(json.dumps(data))
    docker('network','create','--label','purpose='+name,name)
    docker('create','--name',mock,'--label','purpose='+name,'--network',name,'--network-alias','www.googleapis.com','node:22-alpine','node','/fixture.cjs')
    docker('cp',str(cert),mock+':/c')
    docker('cp',str(HERE/'settings-google.cjs'),mock+':/fixture.cjs')
    docker('start',mock)
    docker('create','--name',name,'--label','purpose='+name,'--network',name,'-p','127.0.0.1::8096',
           '--add-host','www.youtube.com:127.0.0.1','--cpus','2','--memory','1200m','-e','DOTNET_GCHeapHardLimit=0x20000000',
           '-e','EMBY_YOUTUBE_HISTORY_ROOT=/history','-e','SSL_CERT_FILE=/config/ca.crt','-v','/config','--entrypoint','/system/EmbyServer', IMAGE,
           '-programdata','/config','-ffdetect','/bin/ffdetect','-ffmpeg','/bin/ffmpeg','-ffprobe','/bin/ffprobe','-noautorunwebapp','-nosplash','-service')
    dest = WORK/'plugins'
    dest.mkdir(exist_ok=True)
    shutil.copyfile(DLL,dest/DLL.name)
    docker('cp',str(dest),name+':/config/plugins')
    docker('cp',str(cert/'ca.crt'),name+':/config/ca.crt')
    verify()
    docker('start',name)
    data['base'] = 'http://' + docker('port',name,'8096/tcp')
    print(name, data['base'], flush=True)
    data['id'] = ready()['Id']
    data['pw'] = secrets.token_urlsafe(18)
    request('Startup/User',dict(Name='admin',Password=data['pw']),status=(200,204))
    request('Startup/RemoteAccess',dict(EnableAutomaticPortMapping=False),status=(200,204))
    request('Startup/Complete',{},status=(200,204))
    for who in ['admin','alice','bob','blocked']:
        if who != 'admin':
            u = request('Users/New',dict(Name=who))
            if who == 'blocked':
                policy = dict(u['Policy'],EnableAllChannels=False,EnabledChannels=[])
                request('Users/'+u['Id']+'/Policy',policy,status=(200,204))
        auth = request('Users/AuthenticateByName',dict(Username=who,Pw=data['pw'] if who=='admin' else ''),who)
        data[who] = dict(AccessToken=auth['AccessToken'],id=auth['User']['Id'])
        STATE.write_text(json.dumps(data))
    ready()
    print('Emby ready', request(STATUS)['WorkerRunning'], flush=True)


def remove():
    assert STATE.exists() and name.startswith('emby-i-settings-')
    for target in (name,mock):
        if target in docker('ps','-a','--format','{{.Names}}','--filter','label=purpose='+name).splitlines():
            docker('rm','-fv',target)
    if name in docker('network','ls','--format','{{.Name}}','--filter','label=purpose='+name).splitlines():
        docker('network','rm',name)
    assert not docker('ps','-a','--filter','label=purpose='+name,'-q')
    assert not docker('network','ls','--filter','label=purpose='+name,'-q')
    for path in (WORK/'c',WORK/'plugins'):
        if path.exists():
            shutil.rmtree(path)
    STATE.unlink()
    (WORK/'installed.dll').unlink(missing_ok=True)
    print('Removed', name)


def channel(n):
    return 'UC'+str(n).zfill(22)


def lookup(text, who='alice', **kw):
    rev = request(PROFILE,actor=who)['Revision']
    return request(SEARCH,dict(ExpectedRevision=rev,Query=text,**kw),who)


if __name__ == '__main__':
    for action in sys.argv[1:]:
        {'create':create,'remove':remove,'restart':restart,'verify':verify}[action]()
