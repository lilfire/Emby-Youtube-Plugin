"""Validate restart-fix evidence and read back isolated fixture cleanup."""
import datetime
import hashlib
import json
import pathlib
import subprocess

HERE = pathlib.Path(__file__).resolve().parent
REPO = HERE.parents[3]


def read(path):
    raw = path.read_bytes()
    return json.loads(raw.decode("utf-16" if raw.startswith((b"\xff\xfe", b"\xfe\xff")) else "utf-8-sig"))


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def main():
    plugin_hash = sha(REPO / "bin/Release/net6.0/Emby.YouTubePlugin.dll")
    fixture_hash = sha(REPO / "verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll")
    results = {}
    for filename, count in (("VIEW-READ-FIX-EVIDENCE.json", 292), ("VIEW-READ-WRITE-LEASE-FIX-EVIDENCE.json", 258)):
        evidence = read(HERE / filename)
        assert evidence["Completed"] and len(evidence["Observations"]) == count
        assert all(row["Pass"] for row in evidence["Observations"])
        assert evidence["PluginSHA256"] == plugin_hash and evidence["FixtureSHA256"] == fixture_hash
        assert evidence["RestartRounds"] == 10 and not evidence.get("SlowRequests")
        assert all(evidence["Cleanup"].values())
        for name, digest in evidence["SourceSHA256"].items():
            assert sha(REPO / name) == digest, name
        for name, digest in evidence["TestSourceSHA256"].items():
            assert sha(REPO / name) == digest, name
        results[filename] = dict(Observations=count, SHA256=sha(HERE / filename))
    baseline = read(HERE / "VIEW-READ-BASELINE-EVIDENCE.json")
    assert not baseline["Completed"] and baseline["FailureViewReadAudit"]["NestedReads"] > 0
    assert baseline["Observations"][-1]["OwnExpected"] and baseline["Observations"][-1]["Status"] == 404
    assert all(baseline["Cleanup"].values()) and baseline["FixtureSHA256"] == fixture_hash
    original = read(HERE / "RESTART-DIAGNOSTIC-WRITE-LEASE-EVIDENCE.json")
    assert not original["Completed"] and original["FailureType"] == "TimeoutError"
    diagnostic = original["SlowRequests"][0]
    assert diagnostic["DirectPublic"]["Status"] == 200 and diagnostic["DirectSameRequest"]["ErrorType"] == "TimeoutError"
    assert diagnostic["StackExitCode"] == 0 and any("BeforeViewSources" in stack for stack in diagnostic["RelevantStacks"])
    native = read(HERE / "VIEW-READ-WINDOWS-METADATA-EVIDENCE.json")
    assert native["Completed"] and len(native["Observations"]) == 119
    assert all(row.get("IsolationPass", True) for row in native["Observations"])
    component = read(HERE / "VIEW-READ-COMPONENT-EVIDENCE.json")
    assert component["Completed"] and component["TestDataGone"] and component["ProductionDLLSHA256"] == plugin_hash
    assert len(component["Observations"]) == 46 and all(row["Pass"] for row in component["Observations"])
    gate = read(HERE / "bin/view-read-gate-component.json")
    assert gate["ProductionDLLSHA256"] == plugin_hash and len(gate["Observations"]) == 16
    assert all(row["Reproduced"] for row in gate["Observations"])
    fields = ("Label", "ReturnedNames", "TotalRecordCount", "ExpectedCount", "Status", "IsolationPass", "OwnPresent", "ForeignPresent", "DeletedPresent")
    def views(value):
        return [{key: row.get(key) for key in fields} for row in value["Observations"] if row.get("Kind") == "Views"]
    baseline_comparisons = {}
    for family in ("DYNAMIC", "LEASE"):
        candidate = read(HERE / f"VIEW-READ-WINDOWS-{family}-CANDIDATE.json")
        old = read(HERE / f"VIEW-READ-WINDOWS-{family}-BASELINE.json")
        assert views(candidate) == views(old)
        failures = [row for row in candidate["Observations"] if row.get("IsolationPass") is False]
        assert len(failures) == 12 and all(row["Kind"] == "Views" and row["Status"] == 200
            and not row["ForeignPresent"] and row["TotalRecordCount"] == row["ExpectedCount"] + 1
            and "Playlists" in row["ReturnedNames"] for row in failures)
        baseline_comparisons[family] = dict(ViewRows=len(views(old)), SameViewResults=True, CountFailuresBothDLLs=len(failures), AcceptedAsCountVerification=False)
    cleanup_script = "$ErrorActionPreference='Stop'; $r=Resolve-Path 'verification/WatchState/bin/emby-isolated'; @{ServerStopped=(-not [bool](Get-Process EmbyServer -ErrorAction SilentlyContinue));ProfilesGone=(-not (Test-Path (Join-Path $r 'data/data/youtube-personal')));FixtureGone=(-not (Test-Path (Join-Path $r 'data/plugins/PersonalChannelsFixture.dll')))}|ConvertTo-Json -Compress"
    cleanup = json.loads(subprocess.check_output(["powershell", "-NoProfile", "-Command", cleanup_script], cwd=REPO, text=True))
    assert all(cleanup.values())
    fixture_cleanup = read(REPO / "verification/PersonalChannels/bin/native-client-cleanup.json")
    assert all(fixture_cleanup[key] for key in ("UsersGone", "LibrariesGone", "FixtureGone", "GuardGone", "MediaGone"))
    containers = subprocess.check_output(["docker", "ps", "-a", "--format", "{{.Names}}"], text=True).splitlines()
    networks = subprocess.check_output(["docker", "network", "ls", "--format", "{{.Name}}"], text=True).splitlines()
    assert not any(name.startswith("emby-youtube-linux-native-inventory") for name in containers + networks)
    result = dict(Completed=True, DateUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),
        PluginSHA256=plugin_hash, FixtureSHA256=fixture_hash, Linux=results,
        BaselineMechanismReproduced=True, OriginalTimeoutTransportAndStacksVerified=True,
        WindowsNativeMetadataObservations=119, ComponentObservations=46, GateComponent=gate,
        WindowsViewBaselineComparisons=baseline_comparisons, WindowsCleanup=fixture_cleanup,
        SeparateCleanupReadback=cleanup | dict(LinuxContainersGone=True, LinuxNetworkGone=True),
        LilflixChanged=False, Scope="Nested native view-source reads removed; exact candidate regression, not universal platform, discovery or crash-recovery acceptance")
    (HERE / "VIEW-READ-SUMMARY.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(json.dumps(dict(Completed=True, PluginSHA256=plugin_hash, LinuxObservations=550,
        WindowsMetadataObservations=119, ComponentObservations=62, CleanupVerified=True)))


if __name__ == "__main__":
    main()
