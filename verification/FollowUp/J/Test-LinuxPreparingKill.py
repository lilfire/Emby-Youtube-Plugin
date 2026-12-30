"""J3: SIGKILL actual Linux Emby while the real NativePublisher is Preparing.

Reuses the isolated native fixture (own container, internal network, port).
Synthetic profiles/keys and local synthetic media; no Google, no production.
After restart the production worker (Personal YouTube enabled, media tools deliberately
absent) must run RepairInterrupted + CleanupAsync on the interrupted root.
"""
import concurrent.futures
import hashlib
import uuid
import importlib.util
import json
import pathlib
import time

HERE = pathlib.Path(__file__).resolve().parent
ORIGIN = HERE.parent / "PrivateInventory/LinuxBarrier/Test-NativeServer.py"
spec = importlib.util.spec_from_file_location("native", ORIGIN)
n = importlib.util.module_from_spec(spec)
setup = ORIGIN.read_text(encoding="utf-8-sig").replace('Channels=["UC" + owner * 22]', 'Channels=["UC" + owner * 22], ApiKey="isolated-not-a-google-key"')
exec(compile(setup, str(ORIGIN), "exec"), n.__dict__)
n.NAME = "emby-youtube-j-preparing-kill"
n.RELAY = n.NAME + "-http"
n.PORT = 18131
n.BASE = f"http://127.0.0.1:{n.PORT}/emby/"
n.BIN = HERE / "bin/preparing-kill"
n.OUTPUT = HERE / "LINUX-PREPARING-KILL-EVIDENCE.json"
n.EVIDENCE["Scope"] = ("Actual Linux Emby 4.10.1.0, production NativePublisher/PublicationJournal/JobRuntime. "
    "Test-only pause after CreatePreparingLibrary with staged synthetic media; Docker SIGKILL. "
    "No Google, no real downloader (tools absent by design), no power-loss simulation.")
PLUGIN = "b2c3d4e5f6a74b5c9d0e1f2a3b4c5d6e"
ROOT = "/config/data/youtube-personal/"


def exists(path):
    return n.docker("exec", n.NAME, "/bin/sh", "-c", f"test -e '{path}' && echo yes || echo no") == "yes"


def journal(owner):
    return json.loads(n.docker("exec", n.NAME, "cat", ROOT + "publication-owners/" + uuid.UUID(owner["Id"]).hex + ".json"))["Journal"]


def folders():
    return {f["Name"]: f for f in n.call("Library/VirtualFolders/Query")["Items"]}


def visible_fixture(subject):
    """Own fixture-bound native video count (separate root from the published one)."""
    value = n.call(f"Items?UserId={subject['Id']}&Recursive=true&IncludeItemTypes=Video&SearchTerm=PrivateNativeVideo&EnableTotalRecordCount=true",
                   token=subject["Token"])
    return sum(item["Name"] == f"PrivateNativeVideo_{subject['Owner']}_client" for item in value["Items"])


