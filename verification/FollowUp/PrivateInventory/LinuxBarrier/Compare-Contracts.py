"""Compare decoded native contracts; this does not enable or patch Emby."""
import hashlib
import json
from pathlib import Path

here = Path(__file__).resolve().parent
windows = json.loads((here / "bin/WINDOWS-CONTRACT.json").read_text(encoding="utf-8-sig"))
linux = json.loads((here / "bin/NATIVE-CONTRACT.json").read_text(encoding="utf-8-sig"))
remote = json.loads((here / "bin/remote-platform.json").read_text(encoding="utf-8-sig"))
assert remote["Code"] == 0
assert linux["AssemblySHA256"].lower() in remote["Output"]
assert linux["ControllerSHA256"].lower() in remote["Output"]
groups = {
    "BarrierContracts": {"SaveItems", "DeleteItems", "UpdateValuesIfNeeded", "SaveImages",
                         "DeleteObsoleteCollectionFolderAncestorIds", "UpdatePeople",
                         "SetItemExtradata", "ClearItemExtradata"},
    "LibraryStructureContracts": {"AddVirtualFolder", "AddMediaPaths", "AddMediaPathInternal",
                                  "UpdateMediaPath", "RemoveVirtualFolder", "RemoveMediaPath",
                                  "AddBackMediaPathToAllCollectionFolders"},
    "FolderContracts": {"UpdateLibraryOptions", "SaveLibraryOptions"},
}
expected = {"BarrierContracts": 13, "LibraryStructureContracts": 10, "FolderContracts": 2}
rows = []
for group, names in groups.items():
    w = {m["Signature"]: m for m in windows[group] if m["Name"] in names}
    l = {m["Signature"]: m for m in linux[group] if m["Name"] in names}
    assert w.keys() == l.keys() and len(w) == expected[group]
    for signature in sorted(w):
        a, b = w[signature], l[signature]
        assert a["IsStatic"] == b["IsStatic"] and a["Body"] == b["Body"], signature
        normalized = json.dumps(a["Body"], sort_keys=True, separators=(",", ":")).encode()
        rows.append({"Group": group, "Signature": signature, "WindowsILHash": a["Hash"],
                     "LinuxILHash": b["Hash"], "NormalizedBodySHA256": hashlib.sha256(normalized).hexdigest().upper(),
                     "DecodedBodyEqual": True})
assert sum(row["WindowsILHash"] != row["LinuxILHash"] for row in rows) == 7
evidence = {
    "Completed": True, "NativeVersion": linux["Version"], "LiveMcpHashReadback": True,
    "WindowsNativeSHA256": windows["AssemblySHA256"], "WindowsControllerSHA256": windows["ControllerSHA256"],
    "LinuxNativeSHA256": linux["AssemblySHA256"], "LinuxControllerSHA256": linux["ControllerSHA256"],
    "ServerImageId": remote["ImageId"], "ServerRepoDigests": remote["RepoDigests"],
    "Scope": "Read-only test server hashes match local inspected binaries. Decoded opcodes, resolved operands, offsets, signatures, static flags, locals, stack limits and exception regions match for 25 audited entries. No native DB/HTTP test on Linux.",
    "Methods": rows,
}
(here / "CONTRACT-EVIDENCE.json").write_text(json.dumps(evidence, indent=2) + "\n", encoding="utf-8")
print("25 native contracts equal after decoding; 7 raw repository IL hashes differ; both Linux DLL hashes match test server.")
