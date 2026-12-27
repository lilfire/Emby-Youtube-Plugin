"""Chapter G on an actual, separate Windows Emby 4.10.1.0.

A copy of the portable server runs with a new, empty data directory on loopback
only. The unmodified plugin uses its own configuration, JobRuntime, publication
and real YouTube downloads. Its catalog client is sent to a synthetic Google
inside the test process. Machine settings are not changed. A physically full
disk and a detached volume are covered by the Linux run, not here.
"""
import argparse, datetime, hashlib, json, os, pathlib, secrets, shutil, subprocess, sys, time

parser = argparse.ArgumentParser(description=__doc__)
for name in ("server", "yt-dlp", "node", "ffmpeg"): parser.add_argument("--" + name, required=True)
parser.add_argument("--output")
o = parser.parse_args()
sys.argv = [sys.argv[0], "--tools", "unused"]
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import importlib
n = importlib.import_module("Test-Native")

HERE, REPO = n.HERE, n.REPO
WORK = HERE / "bin/windows"; DATA = WORK / "data"; PERSONAL = DATA / "data/youtube-personal"; EXE = WORK / "system/EmbyServer.exe"
E = dict(Completed=False, Failure=None, Platform="Windows x64", Observations=n.ROWS, Scope=__doc__.strip())
server = fake = None
HIDDEN = 0x08000000


def start():
    global server
    # Starting with the plugin briefly commits about 2.7 GB. On a shared desktop
    # with less than that free, both the server and other programs may fail.
    free = int(subprocess.run(["powershell", "-NoProfile", "-Command", "[int]((Get-CimInstance Win32_OperatingSystem).FreeVirtualMemory/1KB)"], capture_output=True, text=True, creationflags=HIDDEN).stdout)
    if free < 4096: raise RuntimeError(f"Only {free} MB virtual memory is free; at least 4096 MB is required")
    environment = dict(os.environ, DOTNET_STARTUP_HOOKS=str(HERE / "GoogleRedirect/bin/Release/net8.0/GoogleRedirect.dll"), DOTNET_GCHeapHardLimit="0x20000000")
    # The server updates bundled add-ons after start; the personal gates accept
    # only the audited DLNA build, so every start uses the server's own copy.
    shutil.copy(EXE.parent / "plugins/Emby.Dlna.dll", DATA / "plugins/Emby.Dlna.dll")
    log = open(WORK / "stdout.log", "ab")
    server = subprocess.Popen([str(EXE), "-programdata", str(DATA), "-noautorunwebapp", "-nosplash", "-service"], cwd=EXE.parent, env=environment, stdout=log, stderr=log, stdin=subprocess.DEVNULL, creationflags=HIDDEN)
    n.ready()


def stop():
    if server is None or server.poll() is not None: return
    try: n.call("System/Shutdown", {})
    except (OSError, RuntimeError): pass
    try: server.wait(20)
    except subprocess.TimeoutExpired: server.kill(); server.wait(10)


def restart(): stop(); start(); n.worker()


def processes():
    """Tools of this storage root only, as (process id, name)."""
    script = "Get-CimInstance Win32_Process | ? { $_.CommandLine -and $_.CommandLine.Replace('/','\\').Contains('%s') -and $_.Name -in 'yt-dlp.exe','node.exe','ffmpeg.exe','ffprobe.exe' } | ForEach-Object { \"$($_.ProcessId) $($_.Name)\" }" % str(PERSONAL)
    text = subprocess.run(["powershell", "-NoProfile", "-Command", script], capture_output=True, text=True, creationflags=HIDDEN).stdout
    return {int(line.split()[0]): line.split()[1] for line in text.splitlines() if line.strip()}


def files(owner=""): return [p for p in (PERSONAL / "media" / owner).rglob("*.mp4")] if (PERSONAL / "media" / owner).exists() else []
def staged(): return sum(p.is_file() for p in (PERSONAL / "buffer").rglob("*")) if (PERSONAL / "buffer").exists() else 0


def usage():
    text = subprocess.run(["powershell", "-NoProfile", "-Command", f"$p=Get-Process -Id {server.pid}; \"$([int]($p.WorkingSet64/1MB)) $($p.Threads.Count)\""], capture_output=True, text=True, creationflags=HIDDEN).stdout.split()
    return dict(WorkingSetMB=int(text[0]), Threads=int(text[1]))


