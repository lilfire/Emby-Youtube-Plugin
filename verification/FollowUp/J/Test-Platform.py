"""Native dispatcher and crash recovery in an isolated server."""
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


def exercise(fixture, users, call, request, read, restart, backup):
    def platform(action):
        return call(control, body=dict(Action=action))

    def controls(label, video, original):
        if not args.windows:
            run("docker", "exec", "--user", "1001:1001", s.NAME, "test", "-s", "/config/data/library.db")
            run("docker", "exec", "--user", "2000:2000", s.NAME, "sh", "-ec",
                "test ! -x /config && test ! -r /config/data/library.db && test ! -x /history && "
                "test ! -r /config/data/youtube-personal/encryption.key && test ! -x /config/data/youtube-personal/media")
            check(label + " service account can access DB and foreign UID is denied private data", True)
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

    def jobs(private, start_worker, save, ready, media, entries):
        start_worker()
        save("a", "a")
        video = ready("a")
        status, original = media(video, "a")
        check("Private source", status == 200 and len(original) > 131072)
        controls("Baseline", video, original)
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
    args = parser.parse_args()
    s.prepare = stage
    s.main(exercise=exercise, private_config=not args.windows)
