"""J6: native install -> personal state -> deletion inventory -> rollback chain.

Actual Linux Emby 4.10.1.0, isolated (own container/network/port). Candidate
plugin with two synthetic owners and real NativePublisher collections; B's Emby
account is deleted while its collection exists. Rollback target is 2.0.9.3
(f96f2ee, before personal access controls). Synthetic data only; no Google.
"""
import hashlib
import importlib.util
import json
import pathlib
import time

HERE = pathlib.Path(__file__).resolve().parent
ORIGIN = HERE.parent / "PrivateInventory/LinuxBarrier/Test-NativeServer.py"
OLD = HERE / "bin/old-plugin/Emby.YouTubePlugin.dll"
spec = importlib.util.spec_from_file_location("native", ORIGIN)
n = importlib.util.module_from_spec(spec)
setup = ORIGIN.read_text(encoding="utf-8-sig").replace('Channels=["UC" + owner * 22]', 'Channels=["UC" + owner * 22], ApiKey="isolated-not-a-google-key"')
exec(compile(setup, str(ORIGIN), "exec"), n.__dict__)
n.NAME = "emby-youtube-j-rollback"
n.RELAY = n.NAME + "-http"
n.PORT = 18134
n.BASE = f"http://127.0.0.1:{n.PORT}/emby/"
n.BIN = HERE / "bin/rollback"
n.OUTPUT = HERE / "LINUX-ROLLBACK-EVIDENCE.json"
n.EVIDENCE["Scope"] = ("Actual Linux Emby 4.10.1.0; candidate plugin with production NativePublisher/JobRuntime/Lifecycle; "
    "deleted Emby account with live collection; rollback to 2.0.9.3 without personal access controls. Synthetic data only.")
PLUGIN = "b2c3d4e5f6a74b5c9d0e1f2a3b4c5d6e"
PERSONAL = "/config/data/youtube-personal"
CANDIDATE = None


def sh(script):
    return n.docker("exec", n.NAME, "/bin/sh", "-c", script)


def personal_roots():
    return [f for f in n.call("Library/VirtualFolders/Query")["Items"]
            if any(loc.startswith(PERSONAL + "/media/") for loc in f.get("Locations", []))]


def inventory(label):
    roots = personal_roots()
    media = [line for line in sh(f"find {PERSONAL}/media -type f 2>/dev/null || true").splitlines() if line]
    staging = [line for line in sh(f"find {PERSONAL}/buffer -type f 2>/dev/null || true").splitlines() if line]
    items = n.call("Items?Recursive=true&IncludeItemTypes=Video&Fields=Path&EnableTotalRecordCount=true")["Items"]
    native_personal = [i for i in items if (i.get("Path") or "").startswith(PERSONAL)]
    row = dict(PersonalRoots=sorted(r["Name"] for r in roots), MediaFiles=len(media), StagingFiles=len(staging),
               NativePersonalVideos=len(native_personal))
    n.EVIDENCE.setdefault("Inventories", {})[label] = row
    return row


def swap_plugin(path, fixture):
    n.docker("stop", "--time", "15", n.NAME)
    n.docker("cp", str(path), f"{n.NAME}:/config/plugins/Emby.YouTubePlugin.dll")
    if fixture:
        n.docker("cp", str(n.REPO / "verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll"),
                 f"{n.NAME}:/config/plugins/PersonalChannelsFixture.dll")
    else:
        # Remove the fixture while the server is stopped, through the same volume.
        n.docker("run", "--rm", "--network", "none", "--volumes-from", n.NAME, "alpine:3.20",
                 "rm", "-f", "/config/plugins/PersonalChannelsFixture.dll")
    n.docker("start", n.NAME)
    n.wait_ready()
    actual = sh("sha256sum /config/plugins/Emby.YouTubePlugin.dll").split()[0].upper()
    expected = hashlib.sha256(path.read_bytes()).hexdigest().upper()
    n.check(f"Installed plugin hash readback {expected[:8]}", actual == expected)
    if fixture:
        gates = n.wait_gates()
        n.check("Candidate gates and barrier installed", gates["Installed"] and gates["SourceBarrierInstalled"])
        n.call("PersonalChannelsFixture/ProductionServiceGate", dict(DisableExperimentalGuard=True))
    else:
        time.sleep(5)  # plugin entry points; no gate exists to wait for in 2.0.9.3
        names = {p["Name"]: p["Version"] for p in n.call("Plugins")}
        n.check("Rollback target 2.0.9.3 loaded without fixture", any(v.startswith("2.0.9.3") for v in names.values())
                and not any("Fixture" in k for k in names), Plugins=names)


