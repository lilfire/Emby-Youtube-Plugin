"""J native dispatcher, crash boundaries and protected Linux volume upgrade."""
import argparse
import importlib.util
import json
import socket
import time
import uuid
from pathlib import Path

here = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("server", here.parent / "E/Native-Journal.py")
s = importlib.util.module_from_spec(spec)
spec.loader.exec_module(s)
s.HERE = here
s.JOBS = s.HOOKS = True
s.NAME = "emby-j-" + uuid.uuid4().hex[:12]
s.VOLUME = s.NAME + "-private"
with socket.socket() as listener:
    listener.bind(("127.0.0.1", 0))
    s.PORT = listener.getsockname()[1]
check, run = s.check, s.run
prepare = s.prepare
control = "FollowUpJ/Platform"
runtime = "FollowUpD/RefreshRuntime"
diagnostic = "YouTubePlugin/PersonalServerStatus"


def stage(work, fixture, configure):
    scripts = prepare(work, fixture, configure)
    (fixture / ("data/data" if s.WINDOWS else "data") / "followup-j.fixture").write_bytes(b"isolated-j")
    return scripts


def upgrade():
    # E has stopped this exact disposable container. Retain only its test
    # volumes. Never resolve a production name or mount a live data folder.
    inspect = json.loads(run("docker", "inspect", s.NAME))[0]
    mounts = {m["Destination"]: m for m in inspect["Mounts"]}
    assert not inspect["State"]["Running"] and inspect["Config"]["Image"] == s.IMAGE
    args = []
    for target, name in [("/config", s.NAME + "-config"), (s.PRIVATE, s.VOLUME), ("/history", s.NAME + "-history")]:
        assert mounts[target]["Name"] == name and mounts[target]["Type"] == "volume"
        args += ["--mount", f"type=volume,source={name},target={target}"]
    run("docker", "rm", s.NAME)
    s.LINUXSERVER = True
    run("docker", "create", "--name", s.NAME, "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
        "--user", "1001:1001", "--cpus", "2", "--memory", "2048m", "-e", "HOME=/tmp",
        "-e", "EMBY_YOUTUBE_HISTORY_ROOT=/history", "--workdir", "/app/emby",
        "-e", "LD_LIBRARY_PATH=/app/emby/lib:/app/emby/extra/lib", "-p", f"127.0.0.1:{s.PORT}:18180",
        *args, "--entrypoint", "/app/emby/system/EmbyServer", s.LINUXSERVER_4103,
        "-programdata", "/config", "-ffdetect", "/app/emby/bin/ffdetect", "-ffmpeg", "/app/emby/bin/ffmpeg",
        "-ffprobe", "/app/emby/bin/ffprobe", "-noautorunwebapp", "-nosplash", "-service")


