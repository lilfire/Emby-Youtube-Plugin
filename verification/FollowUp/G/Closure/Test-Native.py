"""Chapter G on an actual Linux Emby 4.10.1.0 through its public HTTP routes.

The unmodified plugin runs with its own configuration, JobRuntime, media tools,
native publication and database. Only www.googleapis.com is replaced, by a TLS
server on the isolated container network. YouTube downloads are real except in
the load phase. No fixture plugin, production mount, account or key is used.
"""
import argparse, concurrent.futures, datetime, hashlib, json, pathlib, re, secrets, shutil, subprocess, sys, time, urllib.error, urllib.request

HERE = pathlib.Path(__file__).resolve().parent
REPO = HERE.parents[3]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--tools", required=True, help="Directory with verified yt-dlp, node, ffmpeg and ffprobe")
parser.add_argument("--output", default=str(HERE / "NATIVE-EVIDENCE.json"))
parser.add_argument("--phases", default="", help="Comma separated subset, for diagnosis only")
parser.add_argument("--owners", type=int, default=25)
options = parser.parse_args()
IMAGE = "emby/embyserver@sha256:997e8c1ea1fde7d303eb455143e7be77dc4f20cb06acb11ffdcbcfaa87186ec2"
NAME, GOOGLE, NET = "claude-g-native", "claude-g-google", "claude-g-native"
PORT, CONTROL = 18197, 18198
VOLUMES = ("claude-g-personal", "claude-g-media")
BASE = f"http://127.0.0.1:{PORT}/emby/"
WORK = HERE / "bin/native"
DATA, TOOLS = "/config/data/youtube-personal", "/config/personal-tools"
PLUGIN_ID = "b2c3d4e5f6a74b5c9d0e1f2a3b4c5d6e"
SMALL, LARGE, PRIVATE, AGE = "DTi8wZ1a1TA", "uGpuVWrhIzE", "yZIXLfi8CZQ", "Tq92D6wQ1mg"
ROWS, ADMIN = [], None
E = dict(Completed=False, Failure=None, Image=IMAGE, Platform="Linux x64 container", Observations=ROWS, Scope=__doc__.strip())


def docker(*args, check=True):
    r = subprocess.run(["docker", *args], capture_output=True, text=True, encoding="utf-8", errors="replace")
    if check and r.returncode: raise RuntimeError("docker " + args[0] + ": " + r.stderr[-300:])
    return r.stdout.strip()


def sh(script, privileged=False, check=True):
    return docker("exec", *(["--privileged"] if privileged else []), NAME, "/bin/sh", "-c", script, check=check)


def request(path, body=None, token=None, method=None, timeout=60):
    headers = {"Authorization": 'MediaBrowser Client="G closure", Device="Isolated", DeviceId="g-closure", Version="1"'}
    if token: headers["X-Emby-Token"] = token
    data = None
    if body is not None: headers["Content-Type"] = "application/json"; data = json.dumps(body).encode()
    try: response = urllib.request.urlopen(urllib.request.Request(BASE + path, data=data, headers=headers, method=method), timeout=timeout)
    except urllib.error.HTTPError as error: response = error
    with response: return response.status, response.read()


def call(path, body=None, token=None):
    status, raw = request(path, body, ADMIN if token is None else token)
    if status not in (200, 204): raise RuntimeError(f"HTTP {status}: {path.split('?')[0]}")
    return json.loads(raw) if raw else None


def google(**values):
    r = urllib.request.Request(f"http://127.0.0.1:{CONTROL}/", data=json.dumps(values).encode(), method="POST")
    with urllib.request.urlopen(r, timeout=10) as response: return json.load(response)["log"]


def check(label, ok, **values):
    ROWS.append(dict(Label=label, Pass=bool(ok), **values)); print("ok  " if ok else "FAIL", label, json.dumps(values), flush=True)
    if not ok: raise AssertionError(label)


def wait(probe, seconds, label):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        value = probe()
        if value: return value
        time.sleep(.1)
    raise RuntimeError("Deadline: " + label)