n.restart, n.staged = restart, staged
n.E = E


def setup():
    global fake
    assert subprocess.run(["powershell", "-NoProfile", "-Command", "@(Get-NetTCPConnection -State Listen | ? LocalPort -in 18197,18198,18199).Count"], capture_output=True, text=True).stdout.strip() == "0", "A test port is in use"
    source = pathlib.Path(o.server).resolve(); assert (source / "EmbyServer.exe").exists()
    if WORK.exists(): shutil.rmtree(WORK)
    WORK.mkdir(parents=True); shutil.copytree(source, WORK / "system")
    (DATA / "config").mkdir(parents=True); (DATA / "plugins").mkdir()
    (DATA / "config/system.xml").write_text("""<?xml version="1.0"?>
<ServerConfiguration xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
  <EnableAutoUpdate>false</EnableAutoUpdate><RunAtStartup>false</RunAtStartup><EnableUPnP>false</EnableUPnP>
  <PublicPort>18197</PublicPort><HttpServerPortNumber>18197</HttpServerPortNumber><HttpsPortNumber>18196</HttpsPortNumber><PublicHttpsPort>18196</PublicHttpsPort>
  <EnableHttps>false</EnableHttps><AutoRunWebApp>false</AutoRunWebApp><EnableRemoteAccess>false</EnableRemoteAccess><EnableAutomaticRestart>false</EnableAutomaticRestart>
  <LocalNetworkSubnets><string>127.0.0.0/8</string></LocalNetworkSubnets><LocalNetworkAddresses><string>127.0.0.1</string></LocalNetworkAddresses>
</ServerConfiguration>""", encoding="utf-8")
    plugin = REPO / "bin/Release/net6.0/Emby.YouTubePlugin.dll"; shutil.copy(plugin, DATA / "plugins")
    E["PluginSHA256"] = hashlib.sha256(plugin.read_bytes()).hexdigest().upper(); E["GitHead"] = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=REPO, text=True).strip()
    fake = subprocess.Popen([o.node, str(HERE / "fake-google.js")], env=dict(os.environ, PLAIN_PORT="18199", CONTROL_PORT="18198"), creationflags=HIDDEN)
    start(); password = secrets.token_urlsafe(24)
    n.call("Startup/User", dict(Name="g-admin", Password=password), token=""); n.call("Startup/RemoteAccess", dict(EnableAutomaticPortMapping=False), token=""); n.call("Startup/Complete", {}, token="")
    n.ADMIN = n.call("Users/AuthenticateByName", dict(Username="g-admin", Pw=password), token="")["AccessToken"]
    n.wait(lambda: any(p["Id"].replace("-", "") == n.PLUGIN_ID for p in n.call("Plugins")), 60, "plugin load")
    n.configure(PersonalYouTubeAlphaEnabled=True, PersonalYouTubeDownloaderPath=getattr(o, "yt_dlp"), PersonalYouTubeNodePath=o.node, PersonalYouTubeFfmpegPath=o.ffmpeg,
                PersonalYouTubeMaxVideos=5, PersonalYouTubeMaxVideoBytes=160 << 20, PersonalYouTubeMaxCollectionBytes=160 << 20, PersonalYouTubeMaxStorageBytes=2 << 30)
    restart(); E["ServerVersion"] = n.call("System/Info")["Version"]
    n.check("Installed plugin is the tested build", hashlib.sha256((DATA / "plugins/Emby.YouTubePlugin.dll").read_bytes()).hexdigest().upper() == E["PluginSHA256"])