def exercise(fixture, users, call, request, read, restart, backup):
    def platform(action):
        return call(control, body=dict(Action=action))

    def controls(label, video, original):
        path = "Videos/" + video + "/stream.mp4?Static=true"
        check(label + " owner", request(path, "a") == (200, original))
        for key in ("b", None):
            status, body = request(path, key)
            check(label + (" foreign" if key else " anonymous"), status in (401, 403, 404) and original[:128] not in body)
        public = json.loads((fixture / "client-state.json").read_text())["Libraries"][0]
        status, data = request("Videos/" + public["VideoId"] + "/stream.mp4?Static=true", "b")
        check(label + " public", status == 200 and len(data) > 1024)
        proof = platform("Contract")
        check(label + " canonical IL and isolated one-byte change", proof["Valid"] and proof["DriftRejected"])

    def tool_checks():
        path = "/config/personal-tools/"
        def shell(script):
            run("docker", "exec", s.NAME, "sh", "-ec", "cd " + path + "; " + script)
        initial = platform("Probe")
        check("Four executable tools", initial["Available"])
        shell("chmod 600 node")
        check("Non-executable wrapper", not platform("Probe")["Available"])
        shell("chmod 755 node; mv ffprobe offline")
        check("Missing ffprobe", not platform("Probe")["Available"])
        shell("mv offline ffprobe; mv yt-dlp original; cp /d-tools/yt-dlp-aarch64 yt-dlp; chmod 755 yt-dlp")
        check("Foreign architecture or loader rejected", not platform("Probe")["Available"])
        shell("sed s@/d-tools/yt-dlp@/d-tools/yt-dlp-previous@ original > yt-dlp; chmod 755 yt-dlp")
        other = platform("Probe")
        check("Version change detected", other["Available"] and other["Fingerprint"] != initial["Fingerprint"])
        shell("mv original yt-dlp")
        check("Restored tool set", platform("Probe") == initial)

    def jobs(private, start_worker, save, ready, media, entries):
        if args.upgrade:
            tool_checks()
        start_worker()
        save("a", "a")
        video = ready("a")
        status, original = media(video, "a")
        check("Private source", status == 200 and len(original) > 131072)
        controls("Baseline", video, original)
        if args.upgrade:
            def protection():
                db = "/config/data/library.db"
                check("Server UID can read native DB", run("docker", "exec", s.NAME, "id", "-u").strip() == b"1001"
                      and run("docker", "exec", s.NAME, "test", "-s", db) == b"")
                run("docker", "exec", "--user", "2000:2000", s.NAME, "sh", "-ec",
                    "test ! -x /config && test ! -r /config/data/library.db && test ! -x /history && "
                    "test ! -r /config/data/youtube-personal/encryption.key && test ! -x /config/data/youtube-personal/media")
                check("Foreign UID denied DB, history, key and media", True)
            protection()
            check("Starting 4.10.1.0", call("System/Info/Public")["Version"] == "4.10.1.0")
            call(runtime, body=dict(Action="Stop"))
            restart(offline=upgrade)
            check("Upgraded to 4.10.3.0", call("System/Info/Public")["Version"] == "4.10.3.0")
            check("Dispatcher after upgrade", call(diagnostic)["DispatchVerified"])
            controls("After upgrade", video, original)
            protection()
            return
        if args.crash:
            save("b", "b")
            b = ready("b")
            for phase, channel in (("Copy", "c"), ("Indexed", "d")):
                if phase == "Copy":
                    platform("Copy")
                else:
                    call("FollowUpE/JobTiming", body=dict(Phase=phase, OwnerUserId=users["a"]["Id"]))
                save("a", channel)
                deadline = time.monotonic() + 90
                while time.monotonic() < deadline:
                    if (call(control)["CopyReached"] if phase == "Copy" else call("FollowUpE/JobTiming")["Reached"]):
                        break
                    time.sleep(.15)
                else:
                    raise TimeoutError(phase)
                row = entries()[-1]
                check(phase + " before activation", row["State"] == "Preparing")
                if phase == "Copy":
                    path = private + "/media/" + "/".join(uuid.UUID(row[k]).hex for k in
                            ("OwnerUserId", "CollectionId", "GenerationId")) + "/D5Fixture01.mp4"
                    size = len(read(path))
                    check("Partial native copy", 0 < size < len(original))
                restart(kill=True)
                start_worker()
                video = ready("a")
                check(phase + " replacement generation", uuid.UUID(call("YouTubePlugin/MyProfile", "a")["GenerationId"])
                      != uuid.UUID(row["GenerationId"]))
                check(phase + " B keeps original", ready("b") == b and media(b, "b") == (200, original))
                controls("After " + phase, video, original)
            return
        call(runtime, body=dict(Action="Stop"))
        for mode in ("observer", "references"):
            if mode == "observer":
                check("Extra passive prefix installed", platform("Observe")["Installed"])
            else:
                check("Reference guard loss detected", call("FollowUpE/PublicationControl",
                      body=dict(Control="references", BeforeWorker=True))["Detected"])
            check(mode + " unhealthy", not call(diagnostic)["DispatchVerified"])
            for owner in ("a", "b", None):
                status, body = media(video, owner)
                check(mode + " quarantine " + str(owner), status in (401, 403, 404) and original[:128] not in body)
            restart()
            check(mode + " clean restart", call(diagnostic)["DispatchVerified"])
            controls("Recovered " + mode, video, original)

    s.exercise_jobs(fixture, users, call, request, read, restart, jobs)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--windows", action="store_true")
    parser.add_argument("--linuxserver-4103", action="store_true")
    parser.add_argument("--crash", action="store_true")
    parser.add_argument("--upgrade", action="store_true")
    args = parser.parse_args()
    if args.upgrade and (args.windows or args.linuxserver_4103 or args.crash):
        parser.error("The upgrade starts on Linux 4.10.1.0")
    s.prepare = stage
    s.main(exercise=exercise, private_config=not args.windows)
