"""Repeat the native checks per platform on one immutable build."""
import hashlib
import json
import pathlib
import subprocess
import sys

here = pathlib.Path(__file__).resolve().parent
dll = here.parents[2] / 'bin/Release/net6.0/Emby.YouTubePlugin.dll'
expected = hashlib.sha256(dll.read_bytes()).hexdigest().upper()
platform = 'Windows' if '--windows' in sys.argv else 'Linux'
cases = ['matrix', 'jobs', 'backup', 'rotate', 'offline']
if '--only' in sys.argv:
    cases = sys.argv[sys.argv.index('--only') + 1:]
for case in cases:
    args = [sys.executable, str(here / 'Native.py')]
    if platform == 'Windows':
        args.append('--windows')
    if case != 'jobs':
        args.append('--' + case)
    before = set((here / 'bin').glob('emby-f-*.json'))
    result = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=360)
    if result.returncode:
        print(result.stdout.decode(errors='replace')[-2200:], flush=True)
        raise SystemExit(result.returncode)
    new = [json.loads(path.read_bytes()) for path in set((here / 'bin').glob('emby-f-*.json')) - before]
    data, = [entry for entry in new if entry['Platform'] == platform]
    assert data['Completed'] and data['PluginSHA256'] == expected and data['PluginUnchanged']
    assert data['FixtureGone'] and data['ContainerGone'] and data.get('VolumeGone', True)
    assert all(item['Passed'] for item in data['Observations'])
    assert hashlib.sha256(dll.read_bytes()).hexdigest().upper() == expected
    print(platform, case, len(data['Observations']), 'passed', flush=True)
    (here / 'bin' / (platform + '-' + case + '.json')).write_text(json.dumps(data, indent=2))