def stream(video, token):
    status, raw, _ = n.request(f"Videos/{video}/stream.mp4?Static=true", token=token)
    return status, hashlib.sha256(raw).hexdigest().upper()


def follow(subjects):
    n.EVIDENCE["FollowUpHarnessSHA256"] = hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest().upper()
    n.EVIDENCE["OldPluginSHA256"] = hashlib.sha256(OLD.read_bytes()).hexdigest().upper()
    a, b = subjects["a"], subjects["b"]
    pub = {k: n.call("PersonalChannelsFixture/RecoveryPublish", dict(OwnerUserId=s["Id"])) for k, s in subjects.items()}
    for owner, other in (("a", "b"), ("b", "a")):
        own = stream(pub[owner]["Video"], subjects[owner]["Token"])
        foreign = stream(pub[owner]["Video"], subjects[other]["Token"])
        n.check(f"{owner} published: owner bytes, foreign denied", own == (200, pub[owner]["MediaSHA256"]) and foreign[0] == 404)
    public = n.call("Items?Recursive=true&IncludeItemTypes=Video&SearchTerm=PublicInventoryVideo", token=a["Token"])["Items"][0]["Id"]
    n.check("Two personal native roots before deletion", len(inventory("Published")["PersonalRoots"]) == 2)
    url = f"Plugins/{PLUGIN}/Configuration"
    configuration = n.call(url)
    configuration.update(PersonalYouTubeAlphaEnabled=True, PersonalYouTubeDownloaderPath="/config/personal-tools/absent",
                         PersonalYouTubeNodePath="/config/personal-tools/absent", PersonalYouTubeFfmpegPath="/config/personal-tools/absent")
    n.call(url, configuration)

    # Deleted Emby account with a live collection, and an ordinary profile deletion.
    status, _, _ = n.request(f"Users/{b['Id']}", token=n.ADMIN, method="DELETE")
    n.check("B Emby account deleted through native API", status in (200, 204) and all(u["Id"] != b["Id"] for u in n.call("Users")), Status=status)
    profile = n.call("YouTubePlugin/MyProfile", token=a["Token"])
    n.call("YouTubePlugin/MyProfile/Delete", dict(ExpectedRevision=profile["Revision"]), token=a["Token"])
    n.docker("restart", "--time", "15", n.NAME)
    n.wait_ready()
    n.wait_gates()
    n.call("PersonalChannelsFixture/ProductionServiceGate", dict(DisableExperimentalGuard=True))
    n.check("Production worker running for cleanup", n.call("YouTubePlugin/PersonalServerStatus")["WorkerRunning"])
    deadline = time.monotonic() + 90
    while "RecoveryNative_a" in [r["Name"] for r in personal_roots()] and time.monotonic() < deadline:
        time.sleep(.5)
    job = n.call("YouTubePlugin/MyJob", token=a["Token"])
    row = inventory("After deletions")
    n.check("A profile deletion removed A native root and media", "RecoveryNative_a" not in row["PersonalRoots"]
            and not sh(f"find {PERSONAL}/media -path '*{a['Id'].replace('-', '')}*' -type f").strip(), JobState=job["State"])
    residue = "RecoveryNative_b" in row["PersonalRoots"]
    n.EVIDENCE["DeletedAccountResidue"] = dict(RootPresent=residue, MediaFiles=row["MediaFiles"], NativePersonalVideos=row["NativePersonalVideos"])
    n.check("Deleted-account collection residue detected by inventory (rollback stop criterion)", residue and row["MediaFiles"] >= 1)
    n.check("Candidate still denies residue to remaining all-folders user", stream(pub["b"]["Video"], a["Token"])[0] == 404)
    admin = stream(pub["b"]["Video"], n.ADMIN)
    n.EVIDENCE["CandidateAdminResidueStatus"] = admin[0]

    # What a premature rollback does: older DLL over remaining private native state.
    swap_plugin(OLD, fixture=False)
    leaked = stream(pub["b"]["Video"], a["Token"])
    listed = n.call(f"Items?UserId={a['Id']}&Recursive=true&IncludeItemTypes=Video&Fields=Path", token=a["Token"])["Items"]
    n.EVIDENCE["PrematureRollback"] = dict(AStreamOfDeletedBStatus=leaked[0], BytesMatchPrivate=leaked[1] == pub["b"]["MediaSHA256"],
                                         AListsResidue=any((i.get("Path") or "").startswith(PERSONAL) for i in listed))
    n.check("Premature rollback exposes deleted-account private bytes (stop criterion is necessary)",
            leaked == (200, pub["b"]["MediaSHA256"]), Status=leaked[0])
    n.check("Public content works on 2.0.9.3", stream(public, a["Token"])[0] == 200)

    # Roll forward with existing personal state: controls must re-protect it.
    swap_plugin(CANDIDATE, fixture=True)
    n.check("Re-upgrade re-protects residue for remaining user", stream(pub["b"]["Video"], a["Token"])[0] == 404)
    n.check("Re-upgrade public content positive", stream(public, a["Token"])[0] == 200)

    # Administrator removal of the orphaned root via native API, then managed files offline.
    orphan = next(r for r in personal_roots() if r["Name"] == "RecoveryNative_b")
    status, _, _ = n.request(f"Library/VirtualFolders/Delete?Id={orphan['ItemId']}&RefreshLibrary=false", {}, token=n.ADMIN)
    n.EVIDENCE["NativeOrphanRootDeleteStatus"] = status
    row = inventory("After native orphan removal")
    n.check("Native API removed orphaned personal root", status in (200, 204) and not row["PersonalRoots"] and row["NativePersonalVideos"] == 0,
            Status=status)
    n.EVIDENCE["MediaLeftAfterNativeRemoval"] = row["MediaFiles"]
    n.docker("stop", "--time", "15", n.NAME)
    n.docker("start", n.NAME)
    n.wait_ready()
    n.wait_gates()
    # Offline-equivalent: worker disabled first so nothing writes during removal.
    configuration = n.call(url)
    configuration.update(PersonalYouTubeAlphaEnabled=False)
    n.call(url, configuration)
    n.docker("restart", "--time", "15", n.NAME)
    n.wait_ready()
    n.wait_gates()
    sh(f"rm -rf {PERSONAL}/media {PERSONAL}/buffer")
    n.check("Managed media and staging removed", not sh(f"ls {PERSONAL}").count("media") and inventory("Before rollback")["MediaFiles"] == 0)
    row = inventory("Before rollback")
    n.check("Rollback readback: no roots, media, staging or native personal videos",
            not row["PersonalRoots"] and row["MediaFiles"] == 0 and row["StagingFiles"] == 0 and row["NativePersonalVideos"] == 0)

    swap_plugin(OLD, fixture=False)
    for label, token in (("remaining user", a["Token"]), ("administrator", n.ADMIN)):
        for owner in ("a", "b"):
            status, digest = stream(pub[owner]["Video"], token)
            n.check(f"After verified rollback: {label} old {owner} reference gives no private bytes",
                    status in (400, 404, 500) and digest not in (pub["a"]["MediaSHA256"], pub["b"]["MediaSHA256"]), Status=status)
    listed = n.call("Items?Recursive=true&IncludeItemTypes=Video&Fields=Path", token=n.ADMIN)["Items"]
    n.check("After verified rollback: no native personal items", not any((i.get("Path") or "").startswith(PERSONAL) for i in listed))
    n.check("After verified rollback: public content positive", stream(public, a["Token"])[0] == 200)
    n.docker("restart", "--time", "15", n.NAME)
    n.wait_ready()
    time.sleep(5)
    n.check("After rollback restart: old references still empty", all(stream(pub[o]["Video"], a["Token"])[0] != 200 for o in ("a", "b")))
    n.EVIDENCE["RetainedProtectedHistory"] = sorted(sh(f"ls {PERSONAL}").split())


if __name__ == "__main__":
    CANDIDATE = n.REPO / "bin/Release/net6.0/Emby.YouTubePlugin.dll"
    n.FOLLOW_UP = follow
    n.main()