def ready():
    def probe():
        try: return call("System/Info/Public", token="").get("Version") == "4.10.1.0"
        except (OSError, RuntimeError, ValueError): return False
    wait(probe, 120, "server start")


def worker():
    def probe():
        try: s = call("YouTubePlugin/PersonalServerStatus")
        except (OSError, RuntimeError, ValueError): return None
        return s if s["WorkerRunning"] and s["Creation"]["Installed"] and s["References"]["Installed"] and s["Lists"]["Installed"] else None
    try: return wait(probe, 90, "personal worker")
    except RuntimeError: E["WorkerState"] = request("YouTubePlugin/PersonalServerStatus", token=ADMIN)[1].decode()[:6000]; raise


def restart():
    docker("restart", "--time", "20", NAME); ready(); worker()


class Owner:
    def __init__(self, name):
        user = call("Users/New", dict(Name=name)); policy = user["Policy"]
        policy.update(IsAdministrator=False, EnableAllFolders=False, EnabledFolders=[]); call(f"Users/{user['Id']}/Policy", policy)
        self.name, self.id = name, user["Id"]; self.login()
    def login(self): self.token = call("Users/AuthenticateByName", dict(Username=self.name, Pw=""), token="")["AccessToken"]
    def profile(self): return call("YouTubePlugin/MyProfile", token=self.token)
    def save(self, channels, key=None):
        body = dict(ExpectedRevision=self.profile()["Revision"], Channels=channels)
        if key: body["ApiKey"] = key
        return call("YouTubePlugin/MyProfile", body, self.token)
    def delete(self): return call("YouTubePlugin/MyProfile/Delete", dict(ExpectedRevision=self.profile()["Revision"]), self.token)
    def job(self): return call("YouTubePlugin/MyJob", token=self.token)
    def until(self, *states, seconds=180):
        last = {}
        def probe():
            last.update(self.job()); return last["State"] in states
        try: wait(probe, seconds, self.name)
        except RuntimeError: raise RuntimeError(f"{self.name} stayed {last.get('State')} {last.get('ErrorCode')}") from None
        return last
    def videos(self):
        return call(f"Users/{self.id}/Items?Recursive=true&IncludeItemTypes=Video&Fields=Path", token=self.token)["Items"]
    def bytes(self, video):
        status, raw = request(f"Videos/{video}/stream.mp4?Static=true", token=self.token)
        return status, hashlib.sha256(raw).hexdigest(), len(raw)


