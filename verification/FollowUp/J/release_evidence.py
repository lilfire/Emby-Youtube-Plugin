"""Validate the K preview review for a particular J build. No server data."""
import argparse
import hashlib
import json
import re
from pathlib import Path

# Each report must cover the named observations on the same binary. Additional
# observations are allowed, but a failure anywhere rejects that report.
REQUIRED = {
    "windows-4.10.1.0-x64": {"owner", "foreign", "anonymous", "public", "delete", "restart", "acl"},
    "linux-4.10.1.0-x64": {"owner", "foreign", "anonymous", "public", "delete", "restart", "permissions"},
    "linux-4.10.3.0-x64": {"owner", "foreign", "anonymous", "public", "delete", "restart", "permissions"},
    "remote": {"catalog", "playback", "thumbnail", "revocation", "key-isolation", "browser"},
    "recovery": {"restore", "revocation-after-restore", "conflict", "contract-drift", "crash", "sync", "live", "cache"},
    "review": {"scope", "known-limits", "privacy", "installation", "recovery-plan"},
}


def validate(rows, commit, plugin):
    if not isinstance(rows, list) or len(rows) != len(REQUIRED):
        raise ValueError("Incomplete preview evidence")
    seen = set()
    for row in rows:
        if not isinstance(row, dict):
            raise ValueError("Invalid approval record")
        suite = row.get("Suite")
        if not isinstance(suite, str) or suite not in REQUIRED or suite in seen:
            raise ValueError("Unknown or repeated approval suite")
        if (row.get("Commit") != commit or row.get("PluginSHA256") != plugin
                or row.get("Completed") is not True or row.get("CleanupVerified") is not True
                or not re.fullmatch("[A-F0-9]{64}", str(row.get("SHA256", "")))):
            raise ValueError("Incomplete or mismatched approval: " + suite)
        checks = row.get("Checks")
        if (not isinstance(checks, dict) or not REQUIRED[suite].issubset(checks)
                or any(value is not True for value in checks.values())):
            raise ValueError("Missing or failed checks in " + suite)
        seen.add(suite)
    return True


def collect(paths, commit, plugin):
    rows = []
    for path in paths:
        data = Path(path).read_bytes()
        report = json.loads(data.decode("utf-8-sig"))
        if not isinstance(report, dict) or not isinstance(report.get("Evidence"), str) or not report["Evidence"].strip():
            raise ValueError("Expected a reviewed report with an evidence reference")
        # Explicit fields only. Raw results, paths and observations stay local.
        fields = {"Suite", "Commit", "PluginSHA256", "Completed", "CleanupVerified", "Checks", "Evidence"}
        if set(report) != fields:
            raise ValueError("Unexpected review schema")
        row = {key: report[key] for key in fields - {"Evidence"}}
        rows.append(dict(row, SHA256=hashlib.sha256(data).hexdigest().upper()))
    validate(rows, commit, plugin)
    return rows


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("commit")
    parser.add_argument("plugin")
    parser.add_argument("reports", nargs="+")
    args = parser.parse_args()
    print(json.dumps(collect(args.reports, args.commit, args.plugin), sort_keys=True))
