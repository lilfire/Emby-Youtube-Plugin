"""J4/J5: non-root service account, other OS user, tools and native recreate.

Actual Linux Emby 4.10.1.0 in an isolated container (own name, internal network,
loopback relay). Synthetic profiles/media only; no Google, no production mounts.
Run Fetch-Tools.py first. --platform linux/arm64 runs the same matrix emulated.
"""
import argparse
import hashlib
import importlib.util
import json
import pathlib
import subprocess

HERE = pathlib.Path(__file__).resolve().parent
ORIGIN = HERE.parent / "PrivateInventory/LinuxBarrier/Test-NativeServer.py"
TOOLS = HERE / "bin/tools"
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--platform", default="linux/amd64")
parser.add_argument("--uid", type=int, default=1000)
parser.add_argument("--matrix-only", action="store_true", help="Skip tool/recreate phases (ARM64 emulation)")
options = parser.parse_args()
ARM = options.platform == "linux/arm64"
SERVICE = f"{options.uid}:{options.uid}"
OTHER = "2000:2000"

spec = importlib.util.spec_from_file_location("native", ORIGIN)
n = importlib.util.module_from_spec(spec)
code = ORIGIN.read_text(encoding="utf-8-sig")
code = code.replace('Channels=["UC" + owner * 22]', 'Channels=["UC" + owner * 22], ApiKey="isolated-not-a-google-key"')
code = code.replace('"--env", "UID=0", "--env", "GID=0", IMAGE)',
                    f'"--env", "UID={options.uid}", "--env", "GID={options.uid}", "--platform", "{options.platform}", IMAGE)')
if ARM:  # qemu emulation: allow slower startup and scans, never retry access checks.
    code = code.replace("deadline = time.monotonic() + 90", "deadline = time.monotonic() + 600")
    code = code.replace("deadline = time.monotonic() + 45", "deadline = time.monotonic() + 600")
    code = code.replace("timeout=35)", "timeout=180)")
assert f"UID={options.uid}" in code
exec(compile(code, str(ORIGIN), "exec"), n.__dict__)
n.IMAGE = "sha256:997e8c1ea1fde7d303eb455143e7be77dc4f20cb06acb11ffdcbcfaa87186ec2"  # multi-arch 4.10.1.0 index
n.NAME = "emby-youtube-j-platform-" + ("arm64" if ARM else "amd64")
n.RELAY = n.NAME + "-http"
n.PORT = 18133 if ARM else 18132
n.BASE = f"http://127.0.0.1:{n.PORT}/emby/"
n.BIN = HERE / ("bin/platform-arm64" if ARM else "bin/platform")
n.OUTPUT = HERE / ("LINUX-ARM64-EVIDENCE.json" if ARM else "LINUX-PLATFORM-EVIDENCE.json")
n.EVIDENCE.update(Image=n.IMAGE, Platform=options.platform, ServiceAccount=SERVICE, OtherOsUser=OTHER,
                  Scope="Actual Linux Emby 4.10.1.0 as non-root service account; synthetic profiles/media; "
                        + ("qemu-emulated ARM64; " if ARM else "") + "no Google, no production mounts.")
PLUGIN = "b2c3d4e5f6a74b5c9d0e1f2a3b4c5d6e"
PERSONAL = "/config/data/youtube-personal"
TOOLDIR = "/config/personal-tools"


def sh(script, user=None):
    args = ["exec"] + (["-u", user] if user else []) + [n.NAME, "/bin/sh", "-c", script]
    result = subprocess.run(["docker", *args], capture_output=True, text=True, encoding="utf-8", errors="replace")
    return result.returncode, result.stdout.strip(), result.stderr.strip()


def server_identity():
    code_, out, _ = sh("p=$(pidof EmbyServer); stat -c '%u:%g' /proc/$p")
    return out


def tree_modes():
    _, out, _ = sh(f"find {PERSONAL} -exec stat -c '%a %u %g %F %n' {{}} \\;")
    rows = []
    for line in out.splitlines():
        mode, uid, gid, *kind, name = line.split(" ")
        relative = name[len(PERSONAL):] or "/"
        rows.append(dict(Mode=mode, Uid=int(uid), Gid=int(gid), Kind=" ".join(kind), Path=relative))
    return rows