def chan(n): return "UC" + f"{n:022d}"
def staged(): return int(sh(f"find {DATA}/buffer -type f 2>/dev/null | wc -l"))
def disk_hash(video): return sh(f"sha256sum $(find {DATA}/media -name '{video}.mp4') | cut -d' ' -f1").split()
def tools_alive(): return [int(p) for p in sh(f"for p in /proc/[0-9]*; do tr '\\0' '\\n' < $p/environ 2>/dev/null | grep -q '^EMBY_PERSONAL_YOUTUBE_TOOL=' && echo ${{p#/proc/}}; done; true").split()]
def server_pid(): return int(sh("pidof EmbyServer").split()[0])
def server_usage():
    status = sh(f"cat /proc/{server_pid()}/status; cat /proc/{server_pid()}/stat")
    fields = status.splitlines()[-1].rsplit(")", 1)[1].split()
    return dict(RssMB=int(re.search(r"VmRSS:\s+(\d+)", status)[1]) // 1024, Threads=int(re.search(r"Threads:\s+(\d+)", status)[1]), CpuSeconds=(int(fields[11]) + int(fields[12])) / 100)
def configure(**values):
    c = call(f"Plugins/{PLUGIN_ID}/Configuration"); c.update(values); call(f"Plugins/{PLUGIN_ID}/Configuration", c)


def isolated(owner, other, label):
    mine = owner.videos()
    own = [owner.bytes(v["Id"]) for v in mine]
    foreign = [other.bytes(v["Id"])[0] for v in mine]
    check(label, mine and all(s == 200 and n > 1000 for s, _, n in own) and all(s == 404 for s in foreign), Videos=len(mine), Foreign=foreign[:3])


def setup():
    global ADMIN
    shutil.rmtree(WORK, ignore_errors=True); (WORK / "c").mkdir(parents=True)
    c = WORK / "c"
    run = lambda *a: subprocess.run(["openssl", *a], cwd=c, check=True, capture_output=True)
    run("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2", "-keyout", "ca.key", "-out", "ca.crt", "-subj", "//CN=G closure test CA")
    run("req", "-newkey", "rsa:2048", "-nodes", "-keyout", "server.key", "-out", "server.csr", "-subj", "//CN=www.googleapis.com")
    (c / "ext").write_text("subjectAltName=DNS:www.googleapis.com\n")
    run("x509", "-req", "-in", "server.csr", "-CA", "ca.crt", "-CAkey", "ca.key", "-CAcreateserial", "-days", "2", "-extfile", "ext", "-out", "server.crt")
    names = docker("ps", "-a", "--format", "{{.Names}}").splitlines(); assert NAME not in names and GOOGLE not in names
    docker("network", "create", "--label", "purpose=" + NAME, NET)
    # Real, small volumes. The helper container keeps them mounted (and their
    # contents intact) while the server container restarts.
    for v in VOLUMES: docker("volume", "create", "--label", "purpose=" + NAME, "--opt", "type=tmpfs", "--opt", "device=tmpfs", "--opt", "o=size=700m,mode=755", v)
    docker("create", "--name", GOOGLE, "-v", VOLUMES[0] + ":/p", "-v", VOLUMES[1] + ":/m", "--label", "purpose=" + NAME, "--network", NET, "--network-alias", "www.googleapis.com", "-p", f"127.0.0.1:{CONTROL}:8081", "node:22-alpine", "node", "/fake-google.js")
    docker("cp", str(c), GOOGLE + ":/c"); docker("cp", str(HERE / "fake-google.js"), GOOGLE + ":/fake-google.js"); docker("start", GOOGLE)
    docker("create", "--name", NAME + "-image", "--label", "purpose=" + NAME, IMAGE)
    try: docker("cp", NAME + "-image:/system/plugins/Emby.Dlna.dll", str(WORK / "Emby.Dlna.dll"))
    finally: docker("rm", NAME + "-image")
    docker("create", "--name", NAME, "--label", "purpose=" + NAME, "--network", NET, "-p", f"127.0.0.1:{PORT}:8096", "--memory", "2g", "--cpus", "2", "--cap-add", "SYS_ADMIN",  # mounts in the volume scenario
           # The server replaces bundled add-ons shortly after start. The personal
           # gates accept only the audited DLNA build, so keep the image's own file.
           "-v", f"{WORK / 'Emby.Dlna.dll'}:/config/plugins/Emby.Dlna.dll:ro",
           "-v", "/config", "-v", f"{VOLUMES[0]}:{DATA}", "-v", f"{VOLUMES[1]}:/media-volume", "-e", "UID=0", "-e", "GID=0", "-e", "SSL_CERT_FILE=/config/ca-bundle.crt", IMAGE)
    sample = WORK / "ca-bundle.crt"
    docker("cp", NAME + ":/etc/ssl/certs/ca-certificates.crt", str(sample)); sample.write_bytes(sample.read_bytes() + (c / "ca.crt").read_bytes())
    docker("cp", str(sample), NAME + ":/config/ca-bundle.crt")
    # The image stops its whole container (and thereby every tool) when the
    # server dies. Let s6 start only the server again, as systemd would on a
    # plain Linux host, so that surviving tools are actually exercised.
    finish = WORK / "finish"; finish.write_bytes(b"#!/bin/sh\nexit 0\n"); finish.chmod(0o755)
    docker("cp", str(finish), NAME + ":/etc/s6-overlay/s6-rc.d/emby-server/finish"); docker("start", NAME); ready()
    password = secrets.token_urlsafe(24)
    call("Startup/User", dict(Name="g-admin", Password=password), token=""); call("Startup/RemoteAccess", dict(EnableAutomaticPortMapping=False), token=""); call("Startup/Complete", {}, token="")
    ADMIN = call("Users/AuthenticateByName", dict(Username="g-admin", Pw=password), token="")["AccessToken"]
    plugin = REPO / "bin/Release/net6.0/Emby.YouTubePlugin.dll"; E["PluginSHA256"] = hashlib.sha256(plugin.read_bytes()).hexdigest().upper()
    E["GitHead"] = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=REPO, text=True).strip()
    docker("cp", str(plugin), NAME + ":/config/plugins/Emby.YouTubePlugin.dll")
    sh(f"mkdir -p {TOOLS}/bin")
    for tool in ("yt-dlp", "node", "ffmpeg", "ffprobe"): docker("cp", str(pathlib.Path(options.tools) / tool), f"{NAME}:{TOOLS}/bin/{tool}")
    docker("cp", str(HERE / "stub-downloader.sh"), f"{NAME}:{TOOLS}/stub")
    sh(f"sed -i 's/\\r$//' {TOOLS}/stub; for t in yt-dlp node ffmpeg ffprobe; do printf '#!/bin/sh\\nLD_LIBRARY_PATH=/lib exec /lib/ld-linux-x86-64.so.2 --library-path /lib {TOOLS}/bin/%s \"$@\"\\n' $t > {TOOLS}/$t; done; chmod -R 755 {TOOLS}")
    E["Tools"] = {t: sh(f"{TOOLS}/{t} {'-version' if t.startswith('ff') else '--version'} | head -1") for t in ("yt-dlp", "node", "ffmpeg", "ffprobe")}
    docker("restart", "--time", "20", NAME); ready()
    # The public status answers before plugins have finished loading.
    def loaded():
        try: return any(p["Id"].replace("-", "") == PLUGIN_ID for p in call("Plugins"))
        except (OSError, RuntimeError, ValueError): return False
    wait(loaded, 60, "plugin load")
    configure(PersonalYouTubeAlphaEnabled=True, PersonalYouTubeDownloaderPath=f"{TOOLS}/yt-dlp", PersonalYouTubeNodePath=f"{TOOLS}/node", PersonalYouTubeFfmpegPath=f"{TOOLS}/ffmpeg",
              PersonalYouTubeMaxVideos=5, PersonalYouTubeMaxVideoBytes=160 << 20, PersonalYouTubeMaxCollectionBytes=160 << 20, PersonalYouTubeMaxStorageBytes=2 << 30)
    restart()
    E["ServerVersion"] = call("System/Info")["Version"]
    check("Installed plugin is the tested build", sh("sha256sum /config/plugins/Emby.YouTubePlugin.dll").split()[0].upper() == E["PluginSHA256"])


