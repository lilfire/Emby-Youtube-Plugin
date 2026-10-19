"""Fetch official Linux media tools for the isolated J fixtures, verifying SHA256.

Writes only to J/bin/tools (git-ignored). Two yt-dlp releases (previous and
latest) model a tool update; the aarch64 build models an architecture mismatch.
"""
import hashlib
import io
import json
import pathlib
import tarfile
import urllib.request

OUT = pathlib.Path(__file__).resolve().parent / "bin/tools"


def fetch(url, limit=256 * 1024 * 1024):
    request = urllib.request.Request(url, headers={"User-Agent": "Emby-personal-YouTube-J-verification"})
    with urllib.request.urlopen(request, timeout=60) as response:
        return response.read(limit)


def verified(url, digest):
    content = fetch(url)
    actual = hashlib.sha256(content).hexdigest()
    assert actual == digest.lower(), "Official tool checksum mismatch: " + url
    return content


def write(name, data, mode=0o755):
    path = OUT / name
    path.write_bytes(data)
    path.chmod(mode)
    return hashlib.sha256(data).hexdigest().upper()


def ytdlp(release, asset):
    assets = {a["name"]: a["browser_download_url"] for a in release["assets"]}
    sums = fetch(assets["SHA2-256SUMS"]).decode()
    digest = next(line.split()[0] for line in sums.splitlines() if line.endswith(" " + asset))
    return verified(assets[asset], digest)


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    report = {}
    releases = json.loads(fetch("https://api.github.com/repos/yt-dlp/yt-dlp/releases?per_page=5"))
    stable = [r for r in releases if not r["prerelease"] and not r["draft"]]
    latest, previous = stable[0], stable[1]
    report["yt-dlp"] = dict(Release=latest["tag_name"], SHA256=write("yt-dlp", ytdlp(latest, "yt-dlp_linux")))
    report["yt-dlp-previous"] = dict(Release=previous["tag_name"], SHA256=write("yt-dlp-previous", ytdlp(previous, "yt-dlp_linux")))
    report["yt-dlp-aarch64"] = dict(Release=latest["tag_name"], SHA256=write("yt-dlp-aarch64", ytdlp(latest, "yt-dlp_linux_aarch64")))
    sums = fetch("https://nodejs.org/dist/latest-v24.x/SHASUMS256.txt").decode()
    node_hash, node_name = next(line.split() for line in sums.splitlines() if line.endswith("-linux-x64.tar.xz"))
    with tarfile.open(fileobj=io.BytesIO(verified("https://nodejs.org/dist/latest-v24.x/" + node_name, node_hash))) as archive:
        member = archive.getmember(node_name.removesuffix(".tar.xz") + "/bin/node")
        report["node"] = dict(Archive=node_name, SHA256=write("node", archive.extractfile(member).read()))
    release = json.loads(fetch("https://api.github.com/repos/yt-dlp/FFmpeg-Builds/releases/latest"))
    asset = next(a for a in release["assets"] if a["name"].endswith("-linux64-gpl.tar.xz") and "master" in a["name"])
    content = fetch(asset["browser_download_url"])
    assert asset["digest"] == "sha256:" + hashlib.sha256(content).hexdigest()
    with tarfile.open(fileobj=io.BytesIO(content)) as archive:
        for name in ("ffmpeg", "ffprobe"):
            member = next(m for m in archive.getmembers() if m.name.endswith("/bin/" + name))
            report[name] = dict(Release=release["tag_name"], Asset=asset["name"], SHA256=write(name, archive.extractfile(member).read()))
    (OUT / "tools.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