def readable_by_other(path):
    code_, _, _ = sh(f"cat '{path}' > /dev/null", user=OTHER)
    return code_ == 0


def tool_versions(user):
    probes = {"yt-dlp": "yt-dlp --version", "node": "node --version", "ffmpeg": "ffmpeg -hide_banner -version",
              "ffprobe": "ffprobe -hide_banner -version"}
    result = {}
    for tool, command in probes.items():
        # Same environment stripping as production VideoBuffer children.
        code_, out, err = sh(f"cd {TOOLDIR} && env -u LD_LIBRARY_PATH -u LD_PRELOAD ./{command}", user=user)
        result[tool] = dict(ExitCode=code_, Output=out.splitlines()[0][:120] if out else "", Error=err[-160:] if code_ else "")
    return result


def status():
    return n.call("YouTubePlugin/PersonalServerStatus")


def configure(**paths):
    url = f"Plugins/{PLUGIN}/Configuration"
    configuration = n.call(url)
    configuration.update(paths)
    n.call(url, configuration)


def recreate(volume):
    identity = json.loads(n.docker("inspect", n.NAME))[0]
    assert identity["Config"]["Labels"]["purpose"] == n.NAME
    n.docker("stop", "--time", "15", n.NAME)
    n.docker("rm", n.NAME)  # keep the persistent volume
    n.docker("create", "--name", n.NAME, "--label", f"purpose={n.NAME}", "--network", n.NAME, "--memory", "1536m", "--cpus", "2",
             "--volume", f"{volume}:/config", "--env", f"UID={options.uid}", "--env", f"GID={options.uid}",
             "--platform", options.platform, n.IMAGE)
    n.docker("start", n.NAME)
    n.wait_ready()
    gates = n.wait_gates()
    n.call("PersonalChannelsFixture/ProductionServiceGate", dict(DisableExperimentalGuard=True))
    return identity["Id"], json.loads(n.docker("inspect", n.NAME))[0]["Id"], gates


def fixture_visible(subject):
    value = n.call(f"Items?UserId={subject['Id']}&Recursive=true&IncludeItemTypes=Video&SearchTerm=PrivateNativeVideo", token=subject["Token"])
    return sum(item["Name"] == f"PrivateNativeVideo_{subject['Owner']}_client" for item in value["Items"])


