"""Recheck Sync, image cache and live references after deletion of the Emby account."""
import base64
import importlib.util
import json
import socket
import sys
import uuid
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import Request, urlopen

here = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("h", here.parent / "H/Run-H.py")
h = importlib.util.module_from_spec(spec)
spec.loader.exec_module(h)
s = h.server
s.HERE = here
s.JOBS = False
s.NAME = "emby-j-retire-" + uuid.uuid4().hex[:12]
s.VOLUME = s.NAME + "-private"
with socket.socket() as listener:
    listener.bind(("127.0.0.1", 0))
    s.PORT = listener.getsockname()[1]
h.BASE = f"http://127.0.0.1:{s.PORT}/emby/"
check = s.check


def exercise(fixture, users, call, request, read, restart, backup):
    state = json.loads((fixture / "client-state.json").read_text())
    uid = users["a"]["Id"]
    policy = call("Users/" + uid)["Policy"]
    call("Users/" + uid + "/Policy", body=dict(policy, EnableContentDownloading=True, EnableAllFolders=True))
    ids = {}
    for owner in ("a", "b"):
        folder = next(lib["Folder"] for lib in state["Libraries"] if lib["Owner"] == owner)
        call("YouTubePlugin/MyProfile", owner, dict(ExpectedRevision=0, Channels=["UC" + owner * 22]))
        source = folder + "/PrivateNativeVideo_" + owner + "_client.mp4"
        item = call("FollowUpB/Publish", body=dict(OwnerUserId=users[owner]["Id"], Source=source,
                    VideoId="JRetire" + owner + "001"))
        ids[owner] = item["VideoId"]
        users[owner]["bytes"] = read(item["VideoPath"])
        check(owner + " native original", item["ContentProofRecorded"] and len(users[owner]["bytes"]) > 1024)
    video = ids["a"]
    normal = "Videos/" + video + "/stream.mp4?Static=true"
    check("A owner", request(normal, "a") == (200, users["a"]["bytes"]))
    check("B denied", request(normal, "b")[0] in (401, 403, 404))
    image = "Items/" + video + "/Images/Primary"
    png = s.run("ffmpeg", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i",
                "color=c=red:s=160x90", "-frames:v", "1", "-f", "image2pipe", "-vcodec", "png", "-")
    admin = json.loads((fixture / "test-auth.json").read_text(encoding="utf-8-sig"))["Token"]
    upload = Request(h.BASE + image, data=base64.b64encode(png),
                     headers={"X-Emby-Token": admin, "Content-Type": "image/png",
                              "Authorization": 'MediaBrowser Client="J",Device="Isolated",DeviceId="j-image",Version="1"'})
    with urlopen(upload, timeout=30) as response:
        check("Native image", response.status in (200, 204))
    cache = image + "?MaxWidth=80&MaxHeight=45&Format=png"
    status, content = request(cache, "a")
    check("Owner gets derived PNG", status == 200 and content.startswith(b"\x89PNG"))
    check("Foreign derived PNG denied", request(cache, "b")[0] in (401, 403, 404))
    private = str(fixture / "data/data/youtube-personal") if s.WINDOWS else s.PRIVATE
    def paths():
        rows = json.loads(read(private + "/asset-attestations.json"))["Entries"]
        return [row["Path"] for row in rows if uuid.UUID(row["Owner"]) == uuid.UUID(uid)]
    files = paths()
    check("Physical derived cache", bool(files) and all(read(path) for path in files))
    cmd, sync = h.download(fixture, users, call, request, video)
    check("File provider", call("FollowUpB/LiveFixture", body=dict(Action="Attach"))["Attached"])
    check("Live provider controls", call("FollowUpB/LiveGate", body={})["Installed"])
    profile = dict(Name="J retirement", DirectPlayProfiles=[dict(Container="mp4", Type="Video",
                   VideoCodec="h264", AudioCodec="aac")], TranscodingProfiles=[dict(Container="mp4", Type="Video",
                   VideoCodec="mpeg4", AudioCodec="aac", Context="Streaming", Protocol="http")])
    options = dict(UserId=uid, DeviceProfile=profile, EnableDirectPlay=True, EnableDirectStream=True, EnableTranscoding=True)
    # Use the same native token-only transport as B for the file provider.
    def live_call(route, data):
        req = Request(h.BASE + route, data=json.dumps(data).encode(), headers={
            "X-Emby-Token": users["a"]["Token"], "Content-Type": "application/json"})
        with urlopen(req, timeout=30) as response:
            return json.load(response)
    info = live_call("Items/" + video + "/PlaybackInfo", dict(options, AutoOpenLiveStream=False))
    source = next(m for m in info["MediaSources"] if m.get("OpenToken", "").startswith("pyt-open-v1-"))
    session = uuid.UUID(info["PlaySessionId"]).hex
    opened = live_call("LiveStreams/Open", dict(options, ItemId=int(video), PlaySessionId=session,
                  OpenToken=source["OpenToken"]))["MediaSource"]
    live = "Videos/" + video + "/stream.mp4?" + urlencode(dict(Static="true", MediaSourceId=opened["Id"],
                LiveStreamId=opened["LiveStreamId"], PlaySessionId=session))
    def stream(viewer):
        headers = {"X-Emby-Token": users[viewer]["Token"]} if viewer else {}
        try:
            response = urlopen(Request(h.BASE + live, headers=headers), timeout=30)
        except HTTPError as error:
            response = error
        with response:
            return response.status, response.read()

    check("Live owner bytes", stream("a") == (200, users["a"]["bytes"]))
    check("Live foreign denied", stream("b")[0] in (401, 403, 404))
    check("Account deleted", request("Users/" + uid, method="DELETE")[0] in (200, 204))
    def purged():
        if paths():
            return False
        if s.WINDOWS:
            return all(not Path(path).exists() for path in files)
        return all(s.run("docker", "exec", s.NAME, "sh", "-c",
                   'if test -e "$1"; then echo present; fi', "check", path) == b"" for path in files)
    h.wait(purged, "Derived cache removed", 45)
    check("Cache file and attestation removed", purged())
    for phase in ("Deleted", "Restarted"):
        if phase == "Restarted":
            restart()
        for label, route in [("Sync", "Sync/JobItems/" + sync + "/File"), ("live", live),
                             ("image", cache), ("video", normal)]:
            for viewer in ("a", "b", None):
                response = stream(viewer) if label == "live" else request(route, viewer)
                check(phase + " " + label + " " + str(viewer), response[0] in (401, 403, 404))
        check(phase + " B playback", request("Videos/" + ids["b"] + "/stream.mp4?Static=true", "b")
              == (200, users["b"]["bytes"]))
    check("Already downloaded client copy remains", json.loads(s.run(*cmd, "--offline"))["Verified"])


if __name__ == "__main__":
    if sys.argv[1:] not in (["--windows"], ["--linuxserver-4103"]):
        raise SystemExit("Use --windows or --linuxserver-4103")
    s.main(exercise=exercise, local_fixture_storage=not s.WINDOWS)