def scenarios():
    a, b = Owner("g-a"), Owner("g-b")
    google(catalog={chan(1): [SMALL], chan(2): [SMALL], chan(3): [LARGE], chan(4): [PRIVATE], chan(5): [AGE]})
    if options.phases:
        a.save([chan(1)], "synthetic-ok"); b.save([chan(2)], "synthetic-ok"); a.until("Ready"); b.until("Ready")
    for name, phase in PHASES.items():
        if not options.phases or name in options.phases.split(","): phase(a, b)


def phase_g7(a, b):
    shared = "synthetic-shared-project-key"
    # --- G7 shared key, owner separation, retained active collection
    a.save([chan(1)], shared); b.save([chan(2)], shared)
    ja, jb = a.until("Ready", "Failed"), b.until("Ready", "Failed")
    check("G7 two owners with one shared key both publish through real tools", ja["State"] == jb["State"] == "Ready" and ja["LibraryId"] != jb["LibraryId"], A=ja["ErrorCode"], B=jb["ErrorCode"])
    log = google(); check("G7 shared key is neither cached nor merged between owners", len(log) == 4 and {r["key"] for r in log} == {shared}, Requests=len(log))
    isolated(a, b, "G7 A plays own bytes; B is denied"); isolated(b, a, "G7 B plays own bytes; A is denied")
    google(clear=True); restart(); a.login(); b.login()
    check("G7 restart keeps both active collections without Google requests", a.job()["State"] == b.job()["State"] == "Ready" and google() == [])
    isolated(a, b, "G7 A native collection after restart")
    # --- G7 rotation while Google answers late
    old, generation = a.videos()[0]["Id"], a.profile()["GenerationId"]
    google(modes={"synthetic-late": dict(delay=4000)}, clear=True)
    a.save([chan(1)], "synthetic-late"); a.until("Fetching"); time.sleep(1); a.save([chan(1)], "synthetic-rotated"); done = a.until("Ready", "Failed")
    log = google()
    check("G7 late catalog answer for the old key publishes nothing", done["State"] == "Ready" and len(a.videos()) == 1 and [r["key"] for r in log].count("synthetic-late") == 1 and [r["key"] for r in log].count("synthetic-rotated") == 2, Requests=[r["key"] for r in log])
    check("G7 old generation is revoked and B is unchanged", a.profile()["GenerationId"] != generation and a.bytes(old)[0] == 404 and b.job()["State"] == "Ready")
    isolated(b, a, "G7 B after A rotation")
    # --- G7 quota status for one owner
    google(modes={"synthetic-quota": dict(error="quotaExceeded"), "synthetic-invalid": dict(error="keyInvalid", status=400)}, clear=True)
    a.save([chan(1)], "synthetic-quota"); q = a.until("Failed"); a.save([chan(1)], "synthetic-invalid"); k = a.until("Failed")
    check("G7 quota and key failures reach only their owner", q["ErrorCode"] == "YouTubeQuotaExceeded" and k["ErrorCode"] == "YouTubeKeyRejected" and b.job()["State"] == "Ready" and "synthetic-" not in json.dumps([q, k]))


