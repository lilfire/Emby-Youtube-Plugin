"""Fresh, offline Linux Emby DB/HTTP fixture. No production mounts or credentials.

Run from any directory after building PersonalChannels.csproj in Release.
Only sanitized observations are exported; credentials and raw logs stay in bin/.
"""
import concurrent.futures
import argparse
import datetime
import hashlib
import json
import pathlib
import secrets
import subprocess
import threading
import time
import urllib.error
import urllib.parse
import urllib.request

HERE = pathlib.Path(__file__).resolve().parent
REPO = HERE.parents[3]
BIN = HERE / "bin" / "native-server"
NAME = "emby-youtube-linux-native-inventory"
RELAY = NAME + "-http"
IMAGE = "sha256:997e8c1ea1fde7d303eb455143e7be77dc4f20cb06acb11ffdcbcfaa87186ec2"
PORT = 18099
BASE = f"http://127.0.0.1:{PORT}/emby/"
MEDIA = "/config/verification/PersonalChannels/bin/native-client"
ADMIN = None
ROWS = []
AFTER_CHECK = False
OUTPUT = HERE / "NATIVE-SERVER-EVIDENCE.json"
RESTART_ROUNDS = 1
DIAGNOSE = False
AUDIT_VIEW_READS = False
PLUGIN_PATH = None
FOLLOW_UP = None  # Optional isolated follow-up after the shared native setup.
PUBLISH_PRIVATE = False
EVIDENCE = dict(Completed=False, Image=IMAGE, Platform="Linux x64", Observations=ROWS,
                Scope="Actual Emby server, SQLite and HTTP; synthetic profiles and native bindings; no Google or production access")


def docker(*args):
    return subprocess.check_output(["docker", *args], stderr=subprocess.PIPE, text=True, encoding="utf-8", errors="replace").strip()


def request(path, body=None, token=None, method=None):
    headers = {"Authorization": 'MediaBrowser Client="Linux inventory verification", Device="Isolated", DeviceId="linux-inventory", Version="1"'}
    if token:
        headers["X-Emby-Token"] = token
    data = None
    if body is not None:
        headers["Content-Type"] = "application/json"
        data = json.dumps(body).encode()
    req = urllib.request.Request(BASE + path, data=data, headers=headers, method=method)
    watchdog = None
    if DIAGNOSE and path.startswith(("Items?", "Users/")) and body is None:
        watchdog = threading.Timer(4, capture_slow_request, args=(path, token))
        watchdog.start()
    try:
        response = urllib.request.urlopen(req, timeout=35)
    except urllib.error.HTTPError as error:
        response = error
    except (TimeoutError, OSError) as error:
        EVIDENCE["RequestFailure"] = dict(Route=path.split("?")[0], ErrorType=type(error).__name__)
        raise
    finally:
        if watchdog:
            watchdog.cancel()
    with response:
        raw = response.read()
        return response.status, raw, dict(response.headers)


