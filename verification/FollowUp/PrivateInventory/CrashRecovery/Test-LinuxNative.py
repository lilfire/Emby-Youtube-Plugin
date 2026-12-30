"""Real Linux Emby kill at production scope persistence boundaries; synthetic data only.

Build verification/PersonalChannels first. Reuses native setup, with its own
container/network/port. No production mounts, HA, credentials or Google access.
"""
import concurrent.futures
import hashlib
import importlib.util
import json
import pathlib
import subprocess
import time

HERE = pathlib.Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("native_inventory_fixture", HERE.parent / "LinuxBarrier/Test-NativeServer.py")
n = importlib.util.module_from_spec(spec)
spec.loader.exec_module(n)
n.NAME = "emby-youtube-linux-scope-crash"
n.RELAY = n.NAME + "-http"
n.PORT = 18109
n.BASE = f"http://127.0.0.1:{n.PORT}/emby/"
n.BIN = HERE / "bin/linux-native"
n.OUTPUT = HERE / "LINUX-NATIVE-EVIDENCE.json"
n.EVIDENCE["Scope"] = ("Actual Linux Emby 4.10.1.0, native SQLite and production HTTP gates. "
    "Test-only transpiler pauses real PrivateScopes.Persist after File.Move; Docker SIGKILLs Emby. "
    "Synthetic profiles/bindings; no production mounts, Google or power-loss simulation.")
ROOT = "/config/data/youtube-personal/"
FILES = ("private-source-scopes.json", "private-source-scopes.required")


def pair():
    return {file: subprocess.check_output(["docker", "exec", n.NAME, "cat", ROOT + file], stderr=subprocess.PIPE) for file in FILES}


def fingerprint(value):
    return {key: hashlib.sha256(data).hexdigest().upper() for key, data in value.items()}


def restart():
    n.docker("start", n.NAME)
    n.wait_ready()
    state = n.wait_gates()
    n.check("Production gates installed after start", state["Installed"] and state["SourceBarrierInstalled"])
    n.call("PersonalChannelsFixture/ProductionServiceGate", dict(DisableExperimentalGuard=True))


def denied_matrix(subjects, phase):
    forbidden = ["PrivateNativeVideo", "Private Native Fixture", "PublicInventoryVideo", "Public Inventory Fixture",
                 "/config/data/youtube-personal"]
    # IDs are checked recursively in JSON, avoiding numeric substring matches
    # against a generic error's status/error code.
    references = {str(s["Video"]) for s in subjects.values()} | {
        str(s["Library"][key]) for s in subjects.values() for key in ("ItemId", "Guid")}
    for actor in ("a", "b"):
        for claim in ("a", "b"):
            uid = subjects[claim]["Id"]
            for kind, route in (
                ("Items", f"Items?UserId={uid}&Recursive=true&IncludeItemTypes=Video&EnableTotalRecordCount=true&Limit=12"),
                ("Views", f"Users/{uid}/Views?AllowDynamicChildren=false&IncludeHidden=true"),
                ("Latest", f"Users/{uid}/Items/Latest?IncludeItemTypes=Video&GroupItems=false&Limit=12"),
            ):
                denial(route, subjects[actor]["Token"], f"{phase}: {actor} {kind} claimed {claim}", forbidden, references)
        for source in ("a", "b"):
            route = f"Users/{subjects[actor]['Id']}/Items/{subjects[source]['Video']}"
            denial(route, subjects[actor]["Token"], f"{phase}: {actor} direct {source}", forbidden, references)
        denial(f"Users/{subjects[actor]['Id']}/Items/{PUBLIC_ID}", subjects[actor]["Token"],
               f"{phase}: {actor} direct public", forbidden, references | {str(PUBLIC_ID)})
    for kind, route in (("Items", "Items?Recursive=true&IncludeItemTypes=Video"), ("Views", f"Users/{subjects['a']['Id']}/Views")):
        denial(route, None, f"{phase}: anonymous {kind}", forbidden, references, anonymous=True)
    n.check(f"{phase}: independent public server info stays available", n.call("System/Info/Public", token="")["Version"] == "4.10.1.0")


def denial(route, token, label, forbidden, references, anonymous=False):
    before = n.lists()
    status, raw, headers = n.request(route, token=token)
    after = n.lists()
    try:
        body = json.loads(raw)
    except ValueError:
        body = None
    entities = {key.lower() for key in headers} & {"etag", "last-modified", "content-disposition", "content-range", "accept-ranges"}
    safe = status in ((401, 403, 404) if anonymous else (403, 404)) and not entities
    safe = safe and not any(value.encode() in raw for value in forbidden) and not n.has_reference(body, references)
    # Direct routes use the service-reference gate, lists use the item-list gate.
    reached = after["Requests"] > before["Requests"]
    if "?UserId=" in route or "/Views?" in route or "/Items/Latest?" in route:
        safe = safe and reached
    n.check(label, safe, Status=status, Bytes=len(raw), EntityHeaderCount=len(entities), ListBoundaryReached=reached)


PUBLIC_ID = None