def phase_g1(a, b):
    # --- G1 endless body while B works
    google(modes={"synthetic-stall": dict(stall=True)}, clear=True)
    started = time.monotonic(); a.save([chan(1)], "synthetic-stall"); a.until("Fetching"); b.save([chan(2)]); jb = b.until("Ready", "Failed", seconds=60)
    check("G1 endless Google body for A does not delay B", jb["State"] == "Ready" and a.job()["State"] == "Fetching", BSeconds=round(time.monotonic() - started, 1))
    ja = a.until("Failed", "Ready", seconds=150)
    check("G1 endless body ends with an owner status after three attempts", ja["ErrorCode"] == "YouTubeUnavailable" and len(google()) >= 3, Seconds=round(time.monotonic() - started, 1))


def phase_g4(a, b):
    # --- G4 real provider failures
    a.save([chan(4)], "synthetic-ok"); p = a.until("Failed", "Ready"); a.save([chan(5)]); g = a.until("Failed", "Ready")
    check("G4 real private and age restricted videos give a sanitized owner status", p["ErrorCode"] == g["ErrorCode"] == "VideoLoginRequired" and staged() == 0, Private=p["ErrorCode"], Age=g["ErrorCode"])


def phase_g2(a, b):
    # --- G2 real tools: profile change, server kill, restart
    a.save([chan(3)]); a.until("Buffering"); live = wait(tools_alive, 30, "real tools"); wait(lambda: staged() > 0, 60, "staging"); a.save([chan(1)])
    done = a.until("Ready", "Failed"); check("G2 profile change ends the real yt-dlp/Node/FFmpeg tree", done["State"] == "Ready" and not set(live) & set(tools_alive()) and staged() == 0, Processes=len(live))
    a.save([chan(3)]); a.until("Buffering"); wait(lambda: staged() > 0, 60, "staging"); live, pid = tools_alive(), server_pid()
    sh(f"for p in {' '.join(map(str, live))}; do kill -STOP $p; done; kill -9 {pid}")  # Stopped tools model a tool that never ends.
    time.sleep(1); survivors = [p for p in live if p in tools_alive()]
    boot = sh("stat -c %Y /proc/1"); wait(lambda: sh("pidof EmbyServer || true") not in ("", str(pid)), 60, "server respawn")
    ready(); worker(); a.login(); b.login()
    check("G2 tools surviving a killed server are removed at start", survivors and wait(lambda: not set(survivors) & set(tools_alive()), 20, "orphans"), Survivors=len(survivors), SameContainer=sh("stat -c %Y /proc/1") == boot, NewServer=server_pid() != pid)
    done = a.until("Ready", "Failed"); check("G2 the interrupted job completes after restart without old staging", done["State"] == "Ready" and staged() == 0 and len(a.videos()) == 1, State=done["State"], Code=done["ErrorCode"], Staged=staged())
    isolated(a, b, "G2 recovered collection")