def capture_slow_request(path, token):
    """Read-only diagnostics during a slow request, outside its HTTP transport."""
    row = dict(Route=path.split('?')[0], StartedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat())
    EVIDENCE.setdefault("SlowRequests", []).append(row)
    try:
        with urllib.request.urlopen("http://127.0.0.1:18099/__inventory_relay_status", timeout=3) as response:
            row["Relay"] = json.load(response)
        # Bypass the host port and relay code. Token is stdin, never argv/logs.
        node = ("let t='';process.stdin.on('data',x=>t+=x);process.stdin.on('end',async()=>{"
                "const v=JSON.parse(t);try{const r=await fetch('http://'+v.host+':8096/emby/'+v.path,"
                "{headers:{'X-Emby-Token':v.token},signal:AbortSignal.timeout(3000)});"
                "const b=await r.text();process.stdout.write(JSON.stringify({Status:r.status,"
                "Body:v.snapshot?JSON.parse(b):undefined,Bytes:b.length}))}"
                "catch(e){process.stdout.write(JSON.stringify({ErrorType:e.name}))}})")
        for label, route, snapshot in (("DirectPublic", "System/Info/Public", False),
                                       ("DirectListStatus", "PersonalChannelsFixture/ProductionItemList", True),
                                       ("DirectSameRequest", path, False)):
            result = subprocess.run(["docker", "exec", "-i", RELAY, "node", "-e", node],
                input=json.dumps(dict(host=NAME, path=route, token=ADMIN if snapshot else token or "", snapshot=snapshot)),
                text=True, encoding="utf-8", capture_output=True, timeout=8)
            row[label] = json.loads(result.stdout) if result.returncode == 0 else dict(ExitCode=result.returncode)
        # EventPipe stacks contain method names, not request contents. Raw output
        # remains in ignored bin; portable evidence exports only relevant stacks.
        tools = BIN.parent / "diagnostic-tools"
        assemblies = list(tools.glob("**/dotnet-stack.dll"))
        if assemblies:
            process_id = docker("exec", NAME, "/bin/sh", "-c", "pidof EmbyServer").split()[0]
            tool_name = NAME + "-stacks"
            command = ["docker", "run", "--rm", "--name", tool_name, "--network", "none", "--pid", "container:" + NAME,
                "--env", f"TMPDIR=/proc/{process_id}/root/tmp", "--mount", f"type=bind,source={assemblies[0].parent},target=/tools,readonly",
                "mcr.microsoft.com/dotnet/runtime:8.0", "dotnet", "/tools/dotnet-stack.dll", "report", "--process-id", process_id]
            result = subprocess.run(command, text=True, encoding="utf-8", errors="replace", capture_output=True, timeout=15)
            (BIN / "slow-request-stacks.txt").write_text(result.stdout + result.stderr, encoding="utf-8")
            row["StackExitCode"] = result.returncode
            row["RelevantStacks"] = [block for block in result.stdout.split("\n\n")
                                     if "YouTubePlugin" in block]
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        row["DiagnosticErrorType"] = type(error).__name__
    row["FinishedUTC"] = datetime.datetime.now(datetime.timezone.utc).isoformat()


def call(path, body=None, token=None, method=None):
    status, raw, _ = request(path, body, ADMIN if token is None else token, method)
    if status not in (200, 204):
        # Never include response bodies, headers or credentials in exceptions.
        raise RuntimeError(f"Control HTTP {status}: {path.split('?')[0]}")
    return json.loads(raw) if raw else None


def check(label, condition, **values):
    ROWS.append(dict(Label=label, Pass=bool(condition), **values))
    OUTPUT.write_text(json.dumps(EVIDENCE, indent=2), encoding="utf-8")
    if not condition:
        raise AssertionError(label)


def wait_ready():
    deadline = time.monotonic() + 90
    while time.monotonic() < deadline:
        try:
            info = call("System/Info/Public", token="")
            if info.get("Version") == "4.10.1.0":
                return info
        except (OSError, RuntimeError, ValueError):
            pass
        time.sleep(.25)
    raise RuntimeError("Isolated server startup deadline")


def lists():
    return call("PersonalChannelsFixture/ProductionItemList")


def wait_gates():
    # System/Info/Public is available before plugin entry points complete.
    # Only startup readiness may poll; never retry a failed access observation.
    deadline = time.monotonic() + 45
    state = {}
    while time.monotonic() < deadline:
        try:
            state = lists()
            if state["Installed"] and state["SourceBarrierInstalled"]:
                return state
        except RuntimeError:
            pass
        time.sleep(.1)
    return state


def has_reference(value, references):
    if isinstance(value, str):
        return value in references
    if isinstance(value, list):
        return any(has_reference(v, references) for v in value)
    if isinstance(value, dict):
        return any(has_reference(v, references) for v in value.values())
    return False


