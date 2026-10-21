"""Verify the combined Windows evidence without promoting it to Linux evidence."""
import argparse
import hashlib
import json
import pathlib

root = pathlib.Path(__file__).resolve().parents[3]
directory = pathlib.Path(__file__).resolve().parent
parser = argparse.ArgumentParser()
parser.add_argument('--write', action='store_true')
parser.add_argument('--checkout', action='store_true', help='Compare Git-normalized sources after checkout')
args = parser.parse_args()

def digest(data):
    return hashlib.sha256(data).hexdigest().upper()

def file_digest(path):
    return digest(path.read_bytes())

manifest_path = directory / 'WINDOWS-FINAL-MANIFEST.json'
files = sorted(directory.glob('FINAL2-*-EVIDENCE.json'))
assert len(files) == 13
files.append(directory / 'SYNC-STORAGE-FAILURE-EVIDENCE.json')
results = [json.loads(path.read_text(encoding='utf-8-sig')) for path in files]
build = results[0]['CandidateBuild']
assert all(result['CandidateBuild'] == build for result in results)
assert all(result['Observations'] and all(row.get('Pass', row.get('IsolationPass', False)) is True
    for row in result['Observations']) for result in results)
assert all(result['Cleanup'] and all(value is True for value in result['Cleanup'].values()) for result in results)
assert all(len(result['Observations']) == result.get('NativeControls', result.get('NativeObservations')) for result in results)

if args.checkout:
    assert not args.write
    manifest = json.loads(manifest_path.read_text())
    assert all(digest((root / path).read_bytes().replace(b'\r\n', b'\n')) == value
        for path, value in manifest['GitNormalizedSourceSHA256'].items())
else:
    assert all(file_digest(root / path) == value for path, value in build['SourceSHA256'].items())
    assert all(file_digest(root / path) == value for path, value in build['FixtureSourceSHA256'].items())
    assert file_digest(root / 'bin/Release/net6.0/Emby.YouTubePlugin.dll') == build['PluginSHA256']

summary = {path.name: {'SHA256': file_digest(path), 'NativeControls': len(result['Observations'])}
    for path, result in zip(files, results)}
total = sum(row['NativeControls'] for row in summary.values())
assert total == 1430
if args.write:
    assert not manifest_path.exists(), 'Preserve previous final manifest'
    source_paths = set(build['SourceSHA256']) | set(build['FixtureSourceSHA256'])
    manifest = dict(BClosed=False, WindowsRegressionComplete=True, LinuxFinalRegressionComplete=False,
        TestedPluginSHA256=build['PluginSHA256'], NativeWindowsControls=total,
        Evidence=summary,
        GitNormalizedSourceSHA256={path: digest((root / path).read_bytes().replace(b'\r\n', b'\n'))
            for path in sorted(source_paths)},
        Remaining=['Current-candidate Linux live/provider/FFmpeg/HTTP/restart validation',
            'Current-candidate native Linux event/session/controller delivery validation'],
        EnvironmentalBlocker='Docker Desktop WSL bootstrap exits with 0xc00000fd; no Linux engine')
    manifest_path.write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8')
else:
    manifest = json.loads(manifest_path.read_text())
    assert manifest['Evidence'] == summary and manifest['NativeWindowsControls'] == total
print(f'Windows final evidence verified: {len(files)} runs, {total} native controls; Linux final remains open.')
