"""Exercise the actual candidate and deliberately malformed ZIP variants."""
import hashlib
import json
import pathlib
import sys
import tempfile
import zipfile
from verify_package import verify

source = pathlib.Path(sys.argv[1])
rows = []
with zipfile.ZipFile(source) as archive:
    originals = {entry.filename: archive.read(entry) for entry in archive.infolist()}
baseline = verify(source, hashlib.sha256(source.read_bytes()).hexdigest())
rows.append(dict(Label="Candidate with trusted SHA256 accepted", Observed=True))
with tempfile.TemporaryDirectory(prefix="youtube-j-package-") as work:
    for scenario in ("tamper", "traversal", "duplicate", "missing", "stable-version", "wrong-size", "wrong-archive-hash",
                     "no-commit", "foreign-commit", "dll-version-mismatch", "ready-without-approval",
                     "ready-unbound-approval", "ready-failed-approval"):
        files = dict(originals)
        manifest = json.loads(files["manifest.json"].decode("utf-8-sig"))
        if scenario == "tamper": files["Emby.YouTubePlugin.dll"] += b"tamper"
        if scenario == "traversal": files["../escape.dll"] = b"escape"
        if scenario == "missing": del files["LICENSE"]
        if scenario == "stable-version": manifest["Version"] = "2.0.10"
        if scenario == "wrong-size": manifest["Files"][0]["Bytes"] += 1
        if scenario == "no-commit": manifest.pop("Commit")
        if scenario == "foreign-commit":
            manifest["Commit"] = "0" * 40
            manifest["InformationalVersion"] = manifest["Version"] + "+" + "0" * 40
        if scenario == "dll-version-mismatch":
            # Manifest stays self-consistent; the DLL resource no longer matches it.
            manifest["Version"] = manifest["Version"][:-1] + "9"
            manifest["InformationalVersion"] = manifest["Version"] + "+" + manifest["Commit"]
        if scenario.startswith("ready-"):
            manifest["Status"] = "closed-alpha-ready"
            row = dict(Path="evidence.json", SHA256="0" * 64, PluginSHA256Matches=True, Completed=True, Observations=5, Failed=0)
            if scenario == "ready-without-approval": manifest["Approval"] = []
            if scenario == "ready-unbound-approval": manifest["Approval"] = [dict(row, PluginSHA256Matches=False)]
            if scenario == "ready-failed-approval": manifest["Approval"] = [dict(row, Failed=1)]
        files["manifest.json"] = json.dumps(manifest).encode()
        target = pathlib.Path(work) / (scenario + ".zip")
        with zipfile.ZipFile(target, "w") as archive:
            for name, data in files.items(): archive.writestr(name, data)
            if scenario == "duplicate":
                import warnings
                with warnings.catch_warnings():
                    warnings.simplefilter("ignore")
                    archive.writestr("LICENSE", files["LICENSE"])
        try:
            verify(target, "0" * 64 if scenario == "wrong-archive-hash" else None)
        except ValueError:
            rows.append(dict(Label=scenario + " rejected", Observed=True))
        else:
            raise AssertionError("Unexpected acceptance: " + scenario)
result = dict(Completed=True, Package=baseline, Observations=rows,
              Cleanup=dict(TemporaryVariantsGone=not pathlib.Path(work).exists()))
pathlib.Path(__file__).with_name("PACKAGE-EVIDENCE.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
print(f"Package verification: {len(rows)} observations completed")