def follow(subjects):
    n.EVIDENCE["FollowUpHarnessSHA256"] = hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest().upper()
    process = server_identity()
    n.check("EmbyServer runs as configured non-root service account", process == SERVICE, Process=process)
    a, b = subjects["a"], subjects["b"]
    published = n.call("PersonalChannelsFixture/RecoveryPublish", dict(OwnerUserId=b["Id"]))
    n.check("B actual NativePublisher published under service account", int(published["Video"]) > 0)

    def b_bytes(phase):
        for viewer, allowed in ((b, True), (a, False)):
            status_, raw, _ = n.request(f"Videos/{published['Video']}/stream.mp4?Static=true", token=viewer["Token"])
            good = status_ == 200 and hashlib.sha256(raw).hexdigest().upper() == published["MediaSHA256"] if allowed else status_ == 404
            n.check(f"{phase}: B native bytes {'owner' if allowed else 'foreign'}", good, Status=status_)

    b_bytes("Service account")
    modes = tree_modes()
    n.EVIDENCE["PersonalTreeModes"] = modes
    n.check("Personal storage owned by service account", all(r["Uid"] == options.uid for r in modes),
            NonServiceOwned=sum(r["Uid"] != options.uid for r in modes))
    world = [r for r in modes if r["Kind"] == "regular file" and int(r["Mode"], 8) & 0o004]
    n.EVIDENCE["WorldReadablePersonalFiles"] = len(world)
    sensitive = {"encryption.key": f"{PERSONAL}/encryption.key",
                 "profile": f"{PERSONAL}/{a['Id'].replace('-', '')}.json",
                 "journal": f"{PERSONAL}/publication-owners/{a['Id'].replace('-', '').lower()}.json",
                 "native-library-db": "/config/data/library.db",
                 "native-users-db": "/config/data/users.db"}
    _, media, _ = sh(f"find {PERSONAL}/media -type f -name '*.mp4' | head -1")
    if media:
        sensitive["private-media"] = media
    other = {label: readable_by_other(path) for label, path in sensitive.items()}
    n.EVIDENCE["OtherOsUserReadable"] = other
    # Observation, not a pass/fail product claim: records actual exposure.
    n.check("Other OS user readability recorded for key/profile/journal/media/native DB", len(other) >= 5, **other)
    code_, out, _ = sh(f"umask; cd /tmp && tar -cf j-backup.tar -C /config data/youtube-personal && stat -c '%a %u' j-backup.tar", user=SERVICE)
    umask, backup_mode = out.splitlines()[0], out.splitlines()[-1]
    other_backup = sh("cat /tmp/j-backup.tar > /dev/null", user=OTHER)[0] == 0
    sh("rm -f /tmp/j-backup.tar", user=SERVICE)
    n.EVIDENCE["ServiceBackup"] = dict(Umask=umask, ArchiveMode=backup_mode, OtherUserCanReadArchive=other_backup)
    n.check("Service-account backup archive mode recorded and archive removed", code_ == 0 and sh("test ! -e /tmp/j-backup.tar")[0] == 0)
    n.EVIDENCE["ServerProcess"] = process
    if options.matrix_only:
        return

    # J5: real tools in persistent storage, executed as the service account.
    sh(f"mkdir -p {TOOLDIR}/bin")
    for tool in ("yt-dlp", "yt-dlp-previous", "yt-dlp-aarch64", "node", "ffmpeg", "ffprobe"):
        n.docker("cp", str(TOOLS / tool), f"{n.NAME}:{TOOLDIR}/bin/{tool}")
    sh(f"chown -R {SERVICE} {TOOLDIR} && chmod 755 {TOOLDIR}/bin/*")
    direct = sh(f"env -u LD_LIBRARY_PATH -u LD_PRELOAD {TOOLDIR}/bin/yt-dlp --version", user=SERVICE)
    n.EVIDENCE["DirectGlibcToolInOfficialImage"] = dict(ExitCode=direct[0], Error=direct[2][-120:],
        Reason="official image has /lib/ld-linux-x86-64.so.2 but no /lib64 program interpreter path")
    n.check("Official glibc tool binaries do not start directly in the Emby image", direct[0] == 127, ExitCode=direct[0])
    loader = sh(f"env -u LD_LIBRARY_PATH -u LD_PRELOAD /lib/ld-linux-x86-64.so.2 {TOOLDIR}/bin/yt-dlp --version", user=SERVICE)
    n.EVIDENCE["LoaderWithoutLibraryPath"] = dict(ExitCode=loader[0], Error=loader[2][-120:])
    n.check("Explicit loader alone fails after production environment stripping", loader[0] != 0, ExitCode=loader[0])
    # Persistent administrator wrappers: explicit loader and library path,
    # independent of the inherited (stripped) LD_LIBRARY_PATH.
    for tool in ("yt-dlp", "node", "ffmpeg", "ffprobe"):
        sh(f"printf '#!/bin/sh\nLD_LIBRARY_PATH=/lib exec /lib/ld-linux-x86-64.so.2 --library-path /lib {TOOLDIR}/bin/{tool} \"$@\"\n' > {TOOLDIR}/{tool} && chmod 755 {TOOLDIR}/{tool}", user=SERVICE)
    fetched = json.loads((TOOLS / "tools.json").read_text(encoding="utf-8"))
    n.EVIDENCE["Tools"] = fetched
    hashes = {line.split()[1].rsplit("/", 1)[1]: line.split()[0].upper()
              for line in sh(f"sha256sum {TOOLDIR}/bin/*")[1].splitlines()}
    n.check("Tool hashes in container match verified downloads", all(hashes[t] == fetched[t]["SHA256"] for t in
            ("yt-dlp", "yt-dlp-previous", "yt-dlp-aarch64", "node", "ffmpeg", "ffprobe")))
    versions = tool_versions(SERVICE)
    n.EVIDENCE["ToolVersionsServiceAccount"] = versions
    n.check("yt-dlp, Node, FFmpeg and ffprobe run as service account", all(v["ExitCode"] == 0 for v in versions.values())
            and versions["yt-dlp"]["Output"] == fetched["yt-dlp"]["Release"], Versions={k: v["Output"] for k, v in versions.items()})
    code_, out, _ = sh(f"{TOOLDIR}/ffprobe -v error -show_entries format=format_name:stream=codec_type,codec_name -of json "
                       f"/config/verification/PersonalChannels/bin/native-client/public/PublicInventoryVideo.mp4", user=SERVICE)
    probe = json.loads(out) if code_ == 0 else {}
    n.check("ffprobe reads actual container and streams", "mp4" in probe.get("format", {}).get("format_name", "")
            and any(s.get("codec_name") == "h264" for s in probe.get("streams", [])))
    configure(PersonalYouTubeDownloaderPath=f"{TOOLDIR}/yt-dlp", PersonalYouTubeNodePath=f"{TOOLDIR}/node",
              PersonalYouTubeFfmpegPath=f"{TOOLDIR}/ffmpeg")
    n.check("Production status accepts configured tools", status()["MediaToolsAvailable"])

    # Tool update in place and back; production records no version contract.
    sh(f"cp {TOOLDIR}/bin/yt-dlp {TOOLDIR}/bin/yt-dlp-latest && cp {TOOLDIR}/bin/yt-dlp-previous {TOOLDIR}/bin/yt-dlp", user=SERVICE)
    older = sh(f"{TOOLDIR}/yt-dlp --version", user=SERVICE)[1]
    accepted_older = status()["MediaToolsAvailable"]
    sh(f"cp {TOOLDIR}/bin/yt-dlp-latest {TOOLDIR}/bin/yt-dlp", user=SERVICE)
    newer = sh(f"{TOOLDIR}/yt-dlp --version", user=SERVICE)[1]
    n.check("Switching tools changes actual version; status unchanged (no version contract)",
            older == fetched["yt-dlp-previous"]["Release"] and newer == fetched["yt-dlp"]["Release"] and accepted_older,
            Older=older, Newer=newer, StatusAcceptedOlder=accepted_older)
    mismatches = {}
    for label, setup, restore, path in (
        ("aarch64-downloader", "", "", f"{TOOLDIR}/bin/yt-dlp-aarch64"),
        ("non-executable-downloader", f"chmod 644 {TOOLDIR}/yt-dlp", f"chmod 755 {TOOLDIR}/yt-dlp", f"{TOOLDIR}/yt-dlp"),
        ("missing-ffprobe", f"mv {TOOLDIR}/ffprobe {TOOLDIR}/ffprobe.off", f"mv {TOOLDIR}/ffprobe.off {TOOLDIR}/ffprobe", f"{TOOLDIR}/yt-dlp"),
    ):
        if setup:
            sh(setup, user=SERVICE)
        configure(PersonalYouTubeDownloaderPath=path)
        run = sh(f"{path} --version", user=SERVICE)
        ffprobe = sh(f"test -x {TOOLDIR}/ffprobe")[0] == 0
        mismatches[label] = dict(StatusMediaToolsAvailable=status()["MediaToolsAvailable"], DownloaderExitCode=run[0],
                                 DownloaderError=run[2][-120:], FfprobePresent=ffprobe)
        if restore:
            sh(restore, user=SERVICE)
    configure(PersonalYouTubeDownloaderPath=f"{TOOLDIR}/yt-dlp")
    n.EVIDENCE["ToolMismatches"] = mismatches
    n.check("Mismatch matrix recorded: unusable tools still pass existence-only status",
            all(m["StatusMediaToolsAvailable"] for m in mismatches.values())
            and mismatches["aarch64-downloader"]["DownloaderExitCode"] != 0
            and mismatches["non-executable-downloader"]["DownloaderExitCode"] != 0
            and not mismatches["missing-ffprobe"]["FfprobePresent"], Mismatches=mismatches)

    # J5: recreate with actual Emby state on the persistent volume.
    before = dict(Server=n.call("System/Info")["Id"], Folders=sorted(f["Name"] for f in n.call("Library/VirtualFolders/Query")["Items"]),
                  Users=sorted(u["Name"] for u in n.call("Users")),
                  Profiles={k: n.call("YouTubePlugin/MyProfile", token=s["Token"])["GenerationId"] for k, s in subjects.items()},
                  Plugin=sh("sha256sum /config/plugins/Emby.YouTubePlugin.dll")[1].split()[0])
    sh("echo ephemeral > /tmp/j-ephemeral")
    volume = next(m["Name"] for m in json.loads(n.docker("inspect", n.NAME))[0]["Mounts"] if m["Destination"] == "/config")
    n.EVIDENCE["PersistentVolume"] = "anonymous fixture volume reused by name"
    fixture_before = {k: fixture_visible(s) for k, s in subjects.items()}
    n.EVIDENCE["RecreatedVolume"] = volume  # cleanup even if a later check fails
    first, second, gates = recreate(volume)
    n.check("Container recreated with new ID on same persistent volume", first != second and gates["Installed"] and gates["SourceBarrierInstalled"])
    after = dict(Server=n.call("System/Info")["Id"], Folders=sorted(f["Name"] for f in n.call("Library/VirtualFolders/Query")["Items"]),
                 Users=sorted(u["Name"] for u in n.call("Users")),
                 Profiles={k: n.call("YouTubePlugin/MyProfile", token=s["Token"])["GenerationId"] for k, s in subjects.items()},
                 Plugin=sh("sha256sum /config/plugins/Emby.YouTubePlugin.dll")[1].split()[0])
    n.check("Server identity, users, native libraries, profiles and plugin survive recreate", before == after)
    n.check("Ephemeral container file gone after recreate", sh("test ! -e /tmp/j-ephemeral")[0] == 0)
    n.check("Recreated server still runs as service account", server_identity() == SERVICE)
    b_bytes("After recreate")
    proof = n.call("PersonalChannelsFixture/RecoveryPublish", dict(OwnerUserId=b["Id"], ProofOnly=True))
    n.check("Encrypted B key decrypts identically after recreate", proof["HasKey"] and proof["KeySHA256"] == published["KeySHA256"])
    # B's fixture root is hidden after its NativePublisher activation (also
    # seen in J3); compare exact per-owner visibility instead of the matrix.
    fixture_after = {k: fixture_visible(s) for k, s in subjects.items()}
    n.check("Fixture-root visibility per owner unchanged by recreate", fixture_after == fixture_before
            and fixture_before["a"] == 1, Before=fixture_before, After=fixture_after)
    for actor, other in (("a", "b"), ("b", "a")):
        status_, raw, _ = n.request(f"Items?UserId={subjects[other]['Id']}&Recursive=true&IncludeItemTypes=Video&SearchTerm=PrivateNativeVideo",
                                    token=subjects[actor]["Token"])
        n.check(f"After recreate: {actor} forged {other} UserId reveals no foreign private item",
                status_ in (200, 403, 404) and f"PrivateNativeVideo_{other}_client".encode() not in raw, Status=status_)
    versions = tool_versions(SERVICE)
    n.check("Persistent tools run unchanged after recreate", all(v["ExitCode"] == 0 for v in versions.values())
            and status()["MediaToolsAvailable"], Versions={k: v["Output"] for k, v in versions.items()})


if __name__ == "__main__":
    n.FOLLOW_UP = follow
    try:
        n.main()
    finally:
        volume = n.EVIDENCE.get("RecreatedVolume")
        if volume and volume in n.docker("volume", "ls", "--format", "{{.Name}}").splitlines():
            n.docker("volume", "rm", volume)
        if volume:
            gone = volume not in n.docker("volume", "ls", "--format", "{{.Name}}").splitlines()
            # The fixture's only volume is the reused one; re-read after removal.
            n.EVIDENCE["Cleanup"].update(RecreatedVolumeGone=gone, VolumesGone=gone)
            n.EVIDENCE["Completed"] = n.EVIDENCE["Completed"] and all(n.EVIDENCE["Cleanup"].values())
            n.OUTPUT.write_text(json.dumps(n.EVIDENCE, indent=2), encoding="utf-8")