def scenarios():
    a, b = n.Owner("g-a"), n.Owner("g-b"); chan, check = n.chan, n.check
    ids = lambda c, count: [f"{c:03d}{i:08d}" for i in range(count)]
    n.google(catalog={chan(1): [n.SMALL], chan(2): [n.SMALL], chan(3): [n.LARGE], chan(4): [n.PRIVATE], chan(5): [n.AGE]})
    n.phase_g7(a, b); n.phase_g1(a, b); n.phase_g4(a, b)
    # --- G2
    a.save([chan(3)]); a.until("Buffering"); live = n.wait(processes, 60, "real tools"); a.save([chan(1)]); done = a.until("Ready", "Failed")
    check("G2 profile change ends the real tool tree", done["State"] == "Ready" and not set(live) & set(processes()) and staged() == 0, Tools=sorted(live.values()))
    a.save([chan(3)]); a.until("Buffering"); live = n.wait(processes, 60, "real tools"); n.wait(lambda: staged() > 0, 60, "staging")
    server.kill(); server.wait(10); time.sleep(1); left = set(live) & set(processes())
    check("G2 killing the server also ends its tools", not left, Tools=sorted(live.values()), StagedLeft=staged())
    start(); n.worker(); a.login(); b.login(); done = a.until("Ready", "Failed")
    check("G2 the interrupted job completes after restart without old staging", done["State"] == "Ready" and staged() == 0, Code=done["ErrorCode"]); n.isolated(a, b, "G2 recovered collection")
    # --- G5: a file that another program holds open
    held = files(b.id)[0]; script = f"$f=[IO.File]::Open('{held}','Open','Read','Read'); 'held'; [Console]::In.ReadLine() | Out-Null; $f.Dispose()"
    lock = subprocess.Popen(["powershell", "-NoProfile", "-Command", script], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, creationflags=HIDDEN)
    try:
        assert lock.stdout.readline().strip() == "held"; b.save([chan(2)]); blocked = b.until("Ready", "Failed"); a.save([chan(1)]); other = a.until("Ready", "Failed")
        check("G5 a locked old file affects only its owner", other["State"] == "Ready" and held.exists(), B=blocked["State"], BCode=blocked["ErrorCode"])
    finally: lock.communicate("\n", timeout=20)
    b.save([chan(2)]); done = b.until("Ready", "Failed"); check("G5 the next save removes the released file", done["State"] == "Ready" and not held.exists() and len(files(b.id)) == 1, Code=done["ErrorCode"])
    # --- G6: real tools, several owners at once, one of them larger
    n.google(catalog={chan(1): [n.SMALL], chan(2): [n.SMALL], chan(6): [n.SMALL, n.LARGE]})
    owners = [n.Owner(f"g-w{i}") for i in range(4)]; before = usage(); began = time.monotonic(); owners[0].save([chan(6)], "win-large"); owners[0].until("Buffering")
    for x in owners[1:]: x.save([chan(1)], "win-" + x.name)
    finished, peak = {}, dict(before)
    while len(finished) < 4 and time.monotonic() - began < 400:
        for x in owners:
            j = x.job()
            if x.name not in finished and j["State"] in ("Ready", "Failed"): finished[x.name] = [round(time.monotonic() - began, 1), j["State"], j["ErrorCode"]]
        u = usage(); peak = {k: max(peak[k], u[k]) for k in u}
    check("G6 several owners finish through the actual JobRuntime", len(finished) == 4 and all(v[1] == "Ready" for v in finished.values()), Finished=finished, Before=before, Peak=peak)
    n.isolated(owners[1], owners[2], "G6 owner separation after parallel work")
    # --- deletion
    video = a.videos()[0]["Id"]; a.delete(); a.until("Deleted"); check("Deletion revokes and removes A", a.bytes(video)[0] == 404 and not files(a.id) and staged() == 0)
    logs = "".join(p.read_text(encoding="utf-8", errors="replace") for p in [*(DATA / "logs").glob("*.txt"), *DATA.rglob("youtube-plugin.log")])
    check("Server logs contain no test key or tool text", not any(x in logs for x in ("synthetic-shared", "synthetic-private-detail", "confirm your age")))


try:
    E["StartedUTC"] = datetime.datetime.now(datetime.timezone.utc).isoformat(); setup(); scenarios(); E["Completed"] = True
except BaseException as error:
    E["Failure"] = f"{type(error).__name__}: {error}"; print("FAILED", E["Failure"])
finally:
    stop()
    if fake: fake.kill(); fake.wait(10)
    time.sleep(1); left = processes()
    if E["Completed"]: shutil.rmtree(WORK, ignore_errors=True)
    E["Cleanup"] = dict(ServerStopped=server is None or server.poll() is not None, ToolsLeft=len(left), DataRemoved=not WORK.exists())
    E["FinishedUTC"] = datetime.datetime.now(datetime.timezone.utc).isoformat()
    pathlib.Path(o.output or HERE / "WINDOWS-NATIVE-EVIDENCE.json").write_text(json.dumps(E, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
sys.exit(0 if E["Completed"] else 1)
