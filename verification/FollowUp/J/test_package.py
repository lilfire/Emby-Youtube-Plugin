"""Exercise the actual candidate and deliberately malformed ZIP variants."""
import hashlib
import json
import pathlib
import sys
import tempfile
import zipfile
from verify_package import verify, product_version
from release_evidence import REQUIRED, collect, validate

source = pathlib.Path(sys.argv[1])
rows = []
with zipfile.ZipFile(source) as archive:
    originals = {entry.filename: archive.read(entry) for entry in archive.infolist()}
baseline = verify(source, hashlib.sha256(source.read_bytes()).hexdigest())
rows.append(dict(Label="Candidate with trusted SHA256 accepted", Observed=True))
with tempfile.TemporaryDirectory(prefix="youtube-j-package-") as work:
    proofs = []
    for suite, labels in REQUIRED.items():
        report = dict(Suite=suite, Commit=baseline["Commit"], PluginSHA256=baseline["PluginSHA256"],
                      Completed=True, CleanupVerified=True, Checks={key: True for key in labels}, Evidence="Synthetic test only")
        proof = pathlib.Path(work) / (suite + ".json")
        proof.write_text(json.dumps(report))
        proofs.append(proof)
    complete = collect(proofs, baseline["Commit"], baseline["PluginSHA256"])
    rows.append(dict(Label="Synthetic complete approval schema", Observed=True))
    for name, invalid in [
        ("missing suite", complete[:-1]), ("duplicate", complete[:-1] + complete[:1]),
        ("other commit", [dict(complete[0], Commit="0" * 40)] + complete[1:]),
        ("other binary", [dict(complete[0], PluginSHA256="0" * 64)] + complete[1:]),
        ("incomplete cleanup", [dict(complete[0], CleanupVerified=False)] + complete[1:]),
        ("missing owner", [dict(complete[0], Checks={"foreign": True})] + complete[1:]),
        ("failed check", [dict(complete[0], Checks=dict(complete[0]["Checks"], owner=False))] + complete[1:]),
        ("string flag", [dict(complete[0], Completed="false")] + complete[1:])]:
        try:
            validate(invalid, baseline["Commit"], baseline["PluginSHA256"])
        except ValueError:
            rows.append(dict(Label=name + " rejected", Observed=True))
        else:
            raise AssertionError(name)
    try:
        product_version("ProductVersion".encode("utf-16-le") + bytes(2) + b"truncated")
    except ValueError:
        rows.append(dict(Label="Unterminated version rejected", Observed=True))
    else:
        raise AssertionError("Unterminated version accepted")
    preview = "-preview." in baseline["Version"]
    for scenario in ("tamper", "traversal", "duplicate", "missing", "invalid-version", "wrong-size", "wrong-archive-hash",
                     "no-commit", "foreign-commit", "dll-version-mismatch", "ready-without-approval",
                     "ready-unbound-approval", "ready-failed-approval", "wrong-ready-status"):
        files = dict(originals)
        manifest = json.loads(files["manifest.json"].decode("utf-8-sig"))
        if scenario == "tamper": files["Emby.YouTubePlugin.dll"] += b"tamper"
        if scenario == "traversal": files["../escape.dll"] = b"escape"
        if scenario == "missing": del files["LICENSE"]
        if scenario == "invalid-version": manifest["Version"] = "1.0.0-preview.0"
        if scenario == "wrong-size": manifest["Files"][0]["Bytes"] += 1
        if scenario == "no-commit": manifest.pop("Commit")
        if scenario == "foreign-commit":
            manifest["Commit"] = "0" * 40
            manifest["InformationalVersion"] = manifest["Version"] + "+" + "0" * 40
        if scenario == "dll-version-mismatch":
            # Manifest stays self-consistent; the DLL resource no longer matches it.
            prefix, number = manifest["Version"].rsplit(".", 1)
            manifest["Version"] = f"{prefix}.{int(number) + 1}"
            if not preview: manifest["AssemblyVersion"] = manifest["Version"] + ".0"
            manifest["InformationalVersion"] = manifest["Version"] + "+" + manifest["Commit"]
        if scenario == "wrong-ready-status":
            manifest["Status"] = "release-ready" if preview else "preview-ready"
            manifest["Approval"] = complete
        if scenario.startswith("ready-"):
            manifest["Status"] = "preview-ready" if preview else "release-ready"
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
(pathlib.Path(sys.argv[2]) if len(sys.argv) > 2 else pathlib.Path(__file__).with_name("PACKAGE-EVIDENCE.json")).write_text(json.dumps(result, indent=2), encoding="utf-8")
print(f"Package verification: {len(rows)} observations completed")