def phase_g5(a, b):
    # --- G5 full disk before and during native publication
    a.save([chan(1)]); a.until("Ready")
    fill = f"for d in {DATA}; do for s in 400 200 100 50 20 10 5 2 1; do while fallocate -l ${{s}}M $d/filler$s-$i 2>/dev/null; do i=$((i+1)); done; rm -f $d/filler$s-$i; done; dd if=/dev/zero of=$d/filler bs=4k 2>/dev/null; done; true"
    empty = f"rm -f {DATA}/filler*"
    sh(f"fallocate -l $(( $(df -Pk {DATA} | tail -1 | awk '{{print $4}}') - 1000 ))K {DATA}/filler"); a.save([chan(1)]); full = a.until("Failed", "Ready"); sh(empty)
    check("G5 physically full volume stops before download with its own code", full["ErrorCode"] == "StorageFull" and staged() == 0)
    a.save([chan(3)])
    # Freeze the server the moment its native copy exists, fill the volume, and
    # let it continue. Shell builtins only, so that the copy is still running.
    caught = sh(f"p={server_pid()}; end=$(($(date +%s)+150)); while :; do set -- {DATA}/media/{a.id}/*/*/*{LARGE}*; [ -s \"$1\" ] && break; n=$((n+1)); [ $((n%20000)) -eq 0 ] && [ $(date +%s) -gt $end ] && break; done; "
                f"kill -STOP $p; stat -c %s \"$1\"; stat -c %s $(find {DATA}/buffer -name '{LARGE}.mp4'); " + fill + "; kill -CONT $p").split()
    failed = a.until("Failed", "Ready"); left = sh(f"df -Pk {DATA} | tail -1 | awk '{{print $4}}'"); visible = len(a.videos())
    check("G5 disk filled during the native copy fails closed", int(caught[0]) < int(caught[1]) and failed["ErrorCode"] == "StorageFull" and visible == 0 and staged() == 0, State=failed["State"], Code=failed["ErrorCode"], FreeKB=left, CopiedOfTotal=caught)
    isolated(b, a, "G5 B plays while the volume is full")
    sh(empty); a.save([chan(1)]); done = a.until("Ready", "Failed")
    check("G5 the next save recovers and removes the partial copy", done["State"] == "Ready" and sh(f"find {DATA}/media -name '{LARGE}.mp4' | wc -l") == "0")
    # --- G5 media volume disappears and returns
    # Move media to a second real volume, as an administrator could, and mount
    # it in place. Only the server process restarts here, so mounts persist.
    def process():
        pid = server_pid(); sh(f"kill -TERM {pid}"); wait(lambda: sh("pidof EmbyServer || true") not in ("", str(pid)), 60, "server respawn"); ready(); worker(); a.login(); b.login()
    sh(f"cp -a {DATA}/media/. /media-volume/ && rm -rf {DATA}/media/* {DATA}/media/.media-volume.id"); sh(f"mount --bind /media-volume {DATA}/media", privileged=True); process()
    ja, jb = a.until("Ready", "Failed"), b.until("Ready", "Failed"); check("G5 collections work from a separate media volume", ja["State"] == jb["State"] == "Ready"); isolated(a, b, "G5 A from the separate volume")
    ga = a.profile()["GenerationId"]
    sh(f"umount -l {DATA}/media", privileged=True); check("G5 media volume detached", sh(f"find {DATA}/media -name '*.mp4' | wc -l") == "0")
    b.save([chan(2)]); lost = b.until("Failed", "Ready"); check("G5 missing volume gives its own status, not an empty budget", lost["ErrorCode"] == "StorageUnavailable")
    process(); at = time.monotonic(); kept = a.until("Failed", "Ready", seconds=60); settled = round(time.monotonic() - at, 1)
    check("G5 restart without the volume does not retire A", a.profile()["GenerationId"] == ga and kept["ErrorCode"] == "StorageUnavailable", State=kept["State"], SettledSeconds=settled)
    sh(f"mount --bind /media-volume {DATA}/media", privileged=True); process()
    ja, jb = a.until("Ready", "Failed"), b.until("Ready", "Failed"); check("G5 returned volume restores A unchanged and lets B refresh", ja["State"] == jb["State"] == "Ready" and a.profile()["GenerationId"] == ga)
    isolated(a, b, "G5 A after the volume returned"); isolated(b, a, "G5 B after the volume returned")
    sh(f"umount -l {DATA}/media", privileged=True); sh(f"cp -a /media-volume/. {DATA}/media/"); process(); a.until("Ready"); b.until("Ready")