def matrix(subjects, phase, a_active=True):
    for actor in ("a", "b"):
        subject = subjects[actor]
        other = subjects["b" if actor == "a" else "a"]
        for claim in (actor, "b" if actor == "a" else "a"):
            uid = subjects[claim]["Id"]
            for kind, path in (
                ("Items", f"Items?UserId={uid}&Recursive=true&IncludeItemTypes=Video&SearchTerm={'AHomeProbe' if PUBLISH_PRIVATE else 'PrivateNativeVideo'}&EnableTotalRecordCount=true&Limit=12"),
                ("Views", f"Users/{uid}/Views?AllowDynamicChildren=false&IncludeHidden=true&IncludeExternalContent=false"),
                ("Latest", f"Users/{uid}/Items/Latest?IncludeItemTypes=Video&GroupItems=false&Limit=12"),
            ):
                before = lists()
                status, raw, _ = request(path, token=subject["Token"])
                after = lists()
                text = raw.decode()
                forged = claim != actor
                own_expected = actor == "b" or a_active
                own_name = subject["Library"]["Name"] if kind == "Views" else subject["Title"]
                foreign_name = other["Library"]["Name"] if kind == "Views" else other["Title"]
                body = json.loads(raw) if status == 200 else None
                items = body if isinstance(body, list) else (body or {}).get("Items", [])
                own = sum(item.get("Name") == own_name for item in items)
                foreign_references = {str(other["Video"]), str(other["Library"]["ItemId"]), other["Library"]["Guid"]}
                foreign_reference = has_reference(body, foreign_references)
                safe = foreign_name not in text and not foreign_reference
                if forged and status in (403, 404):
                    safe = safe and own_name not in text
                else:
                    safe = safe and status == 200 and own == int(own_expected)
                    if kind == "Items":
                        safe = safe and len(items) == int(own_expected) and body["TotalRecordCount"] == int(own_expected)
                reached = after["Installed"] and after["SourceBarrierInstalled"] and after["Requests"] > before["Requests"]
                check(f"{phase}: {actor} {kind} claimed {claim}", safe and reached,
                      Status=status, OwnPresent=own, OwnExpected=own_expected,
                      ForeignReferencePresent=foreign_reference,
                      ProductionBoundaryReached=reached, SourceBarrierInstalled=after["SourceBarrierInstalled"])
    for kind, path in (("Items", "Items?Recursive=true&IncludeItemTypes=Video"),
                       ("Views", f"Users/{subjects['a']['Id']}/Views")):
        status, raw, _ = request(path)
        check(f"{phase}: anonymous {kind}", status in (401, 403, 404) and b"PrivateNative" not in raw, Status=status)
    for actor in ("a", "b"):
        result = call("Items?Recursive=true&IncludeItemTypes=Video&SearchTerm=PublicInventoryVideo", token=subjects[actor]["Token"])
        check(f"{phase}: {actor} public native video positive", len(result["Items"]) == 1
              and result["Items"][0]["Name"] == "PublicInventoryVideo", Count=result["TotalRecordCount"])
    if AUDIT_VIEW_READS:
        audit = call("PersonalChannelsFixture/NativeViewSourceReadAudit")
        check(f"{phase}: native view source filter makes no nested reads", audit["Installed"] and audit["Calls"] > 0
              and audit["NestedReads"] == 0, Audit=audit)


