"""C4 on Linux: content attestation against in-place overwrite and rename/inode
swaps of private derived asset cache files and originals, on actual Linux Emby.

Reuses the isolated native fixture from PrivateInventory/LinuxBarrier with its
own container, internal network, relay and port. Synthetic A/B content only;
no Google, no production mounts. Mutations are administrator fault injection.
"""
import base64
import concurrent.futures
import hashlib
import importlib.util
import json
import pathlib
import time
import urllib.error
import urllib.request

HERE = pathlib.Path(__file__).resolve().parent
ORIGIN = HERE.parent / "PrivateInventory/LinuxBarrier/Test-NativeServer.py"
spec = importlib.util.spec_from_file_location("native", ORIGIN)
n = importlib.util.module_from_spec(spec)
SETUP = ORIGIN.read_text(encoding="utf-8-sig")
# C does not depend on the separate Linux source barrier (another chapter's
# work); record its state instead of requiring it as a precondition.
BARRIER = 'check("Linux production list gate and barrier installed", state["Installed"] and state["SourceBarrierInstalled"],'
if BARRIER in SETUP:
    SETUP = SETUP.replace(BARRIER, 'check("Linux production list gate installed (source barrier recorded, not required by C)", state["Installed"],')
# The shared list matrix belongs to other chapters' gates; C runs only its follow-up.
MATRIX = '        matrix(subjects, "Active")\n        if FOLLOW_UP is not None:'
if MATRIX in SETUP:
    SETUP = SETUP.replace(MATRIX, '        if FOLLOW_UP is None:\n            matrix(subjects, "Active")\n        if FOLLOW_UP is not None:')
exec(compile(SETUP, str(ORIGIN), "exec"), n.__dict__)
n.NAME = "emby-youtube-c-linux-assets"
n.RELAY = n.NAME + "-http"
n.PORT = 18132
n.BASE = f"http://127.0.0.1:{n.PORT}/emby/"
n.BIN = HERE / "bin/linux-assets"
n.OUTPUT = HERE / "LINUX-ASSETS-EVIDENCE.json"
n.EVIDENCE["SharedListMatrix"] = "Not run in C; covered by the owning chapters"
n.EVIDENCE["Scope"] = ("Actual Linux Emby 4.10.1.0 in Docker, production asset gates with content attestation. "
    "Synthetic images/subtitles; cache files overwritten in place or replaced by rename (new inode), "
    "before production, after the production writer check and during a transfer.")


def sha(data):
    return hashlib.sha256(data).hexdigest().upper()


def sh(command):
    return n.docker("exec", n.NAME, "/bin/sh", "-c", command)


def fetch_bytes(container_path, name):
    local = n.BIN / name
    n.docker("cp", f"{n.NAME}:{container_path}", str(local))
    return local.read_bytes()


def put_bytes(data, container_path, name):
    local = n.BIN / name
    local.write_bytes(data)
    n.docker("cp", str(local), f"{n.NAME}:{container_path}")


def upload(item, kind, data):
    request = urllib.request.Request(n.BASE + f"Items/{item}/Images/{kind}", data=base64.b64encode(data), method="POST",
        headers={"X-Emby-Token": n.ADMIN, "Content-Type": "image/png",
                 "Authorization": 'MediaBrowser Client="C linux assets", Device="Isolated", DeviceId="c-linux", Version="1"'})
    with urllib.request.urlopen(request, timeout=35) as response:
        response.read()


def get(path, subject):
    status, raw, headers = n.request(path, token=subject["Token"])
    return status, raw


def get_marked(path, subject):
    """Request marked for the fixture's actual writer pause seam."""
    request = urllib.request.Request(n.BASE + path, headers={"X-Emby-Token": subject["Token"], "X-Isolated-Reference-Gate": "before-write"})
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            return response.status, response.read()
    except urllib.error.HTTPError as error:
        return error.code, error.read()
    except OSError:
        return 0, b""


def cache_file(data):
    """Unique actual native cache file holding exactly these bytes."""
    digest = sha(data).lower()
    out = sh("find /config/cache/images /config/cache/subtitles -type f -exec sha256sum {} + 2>/dev/null | grep '^" + digest + " ' | cut -c67-")
    paths = [line for line in out.splitlines() if line.strip()]
    assert len(paths) == 1, f"cache file candidates: {len(paths)}"
    return paths[0]