def phase_g6(a, b):
    # --- G6 load and fairness
    sh(f"cp $(find {DATA}/media -name '{SMALL}.mp4' | head -1) {TOOLS}/sample.mp4"); configure(PersonalYouTubeDownloaderPath=f"{TOOLS}/stub", PersonalYouTubeMaxVideos=100, PersonalYouTubeMaxVideoBytes=2 << 20, PersonalYouTubeMaxCollectionBytes=64 << 20)
    restart(); a.login(); b.login()  # The worker reads its settings at start.
    big = Owner("g-big"); small = [Owner(f"g-load-{n:02d}") for n in range(options.owners)]
    ids = lambda c, n: [f"{c:03d}{i:08d}" for i in range(n)]
    google(catalog={**{chan(100 + n): ids(n, 3) for n in range(100)}, chan(50): ids(900, 5000), chan(1): [SMALL], chan(2): [SMALL]}, clear=True)
    before = server_usage(); started = time.monotonic(); big.save([chan(50)], "load-big"); big.until("Buffering")
    for n, o in enumerate(small): o.save([chan(100 + n), chan(101 + n)], "load-" + o.name)
    finished, peak, sizes = {}, dict(before), []
    while len(finished) < len(small) + 1 and time.monotonic() - started < 1500:
        for o in [big, *small]:
            if o.name in finished: continue
            j = o.job()
            if j["State"] in ("Ready", "Failed"): finished[o.name] = (round(time.monotonic() - started, 1), j["State"], j["ErrorCode"], j["TotalVideos"])
        u = server_usage(); peak = {k: max(peak[k], u[k]) for k in u}; time.sleep(.5)
    if options.phases: print(sorted(finished.items(), key=lambda v: v[1][0]), flush=True)
    after = server_usage(); others = [finished[o.name] for o in small if o.name in finished]
    check("G6 all owners finish in the actual JobRuntime", len(finished) == len(small) + 1 and all(v[1] == "Ready" for v in finished.values()), Failures=[v for v in finished.values() if v[1] != "Ready"])
    check("G6 a 100-video owner does not hold up smaller owners", finished["g-big"][3] == 100 and all(v[0] < finished["g-big"][0] for v in others), Big=finished["g-big"][0], FirstOther=min(v[0] for v in others), LastOther=max(v[0] for v in others), Videos=sum(v[3] for v in finished.values()))
    check("G6 server resources stay bounded", peak["RssMB"] < 1800 and peak["Threads"] < before["Threads"] + 60, Before=before, Peak=peak, After=after)
    log = google(); per = {}
    for r in log: per[r["key"]] = per.get(r["key"], 0) + 1
    check("G6 request use is proportional to the selection", per["load-big"] == 4 and all(per["load-" + o.name] == 4 for o in small), BigRequests=per["load-big"])
    isolated(small[0], small[1], "G6 owner separation after load")
    google(catalog={**{chan(200 + n): [f"{n:03d}00000000"] for n in range(100)}}, clear=True); small[0].save([chan(200 + n) for n in range(100)]); wide = small[0].until("Ready", "Failed", seconds=400)
    check("G6 one owner with 100 channels publishes one video from each", wide["State"] == "Ready" and wide["TotalVideos"] == 100 and len(small[0].videos()) == 100, Requests=len(google()))
    for _ in range(40): small[1].save([chan(102), chan(103)])
    google(catalog={chan(102): ids(2, 3), chan(103): ids(3, 3)}); small[1].save([chan(102), chan(103)]); last = small[1].until("Ready", "Failed", seconds=200)
    files = int(sh(f"find {DATA}/media/{small[1].id} -name '*.mp4' | wc -l")); generations = int(sh(f"find {DATA}/media/{small[1].id} -mindepth 2 -maxdepth 2 -type d | wc -l")); visible = len(small[1].videos())
    check("G6 repeated saves end with one current collection", last["State"] == "Ready" and last["ProfileRevision"] == small[1].profile()["Revision"] and visible == files == 6 and generations == 1, State=last["State"], Code=last["ErrorCode"], Visible=visible, Files=files, Generations=generations)