def direct_controls(subjects, phase):
    for actor in ("a", "b"):
        subject = subjects[actor]
        for source, item_id, name in (("own", subject["Video"], f"PrivateNativeVideo_{actor}_client"),
                                      ("public", PUBLIC_ID, "PublicInventoryVideo")):
            result = n.call(f"Users/{subject['Id']}/Items/{item_id}", token=subject["Token"])
            n.check(f"{phase}: {actor} direct {source} positive", result["Name"] == name and str(result["Id"]) == str(item_id))
        other = subjects["b" if actor == "a" else "a"]
        denial(f"Users/{subject['Id']}/Items/{other['Video']}", subject["Token"],
               f"{phase}: {actor} direct foreign negative", ["PrivateNativeVideo", "/config/data/youtube-personal"], {str(other["Video"])})


def run(subjects):
    global PUBLIC_ID
    public = n.call("Items?Recursive=true&IncludeItemTypes=Video&SearchTerm=PublicInventoryVideo", token=subjects["a"]["Token"])
    PUBLIC_ID = public["Items"][0]["Id"]
    n.check("Native SQLite library exists before crashes", "/config/data/library.db" in n.docker("exec", n.NAME, "find", "/config/data", "-name", "*.db").splitlines())
    n.EVIDENCE["TestSourceSHA256"][str(pathlib.Path(__file__).resolve().relative_to(n.REPO))] = hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest().upper()
    baseline = n.BIN / "baseline-pair"
    baseline.mkdir(parents=True, exist_ok=True)
    n.docker("stop", "--time", "15", n.NAME)
    for file in FILES:
        n.docker("cp", f"{n.NAME}:{ROOT}{file}", str(baseline / file))
    n.EVIDENCE["Scenarios"] = []
    for index, scenario in enumerate(("first-scope-write", "alias-update", "complete-scope-index", "committed-update")):
        if index:
            n.docker("stop", "--time", "15", n.NAME)
        # Reset only the paired synthetic scope authority while server is stopped.
        # This is test-case isolation, not a product recovery procedure.
        for file in FILES:
            n.docker("cp", str(baseline / file), f"{n.NAME}:{ROOT}{file}")
        restart()
        n.matrix(subjects, scenario + "-before-kill")
        direct_controls(subjects, scenario + "-before-kill")
        before = pair()
        with concurrent.futures.ThreadPoolExecutor() as pool:
            pending = pool.submit(n.request, "PersonalChannelsFixture/NativeScopeCrash", dict(
                RootKey=int(subjects["a"]["Library"]["ItemId"]), OwnerUserId=subjects["a"]["Id"], Scenario=scenario), n.ADMIN)
            deadline = time.monotonic() + 15
            while True:
                state = n.call("PersonalChannelsFixture/NativeScopeCrash")
                if state["Paused"]:
                    break
                if pending.done():
                    status, _, _ = pending.result()
                    raise RuntimeError(f"Crash trigger returned early: HTTP {status}")
                if time.monotonic() >= deadline:
                    # Ensure a stalled trigger cannot hold this executor open.
                    n.docker("kill", "--signal", "KILL", n.NAME)
                    raise TimeoutError("Scope persistence boundary not reached")
                time.sleep(.05)
            n.check(scenario + ": actual production writer paused at requested boundary", state["Installed"]
                    and state["Scenario"] == scenario and state["StopAfter"] == (2 if scenario == "committed-update" else 1))
            paused = pair()
            n.docker("kill", "--signal", "KILL", n.NAME)
            stopped = json.loads(n.docker("inspect", n.NAME))[0]["State"]
            n.check(scenario + ": Emby container exited from SIGKILL", not stopped["Running"] and stopped["ExitCode"] == 137 and not stopped["OOMKilled"],
                    ExitCode=stopped["ExitCode"], OOMKilled=stopped["OOMKilled"])
            status, _, _ = pending.result(timeout=10)
            n.check(scenario + ": interrupted native HTTP call did not complete successfully", status == 502, Status=status)
        matches = hashlib.sha256(paused[FILES[0]]).hexdigest().upper() == paused[FILES[1]].decode("ascii")
        n.check(scenario + ": disk pair has expected integrity state", matches == (scenario == "committed-update"), Matches=matches)
        if scenario in ("alias-update", "committed-update"):
            doc = json.loads(paused[FILES[0]])
            n.check(scenario + ": actual new private alias is persisted", any(alias["InternalId"] == 999999999
                for scope in doc["Scopes"] for alias in scope["Aliases"]) and paused[FILES[0]] != before[FILES[0]])
        scenario_row = dict(Scenario=scenario, PairSHA256=fingerprint(paused), IntegrityMatches=matches, Restarts=[])
        n.EVIDENCE["Scenarios"].append(scenario_row)
        for round_number in (1, 2):
            if round_number == 2:
                n.docker("stop", "--time", "15", n.NAME)
            restart()
            if scenario == "committed-update":
                n.matrix(subjects, f"{scenario}-restart-{round_number}")
                direct_controls(subjects, f"{scenario}-restart-{round_number}")
            else:
                denied_matrix(subjects, f"{scenario}-restart-{round_number}")
            actual = pair()
            n.check(f"{scenario}: restart {round_number} preserves exact durable pair", actual == paused)
            scenario_row["Restarts"].append(dict(Round=round_number, PairUnchanged=actual == paused))
    n.EVIDENCE["FixtureReset"] = "Only the original paired synthetic scope files were restored offline between cases; no native DB/profile/binding rollback and no product repair claim. Entire anonymous volume removed afterwards."


if __name__ == "__main__":
    n.FOLLOW_UP = run
    n.main()
    print(json.dumps(dict(Completed=n.EVIDENCE["Completed"], Observations=len(n.ROWS), Cleanup=n.EVIDENCE["Cleanup"])))