def original_file(item, data):
    """The item's registered Backdrop path, verified to hold these bytes."""
    images = [i for i in n.call(f"Items/{item}/Images") if i["ImageType"] == "Backdrop" and i.get("ImageIndex", 0) == 0]
    assert len(images) == 1
    path = images[0]["Path"]
    assert sh(f"sha256sum '{path}'").split()[0].upper() == sha(data)
    return path


def stream_with(path, subject, during):
    """Read the first chunk, run `during`, then read the rest."""
    request = urllib.request.Request(n.BASE + path, headers={"X-Emby-Token": subject["Token"]})
    with urllib.request.urlopen(request, timeout=60) as response:
        length = int(response.headers.get("Content-Length", "0"))
        body = response.read(65536)
        during()
        failed = False
        try:
            while True:
                chunk = response.read(65536)
                if not chunk:
                    break
                body += chunk
        except OSError:
            failed = True
    return dict(Status=response.status, Length=length, Received=len(body), Failed=failed, Hash=sha(body))


def follow(subjects):
    a, b = subjects["a"], subjects["b"]
    n.EVIDENCE["CFollowUpHarnessSHA256"] = sha(pathlib.Path(__file__).read_bytes())
    for owner, subject in subjects.items():
        color = "blue" if owner == "a" else "red"
        sh(f"/bin/ffmpeg -hide_banner -loglevel error -f lavfi -i color=c={color}:s=160x90 -frames:v 1 -update 1 -y /tmp/c-{owner}.png")
        upload(subject["Video"], "Primary", fetch_bytes(f"/tmp/c-{owner}.png", f"primary-{owner}.png"))
        sh(f"/bin/ffmpeg -hide_banner -loglevel error -f lavfi -i 'nullsrc=s=2000x2000,geq=random(1)*255:random(2)*255:random(3)*255' "
           f"-frames:v 1 -update 1 -y /tmp/c-large-{owner}.png")
        subject["Large"] = fetch_bytes(f"/tmp/c-large-{owner}.png", f"large-{owner}.png")
        upload(subject["Video"], "Backdrop", subject["Large"])
        sh(f"printf '1\\n00:00:00,000 --> 00:00:05,000\\nPrivateSubtitle_{owner}_native_media\\n' > "
           f"'{n.MEDIA}/{owner}/PrivateNativeVideo_{owner}_client.en.srt'")
        n.call(f"Items/{subject['Library']['ItemId']}/Refresh?Recursive=true&MetadataRefreshMode=FullRefresh&ImageRefreshMode=ValidationOnly", {})
    for owner, subject in subjects.items():
        deadline = time.monotonic() + 60
        while True:
            info = n.call(f"Items/{subject['Video']}/PlaybackInfo", {}, token=subject["Token"])
            source = info["MediaSources"][0]
            subs = [s for s in source["MediaStreams"] if s["Type"] == "Subtitle" and s.get("IsExternal")]
            if len(subs) == 1:
                break
            assert time.monotonic() < deadline, "sidecar scan deadline"
            time.sleep(.3)
        subject["Image"] = f"Items/{subject['Video']}/Images/Primary?MaxWidth=80&MaxHeight=45&Format=png"
        subject["Subtitle"] = f"Videos/{subject['Video']}/{source['Id']}/Subtitles/{subs[0]['Index']}/Stream.vtt"
        subject["Original"] = f"Items/{subject['Video']}/Images/Backdrop/0"
    baseline = {}
    for owner, subject in subjects.items():
        other = b if owner == "a" else a
        for kind in ("Image", "Subtitle"):
            status, raw = get(subject[kind], subject)
            foreign, _ = get(subject[kind], other)
            text_ok = kind == "Image" or f"PrivateSubtitle_{owner}_native_media".encode() in raw
            n.check(f"C Linux {kind} owner {owner} and foreign denial", status == 200 and len(raw) > 0 and text_ok and foreign == 404,
                    Status=status, Foreign=foreign)
            baseline[(owner, kind)] = raw
    for kind in ("Image", "Subtitle"):
        a_bytes, b_bytes = baseline[("a", kind)], baseline[("b", kind)]
        assert sha(a_bytes) != sha(b_bytes)
        target = cache_file(a_bytes)
        put_bytes(b_bytes, "/tmp/c-b.bin", f"b-{kind}.bin")
        stamp = sh(f"stat -c %Y '{target}'")

        def a_result(label, **extra):
            status, raw = get(a["Image" if kind == "Image" else "Subtitle"], a)
            foreign = sha(raw) == sha(b_bytes) or b"PrivateSubtitle_b_native_media" in raw
            own = status == 200 and (sha(raw) == sha(a_bytes) or (kind == "Subtitle" and b"PrivateSubtitle_a_native_media" in raw))
            n.check(label, not foreign and (status == 404 or own), Status=status, OwnContent=own, ForeignContent=foreign, **extra)

        sh(f"cat /tmp/c-b.bin > '{target}' && touch -d @{stamp} '{target}'")
        a_result(f"C Linux {kind} cache overwritten in place with B bytes")
        sh(f"cp /tmp/c-b.bin '{target}.swap' && touch -d @{stamp} '{target}.swap' && mv -f '{target}.swap' '{target}'")
        inode_changed = True
        a_result(f"C Linux {kind} cache replaced by rename (new inode) with B bytes", RenameSwap=inode_changed)
        # Rename swap after the actual production writer authorization check.
        timing = "PersonalChannelsFixture/NativeReferenceWriteGate"
        n.call(timing, dict(OwnerUserId=a["Id"], Asset=kind, AfterCheck=True))
        with concurrent.futures.ThreadPoolExecutor() as pool:
            pending = pool.submit(get_marked, a[kind], a)
            try:
                deadline = time.monotonic() + 10
                while not n.call(timing)["Active"]:
                    assert time.monotonic() < deadline, "writer did not pause"
                    time.sleep(.05)
                current = cache_file(a_bytes) if True else target
                sh(f"cp /tmp/c-b.bin '{current}.swap' && mv -f '{current}.swap' '{current}'")
            finally:
                n.call(timing, dict(Release=True))
            status, raw = pending.result(timeout=30)
        foreign = sha(raw) == sha(b_bytes) or b"PrivateSubtitle_b_native_media" in raw
        n.check(f"C Linux {kind} rename swap after writer check never delivers B", not foreign and status in (0, 200, 404),
                Status=status, OwnContent=status == 200 and not foreign)
        a_result(f"C Linux {kind} next request after post-check rename swap")
    # Rename A's large original while its body is being sent: one handle, one inode.
    target = original_file(a["Video"], a["Large"])
    sh(f"cp '{target}' /tmp/c-a-large.bak")
    put_bytes(b["Large"], "/tmp/c-b-large.png", "b-large.png")
    result = stream_with(a["Original"], a, lambda: sh(f"cp /tmp/c-b-large.png '{target}.swap' && mv -f '{target}.swap' '{target}'"))
    sh(f"mv -f /tmp/c-a-large.bak '{target}'")
    n.check("C Linux original renamed during transfer: body is exactly the opened A original",
            result["Status"] == 200 and not result["Failed"] and result["Received"] == result["Length"] and result["Hash"] == sha(a["Large"]),
            Received=result["Received"], Length=result["Length"])
    status, raw = get(a["Original"], a)
    n.check("C Linux original after restore owner control", status == 200 and sha(raw) == sha(a["Large"]), Status=status)
    status, raw = get(a["Original"], b)
    n.check("C Linux original foreign denial", status == 404 and sha(raw) != sha(a["Large"]), Status=status)
    state = n.call("PersonalChannelsFixture/ProductionServiceGate")
    n.EVIDENCE["AssetSources"] = state["Production"]["AssetSources"] if "Production" in state else state.get("AssetSources")


n.FOLLOW_UP = follow
n.PLUGIN_PATH = (HERE.parents[2] / "bin/Release/net6.0/Emby.YouTubePlugin.dll").resolve()
n.main()