def main():
    global ADMIN
    BIN.mkdir(parents=True, exist_ok=True)
    assert NAME not in docker("ps", "-a", "--format", "{{.Names}}").splitlines()
    assert NAME not in docker("network", "ls", "--format", "{{.Name}}").splitlines()
    plugin = PLUGIN_PATH or REPO / "bin/Release/net6.0/Emby.YouTubePlugin.dll"
    fixture = REPO / "verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll"
    for key, path in (("PluginSHA256", plugin), ("FixtureSHA256", fixture)):
        EVIDENCE[key] = hashlib.sha256(path.read_bytes()).hexdigest().upper()
    EVIDENCE["GitHead"] = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=REPO, text=True).strip()
    EVIDENCE["StartedUTC"] = datetime.datetime.now(datetime.timezone.utc).isoformat()
    created = network = relay = False
    volumes = []
    try:
        docker("network", "create", "--internal", "--label", f"purpose={NAME}", NAME)
        network = True
        docker("create", "--name", NAME, "--label", f"purpose={NAME}", "--network", NAME,
               "--memory", "1536m", "--cpus", "2",
               "--volume", "/config", "--volume", "/history", "--env", "EMBY_YOUTUBE_HISTORY_ROOT=/history",
               "--env", "UID=0", "--env", "GID=0", IMAGE)
        created = True
        identity = json.loads(docker("inspect", NAME))[0]
        volumes = [m["Name"] for m in identity["Mounts"] if m["Type"] == "volume"]
        assert len(volumes) == 2 and all(m["Type"] == "volume" for m in identity["Mounts"])
        assert {m["Destination"] for m in identity["Mounts"]} == {"/config", "/history"}
        EVIDENCE["Isolation"] = dict(ProductionMounts=False, InternalNetwork=True, LoopbackPort=PORT)
        # Docker Desktop does not publish ports on internal-only networks.
        # A dedicated HTTP relay joins both networks; IP forwarding is disabled
        # and it only forwards inbound HTTP to this synthetic server.
        assert RELAY not in docker("ps", "-a", "--format", "{{.Names}}").splitlines()
        docker("create", "--name", RELAY, "--label", f"purpose={NAME}", "--network", "bridge",
               "--sysctl", "net.ipv4.ip_forward=0", "--publish", f"127.0.0.1:{PORT}:8080",
               "--memory", "128m", "--cpus", "1", "node:22-alpine", "node", "/relay.js", NAME)
        relay = True
        docker("cp", str(HERE / "HttpRelay.js"), RELAY + ":/relay.js")
        docker("network", "connect", NAME, RELAY)
        docker("start", RELAY)
        docker("start", NAME)
        wait_ready()
        password = secrets.token_urlsafe(30)
        call("Startup/User", dict(Name="linux-inventory-admin", Password=password), token="")
        call("Startup/RemoteAccess", dict(EnableAutomaticPortMapping=False), token="")
        call("Startup/Complete", {}, token="")
        session = call("Users/AuthenticateByName", dict(Username="linux-inventory-admin", Pw=password), token="")
        ADMIN = session["AccessToken"]
        check("Fresh Linux administrator", session["User"]["Policy"]["IsAdministrator"])
        docker("stop", "--time", "15", NAME)
        docker("cp", str(plugin), f"{NAME}:/config/plugins/Emby.YouTubePlugin.dll")
        docker("cp", str(fixture), f"{NAME}:/config/plugins/PersonalChannelsFixture.dll")
        if PUBLISH_PRIVATE:
            publisher = REPO / "verification/FollowUp/D/Closure/Fixture/bin/Release/net6.0/FollowUpBFixture.dll"
            EVIDENCE["PublisherSHA256"] = hashlib.sha256(publisher.read_bytes()).hexdigest().upper()
            docker("cp", str(publisher), f"{NAME}:/config/plugins/FollowUpBFixture.dll")
        docker("start", NAME)
        wait_ready()
        state = wait_gates()
        check("Linux production list gate and barrier installed", state["Installed"] and state["SourceBarrierInstalled"],
              State=state)
        actual = docker("exec", NAME, "sha256sum", "/config/plugins/Emby.YouTubePlugin.dll").split()[0].upper()
        check("Installed plugin hash readback", actual == EVIDENCE["PluginSHA256"], SHA256=actual)
        native_hashes = {}
        for assembly in ("Emby.Server.Implementations", "MediaBrowser.Controller"):
            native_hashes[assembly] = docker("exec", NAME, "sha256sum", f"/system/{assembly}.dll").split()[0].upper()
        EVIDENCE["NativeSHA256"] = native_hashes
        EVIDENCE["RuntimeConfig"] = json.loads(docker("exec", NAME, "cat", "/system/EmbyServer.runtimeconfig.json"))
        EVIDENCE["SourceSHA256"] = {str(path.relative_to(REPO)): hashlib.sha256(path.read_bytes()).hexdigest().upper()
                                   for path in (REPO/'src').rglob('PersonalYouTube*.cs')}
        EVIDENCE["TestSourceSHA256"] = {str(path.relative_to(REPO)): hashlib.sha256(path.read_bytes()).hexdigest().upper()
                                       for path in [pathlib.Path(__file__).resolve(), HERE / "HttpRelay.js", *fixture.parents[3].glob("*.cs")]}
        public_folder = MEDIA + "/public"
        docker("exec", NAME, "mkdir", "-p", public_folder)
        docker("exec", NAME, "/bin/ffmpeg", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i",
               "color=c=green:s=160x90:r=25:d=2", "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-y",
               public_folder + "/PublicInventoryVideo.mp4")
        call("Library/VirtualFolders", dict(Name="Public Inventory Fixture", CollectionType="homevideos", Paths=[public_folder],
             RefreshLibrary=True, LibraryOptions=dict(EnableRealtimeMonitor=False, SaveLocalMetadata=False,
             TypeOptions=[dict(Type="Video", MetadataFetchers=[], ImageFetchers=[])])))
        subjects = {}
        for owner in ("a", "b"):
            folder = MEDIA + "/" + owner
            docker("exec", NAME, "mkdir", "-p", folder)
            docker("exec", NAME, "/bin/ffmpeg", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i",
                   f"color=c={'blue' if owner == 'a' else 'red'}:s=160x90:r=25:d=2",
                   "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-y",
                   folder + f"/PrivateNativeVideo_{owner}_client.mp4")
            if PUBLISH_PRIVATE:
                user = call("Users/New", dict(Name="native-privacy-fixture-" + owner))
                policy = user["Policy"]
                policy.update(IsAdministrator=False, EnableAllFolders=True, EnableAllChannels=False,
                              EnabledChannels=[], EnableRemoteControlOfOtherUsers=False, EnableSharedDeviceControl=False)
                call(f"Users/{user['Id']}/Policy", policy)
                login = call("Users/AuthenticateByName", dict(Username=user["Name"], Pw=""), token="")
                profile = call("YouTubePlugin/MyProfile", dict(ExpectedRevision=0, Channels=["UC" + owner * 22]),
                               token=login["AccessToken"])
                published = call("FollowUpB/Publish", dict(OwnerUserId=user["Id"], VideoId="AHomeProbe" + owner,
                                 Source=folder + f"/PrivateNativeVideo_{owner}_client.mp4"))
                check(f"Published private {owner}", published["ContentProofRecorded"])
                lib = dict(Name="YouTube " + published["Generation"], ItemId=published["RootId"], Guid=published["RootGuid"])
                subjects[owner] = dict(Id=user["Id"], Token=login["AccessToken"], Library=lib, Owner=owner,
                                       Video=published["VideoId"], Title=published["Name"], Profile=profile)
                continue
            name = "Private Native Fixture " + owner
            call("Library/VirtualFolders", dict(Name=name, CollectionType="homevideos", Paths=[folder],
                 RefreshLibrary=False, LibraryOptions=dict(EnableRealtimeMonitor=False, SaveLocalMetadata=False,
                 TypeOptions=[dict(Type="Video", MetadataFetchers=[], ImageFetchers=[])])))
            lib = next(lib for lib in call("Library/VirtualFolders/Query")["Items"] if lib["Name"] == name)
            user = call("Users/New", dict(Name="native-privacy-fixture-" + owner))
            policy = user["Policy"]
            policy.update(IsAdministrator=False, EnableAllFolders=False, EnabledFolders=[lib["Guid"]],
                          EnableAllChannels=False, EnabledChannels=[], EnableRemoteControlOfOtherUsers=False,
                          EnableSharedDeviceControl=False)
            call(f"Users/{user['Id']}/Policy", policy)
            call(f"Items/{lib['ItemId']}/Refresh?Recursive=true&MetadataRefreshMode=FullRefresh&ImageRefreshMode=ValidationOnly", {})
            deadline = time.monotonic() + 45
            while True:
                # Readiness alone may retry source changes while native scanning
                # is active. Matrix observations below never retry denials.
                status, raw, _ = request(f"Items?ParentId={lib['ItemId']}&Recursive=true&IncludeItemTypes=Video", token=ADMIN)
                if status not in (200, 404):
                    raise RuntimeError(f"Scan readiness HTTP {status}")
                items = json.loads(raw)["Items"] if status == 200 else []
                if status == 200 and len(items) == 1:
                    break
                if time.monotonic() >= deadline:
                    raise RuntimeError("Synthetic scan deadline")
                time.sleep(.25)
            login = call("Users/AuthenticateByName", dict(Username=user["Name"], Pw=""), token="")
            subject = dict(Id=user["Id"], Token=login["AccessToken"], Library=lib, Owner=owner,
                           Video=items[0]["Id"], Title=f"PrivateNativeVideo_{owner}_client")
            subjects[owner] = subject
            subject["Profile"] = call("YouTubePlugin/MyProfile", dict(ExpectedRevision=0, Channels=["UC" + owner * 22]), token=subject["Token"])
            bound = call("PersonalChannelsFixture/ProductionNativeBindings", dict(RootKey=int(lib["ItemId"]), OwnerUserId=user["Id"]))
            check(f"Synthetic {owner} production binding registered", bound["Registered"], NativeCount=bound["NativeCount"])
            policy.update(EnableAllFolders=True)
            call(f"Users/{user['Id']}/Policy", policy)
            check(f"Synthetic {owner} broad native rights readback", call(f"Users/{user['Id']}")["Policy"]["EnableAllFolders"])
        state = call("PersonalChannelsFixture/ProductionServiceGate", dict(DisableExperimentalGuard=True))
        check("Experimental guard disabled", not state["ExperimentalEnabled"] and state["Production"]["Installed"])
        if AUDIT_VIEW_READS:
            call("PersonalChannelsFixture/NativeViewSourceReadAudit", {})
        matrix(subjects, "Active")
        if FOLLOW_UP is not None:
            FOLLOW_UP(subjects)
            EVIDENCE["ServerVersion"] = call("System/Info")["Version"]
            EVIDENCE["Completed"] = True
            return
        if AUDIT_VIEW_READS:
            for field in ("Id", "ParentId", "Path", "Name", "InternalId"):
                before = call("PersonalChannelsFixture/NativeViewSourceReadAudit")
                call("PersonalChannelsFixture/NativeViewSourceReadAudit", dict(RootKey=int(subjects["a"]["Library"]["ItemId"]), ReplaceField=field))
                views = call(f"Users/{subjects['a']['Id']}/Views?AllowDynamicChildren=false&IncludeHidden=true", token=subjects["a"]["Token"])
                after = call("PersonalChannelsFixture/NativeViewSourceReadAudit")
                names = [item["Name"] for item in views["Items"]]
                check(f"Actual view source with substituted {field} is excluded", after["Substitutions"] == before["Substitutions"] + 1
                      and after["NestedReads"] == 0 and after["LastSubstitutionFiltered"] and after["LastFieldChanged"]
                      and subjects["b"]["Library"]["Name"] not in names and "IsolatedSubstitutedPrivateRoot" not in names
                      and "Public Inventory Fixture" in names, ReturnedCount=len(names), SourceFiltered=after["LastSubstitutionFiltered"], Audit=after)
            matrix(subjects, "After-source-substitutions")
        warm = lists()
        check("Inventory cache built and reused", warm["SourceInventoryBuilds"] >= 1 and warm["SourceInventoryHits"] >= 1,
              Builds=warm["SourceInventoryBuilds"], Hits=warm["SourceInventoryHits"])
        for fault in (False, True):
            audit = call("PersonalChannelsFixture/NativeSourceInventoryAudit", dict(ItemKey=int(subjects["a"]["Video"]), Fault=fault))
            check(f"Actual repository SaveItems and finalizer fault={fault}", audit["During"]["Writers"] >= 1
                  and audit["After"]["Writers"] == 0 and audit["After"]["Version"] > audit["Before"]["Version"]
                  and audit["Threw"] == fault, Audit=audit)
        audit = call("PersonalChannelsFixture/NativeSourceInventoryAudit", dict(ItemKey=int(subjects["a"]["Video"]), Reader=True))
        check("Actual native writer waits for source reader", audit["TransactionWriteRejected"]
              and audit["Waiting"]["Waiting"] >= 1 and audit["Waiting"]["Readers"] >= 1
              and audit["Waiting"]["Writers"] == 0 and audit["After"]["Readers"] == 0
              and audit["After"]["Writers"] == 0 and audit["After"]["Waiting"] == 0, Audit=audit)
        audit = call("PersonalChannelsFixture/NativeSourceInventoryAudit", dict(ItemKey=int(subjects["a"]["Video"]), OptionsRootKey=int(subjects["a"]["Library"]["ItemId"])))
        check("Actual library-options write advances source version", audit["After"]["Version"] > audit["Before"]["Version"] and audit["After"]["Writers"] == 0, Audit=audit)
        matrix(subjects, "After-native-write")
        rebuilt = lists()
        check("Native writes rebuild inventory", rebuilt["SourceInventoryBuilds"] > warm["SourceInventoryBuilds"],
              Before=warm["SourceInventoryBuilds"], After=rebuilt["SourceInventoryBuilds"])
        # A new, deliberately unbound private descendant must be classified
        # from its real ancestry before any direct binding exists.
        docker("exec", NAME, "cp", MEDIA + "/a/PrivateNativeVideo_a_client.mp4", MEDIA + "/a/PrivateNativeVideo_a_grown.mp4")
        call(f"Items/{subjects['a']['Library']['ItemId']}/Refresh?Recursive=true&MetadataRefreshMode=FullRefresh&ImageRefreshMode=ValidationOnly", {}, token=subjects["a"]["Token"])
        deadline = time.monotonic() + 30
        while True:
            native = call("PersonalChannelsFixture/NativeRecreatedRootProbe")
            grown = [v for v in native["Videos"] if v["Name"] == "PrivateNativeVideo_a_grown"]
            if len(grown) == 1:
                break
            assert time.monotonic() < deadline, "Native source growth scan deadline"
            time.sleep(.1)
        check("Actual native scan persisted new unbound private descendant", len(grown) == 1 and int(grown[0]["Key"]) > 0)
        for actor in ("a", "b"):
            status, raw, _ = request("Items?Recursive=true&SearchTerm=PrivateNativeVideo_a_grown&EnableTotalRecordCount=true", token=subjects[actor]["Token"])
            value = json.loads(raw) if status == 200 else {}
            check(f"New unbound private source quarantined for {actor}", status == 200 and value.get("Items") == []
                  and value.get("TotalRecordCount") == 0, Status=status)
        matrix(subjects, "After-source-growth")
        removed = call("PersonalChannelsFixture/DeleteGrownFixtureVideo", dict(ItemKey=int(grown[0]["Key"])))
        check("Actual native source deletion readback", removed["Deleted"] and removed["NativeItemGone"] and removed["MediaFileGone"])
        # Pause the actual native HTTP writer on the selected side of production authorization.
        timing = "PersonalChannelsFixture/NativeListWriteGate"
        call(timing, dict(OwnerUserId=subjects["a"]["Id"], AfterCheck=AFTER_CHECK))
        with concurrent.futures.ThreadPoolExecutor() as pool:
            pending = pool.submit(request, f"Users/{subjects['a']['Id']}/Items/Latest?IncludeItemTypes=Video&GroupItems=false&Limit=12", token=subjects["a"]["Token"])
            try:
                deadline = time.monotonic() + 8
                while True:
                    pause = call(timing)
                    if pause["Active"]:
                        break
                    assert time.monotonic() < deadline, "Writer did not pause"
                    time.sleep(.05)
                check("Actual HTTP writer paused", not pause["TimedOut"] and not pending.done() and pause["AfterCheck"] == AFTER_CHECK)
                delete_body = dict(ExpectedRevision=subjects["a"]["Profile"]["Revision"])
                if AFTER_CHECK:
                    deleting = pool.submit(call, "YouTubePlugin/MyProfile/Delete", delete_body, subjects["a"]["Token"])
                    deadline = time.monotonic() + 5
                    while True:
                        lease = call("PersonalChannelsFixture/TransferLease?OwnerUserId=" + subjects["a"]["Id"])
                        if lease["Waiting"] >= 1:
                            break
                        assert time.monotonic() < deadline, "Deletion did not queue at owner lease"
                        time.sleep(.05)
                    check("Deletion waits for authorized writer", lease["Held"] and not deleting.done()
                          and call("YouTubePlugin/MyProfile", token=subjects["a"]["Token"])["State"] == "Draft", Waiting=lease["Waiting"])
                    saved = call("YouTubePlugin/MyProfile", dict(ExpectedRevision=subjects["b"]["Profile"]["Revision"], Channels=["UC" + "b" * 22]), token=subjects["b"]["Token"])
                    check("Independent B profile update completes while A deletion waits", saved["Revision"] == subjects["b"]["Profile"]["Revision"] + 1)
                else:
                    deleted = call("YouTubePlugin/MyProfile/Delete", delete_body, token=subjects["a"]["Token"])
                    check("Deletion persisted before writer release", deleted["State"] == "Deleted" and call("YouTubePlugin/MyProfile", token=subjects["a"]["Token"])["State"] == "Deleted")
            finally:
                call(timing, dict(Release=True))
            status, raw, headers = pending.result()
            entities = {key.lower() for key in headers} & {"etag", "last-modified", "content-disposition", "content-range", "accept-ranges"}
            if AFTER_CHECK:
                check("Authorized writer completes with only own private content", status == 200 and b"PrivateNativeVideo_a_client" in raw
                      and b"PrivateNativeVideo_b_client" not in raw, Status=status)
                deleted = deleting.result()
                lease = call("PersonalChannelsFixture/TransferLease?OwnerUserId=" + subjects["a"]["Id"])
                check("Queued deletion persists after writer release", deleted["State"] == "Deleted" and not lease["Held"] and lease["Waiting"] == 0)
            else:
                check("Revoked actual writer returns generic denial", status == 404 and raw == b"Items not found." and not entities,
                      Status=status, Bytes=len(raw), EntityHeaderCount=len(entities))
        matrix(subjects, "Deleted", a_active=False)
        for round_number in range(1, RESTART_ROUNDS + 1):
            docker("restart", "--time", "15", NAME)
            wait_ready()
            state = wait_gates()
            call("PersonalChannelsFixture/ProductionServiceGate", dict(DisableExperimentalGuard=True))
            check(f"Barrier installed after real container restart {round_number}", state["Installed"] and state["SourceBarrierInstalled"])
            if AUDIT_VIEW_READS:
                call("PersonalChannelsFixture/NativeViewSourceReadAudit", {})
            matrix(subjects, f"Restarted-{round_number}", a_active=False)
        EVIDENCE["ServerVersion"] = call("System/Info")["Version"]
        databases = docker("exec", NAME, "find", "/config/data", "-name", "*.db").splitlines()
        check("Actual native database files exist", "/config/data/library.db" in databases, DatabaseNames=[pathlib.PurePosixPath(p).name for p in databases])
        EVIDENCE["Completed"] = True
    except BaseException as error:
        EVIDENCE["FailureType"] = type(error).__name__
        # Status is independent from the list endpoint that may be blocked.
        try:
            EVIDENCE["FailureListStatus"] = lists()
            if AUDIT_VIEW_READS:
                EVIDENCE["FailureViewReadAudit"] = call("PersonalChannelsFixture/NativeViewSourceReadAudit")
        except (OSError, RuntimeError):
            EVIDENCE["FailureListStatusUnavailable"] = True
        raise
    finally:
        if relay:
            assert json.loads(docker("inspect", RELAY))[0]["Config"]["Labels"]["purpose"] == NAME
            docker("rm", "--force", RELAY)
        if created:
            identity = json.loads(docker("inspect", NAME))[0]
            assert identity["Config"]["Labels"]["purpose"] == NAME
            try:
                (BIN / "server.log").write_text(docker("logs", NAME), encoding="utf-8")
            finally:
                docker("rm", "--force", "--volumes", NAME)
        if network:
            docker("network", "rm", NAME)
        EVIDENCE["Cleanup"] = dict(ContainerGone=NAME not in docker("ps", "-a", "--format", "{{.Names}}").splitlines(),
                                   RelayGone=RELAY not in docker("ps", "-a", "--format", "{{.Names}}").splitlines(),
                                   NetworkGone=NAME not in docker("network", "ls", "--format", "{{.Name}}").splitlines(),
                                   VolumesGone=all(v not in docker("volume", "ls", "--format", "{{.Name}}").splitlines() for v in volumes))
        EVIDENCE["FinishedUTC"] = datetime.datetime.now(datetime.timezone.utc).isoformat()
        EVIDENCE["Completed"] = EVIDENCE["Completed"] and all(EVIDENCE["Cleanup"].values())
        OUTPUT.write_text(json.dumps(EVIDENCE, indent=2), encoding="utf-8")
    print(json.dumps(dict(Completed=EVIDENCE["Completed"], Observations=len(ROWS), Cleanup=EVIDENCE["Cleanup"])))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--after-write-check", action="store_true", help="Pause after production writer authorization")
    parser.add_argument("--restart-rounds", type=int, default=1)
    parser.add_argument("--diagnose", action="store_true")
    parser.add_argument("--output", type=pathlib.Path)
    parser.add_argument("--audit-view-reads", action="store_true")
    parser.add_argument("--plugin", type=pathlib.Path)
    options = parser.parse_args()
    AFTER_CHECK = options.after_write_check
    RESTART_ROUNDS = options.restart_rounds
    assert 1 <= RESTART_ROUNDS <= 20
    DIAGNOSE = options.diagnose
    AUDIT_VIEW_READS = options.audit_view_reads
    PLUGIN_PATH = options.plugin.resolve() if options.plugin else None
    if AFTER_CHECK:
        OUTPUT = HERE / "NATIVE-SERVER-WRITE-LEASE-EVIDENCE.json"
    if options.output:
        OUTPUT = options.output.resolve()
    EVIDENCE["AfterWriteCheck"] = AFTER_CHECK
    EVIDENCE["RestartRounds"] = RESTART_ROUNDS
    EVIDENCE["AuditViewReads"] = AUDIT_VIEW_READS
    main()