def phase_end(a, b):
    # --- final revocation and cleanup through the product
    video = a.videos()[0]["Id"]; a.delete(); a.until("Deleted")
    check("Deletion revokes and removes A", a.bytes(video)[0] == 404 and sh(f"find {DATA}/media/{a.id} -name '*.mp4' 2>/dev/null | wc -l") == "0" and staged() == 0)
    logs = sh("cat /config/logs/*.txt"); check("Server log contains no test key or tool text", "synthetic-shared" not in logs and "synthetic-private-detail" not in logs and "confirm your age" not in logs)


PHASES = dict(G7=phase_g7, G1=phase_g1, G4=phase_g4, G2=phase_g2, G5=phase_g5, G6=phase_g6, END=phase_end)


def main():
    E["StartedUTC"] = datetime.datetime.now(datetime.timezone.utc).isoformat()
    try: setup(); scenarios(); E["Completed"] = not options.phases; E["Phases"] = options.phases or "all"
    except BaseException as error:
        E["Failure"] = f"{type(error).__name__}: {error}"; print("FAILED", E["Failure"])
        (WORK / "server.log").write_text(docker("exec", NAME, "/bin/sh", "-c", "cat /config/logs/embyserver.txt; find /config -iname '*youtube*' -name '*.log' -exec tail -200 {} +; ls -la /config/logs /config/data/youtube-personal", check=False), encoding="utf-8")
    finally:
        for name in (NAME, GOOGLE): docker("rm", "-f", "-v", name, check=False)
        for v in VOLUMES: docker("volume", "rm", v, check=False)
        docker("network", "rm", NET, check=False); shutil.rmtree(WORK / "c", ignore_errors=True)
        E["Cleanup"] = dict(ContainersGone=not {NAME, GOOGLE} & set(docker("ps", "-a", "--format", "{{.Names}}").splitlines()), VolumesGone=not set(VOLUMES) & set(docker("volume", "ls", "--format", "{{.Name}}").splitlines()), NetworkGone=NET not in docker("network", "ls", "--format", "{{.Name}}").splitlines())
        E["FinishedUTC"] = datetime.datetime.now(datetime.timezone.utc).isoformat()
        pathlib.Path(options.output).write_text(json.dumps(E, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    sys.exit(0 if E["Completed"] else 1)


if __name__ == "__main__": main()