def follow(subjects):
    n.EVIDENCE["FollowUpHarnessSHA256"] = hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest().upper()
    a, b = subjects["a"], subjects["b"]
    published = n.call("PersonalChannelsFixture/RecoveryPublish", dict(OwnerUserId=b["Id"]))
    n.check("B actual NativePublisher published and activated", published["HasKey"] and int(published["Video"]) > 0)

    def b_controls(phase):
        for viewer, allowed in ((b, True), (a, False)):
            status, raw, headers = n.request(f"Videos/{published['Video']}/stream.mp4?Static=true", token=viewer["Token"])
            entity = any(h.lower() in ("etag", "last-modified", "content-range", "content-disposition") for h in headers)
            good = (status == 200 and hashlib.sha256(raw).hexdigest().upper() == published["MediaSHA256"]) if allowed \
                else (status == 404 and b"restore00" not in raw and not entity)
            n.check(f"{phase}: B native bytes {'owner' if allowed else 'foreign'}", good, Status=status)

    b_controls("Before interruption")
    fixture_visible = visible_fixture(b)
    n.EVIDENCE["BFixtureVideoVisibleAfterPublish"] = fixture_visible
    # Enable the production worker for the next start; tools deliberately absent.
    url = f"Plugins/{PLUGIN}/Configuration"
    configuration = n.call(url)
    configuration.update(PersonalYouTubeEnabled=True,
                         PersonalYouTubeDownloaderPath="/config/personal-tools/absent-yt-dlp",
                         PersonalYouTubeNodePath="/config/personal-tools/absent-node",
                         PersonalYouTubeFfmpegPath="/config/personal-tools/absent-ffmpeg")
    n.call(url, configuration)
    n.check("Preview setting persisted for next start", n.call(url)["PersonalYouTubeEnabled"])
    profile_before = n.call("YouTubePlugin/MyProfile", token=a["Token"])
    with concurrent.futures.ThreadPoolExecutor() as pool:
        pending = pool.submit(n.request, "PersonalChannelsFixture/RecoveryPublish", dict(OwnerUserId=a["Id"], PauseBeforePublish=True), n.ADMIN)
        deadline = time.monotonic() + 30
        while not (pause := n.call("PersonalChannelsFixture/RecoveryPublishPause"))["Paused"]:
            if pending.done():
                raise RuntimeError(f"Publisher returned before pause: HTTP {pending.result()[0]}")
            if time.monotonic() > deadline:
                n.docker("kill", "--signal", "KILL", n.NAME)
                raise TimeoutError("Preparing pause not reached")
            time.sleep(.05)
        entry = next(e for e in journal(a)["Entries"] if e["GenerationId"].replace("-", "") == pause["Generation"])
        n.check("Journal entry is Preparing with reserved root at kill point", entry["State"] == "Preparing"
                and entry.get("Root") is None and entry["ReservedRootId"].replace("-", "") == pause["RootGuid"])
        n.check("Native Preparing root, media directory and staged file exist", "RecoveryNative_a" in folders()
                and exists(pause["MediaPath"]) and exists(pause["StagedFile"]))
        for viewer, label in ((a, "owner"), (b, "foreign")):
            status, raw, _ = n.request(f"Users/{viewer['Id']}/Items/{pause['Root']}", token=viewer["Token"])
            n.check(f"Preparing root denied to {label} before kill", status == 404 and b"RecoveryNative" not in raw, Status=status)
        n.docker("kill", "--signal", "KILL", n.NAME)
        state = json.loads(n.docker("inspect", n.NAME))[0]["State"]
        n.check("Emby exited from SIGKILL during Preparing", not state["Running"] and state["ExitCode"] == 137 and not state["OOMKilled"],
                ExitCode=state["ExitCode"])
        status, _, _ = pending.result(timeout=15)
        n.check("Interrupted publication request did not succeed", status == 502, Status=status)
    n.EVIDENCE["KillPoint"] = dict(State="Preparing", ReservedRoot=True, StagedMedia=True, CopiedMedia=False)

    n.docker("start", n.NAME)
    n.wait_ready()
    gates = n.wait_gates()
    n.check("Gates and barrier installed after kill", gates["Installed"] and gates["SourceBarrierInstalled"])
    n.call("PersonalChannelsFixture/ProductionServiceGate", dict(DisableExperimentalGuard=True))
    status = n.call("YouTubePlugin/PersonalServerStatus")
    n.check("Production worker started after kill", status["PersonalYouTubeEnabled"] and status["WorkerRunning"] and not status["MediaToolsAvailable"])
    deadline = time.monotonic() + 90
    while True:
        job = n.call("YouTubePlugin/MyJob", token=a["Token"])
        gone = "RecoveryNative_a" not in folders() and not exists(pause["MediaPath"]) and not exists(pause["StagedFile"])
        if gone and job["State"] == "Failed":
            break
        if time.monotonic() > deadline:
            n.EVIDENCE["RecoveryTimeout"] = dict(Job=job, RootPresent="RecoveryNative_a" in folders(),
                                                 MediaPresent=exists(pause["MediaPath"]), StagedPresent=exists(pause["StagedFile"]))
            raise TimeoutError("Interrupted Preparing root not cleaned")
        time.sleep(.5)
    n.check("Worker removed interrupted native root, media directory and staging", gone)
    n.check("A job fails closed on absent tools after cleanup", job["State"] == "Failed" and job.get("ErrorCode") == "MediaToolsUnavailable",
            State=job["State"], ErrorCode=job.get("ErrorCode"))
    profile_after = n.call("YouTubePlugin/MyProfile", token=a["Token"])
    n.check("RepairInterrupted retired the interrupted generation", profile_after["GenerationId"] != profile_before["GenerationId"]
            and profile_after["State"] == "Draft" and profile_after["HasApiKey"])
    entries = journal(a)["Entries"]
    old = [e for e in entries if e["GenerationId"].replace("-", "") == pause["Generation"]]
    n.EVIDENCE["InterruptedJournalEntry"] = old[0]["State"] if old else "Absent"
    for viewer, label in ((a, "owner"), (b, "foreign")):
        status, raw, _ = n.request(f"Users/{viewer['Id']}/Items/{pause['Root']}", token=viewer["Token"])
        n.check(f"Removed root reference denied to {label}", status == 404 and b"RecoveryNative" not in raw, Status=status)
        status, raw, _ = n.request(f"Items?UserId={viewer['Id']}&Recursive=true&SearchTerm=restore00a&Limit=12", token=viewer["Token"])
        n.check(f"No interrupted A media listed for {label}", status in (200, 404) and b"restore00a" not in raw, Status=status)
    n.check("B job Ready and untouched", n.call("YouTubePlugin/MyJob", token=b["Token"])["State"] == "Ready")
    b_controls("After kill recovery")
    # A's fixture binding belonged to the retired generation: now revoked.
    # B's fixture visibility must be unchanged by A's interruption.
    n.check("B fixture-root visibility unchanged by A interruption", visible_fixture(b) == fixture_visible,
            Before=fixture_visible)
    if fixture_visible:
        n.matrix(subjects, "After kill recovery", a_active=False)
    n.docker("restart", "--time", "15", n.NAME)
    n.wait_ready()
    n.wait_gates()
    n.call("PersonalChannelsFixture/ProductionServiceGate", dict(DisableExperimentalGuard=True))
    n.check("Interrupted root stays absent after second restart", "RecoveryNative_a" not in folders() and not exists(pause["MediaPath"]))
    b_controls("After second restart")
    leftovers = n.docker("exec", n.NAME, "/bin/sh", "-c", f"find {ROOT}buffer -type f 2>/dev/null | wc -l")
    n.check("No staging files remain", leftovers == "0", Files=int(leftovers))


if __name__ == "__main__":
    n.FOLLOW_UP = follow
    n.main()
