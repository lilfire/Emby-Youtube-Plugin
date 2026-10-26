"""Read back B's current Windows/Linux evidence and its normalized sources."""
import argparse, hashlib, json, pathlib

root = pathlib.Path(__file__).resolve().parents[3]
directory = pathlib.Path(__file__).resolve().parent
p = argparse.ArgumentParser()
p.add_argument('--write', action='store_true')
a = p.parse_args()
manifest_path = directory/'B-CLOSURE-MANIFEST.json'
digest = lambda path: hashlib.sha256(path.read_bytes().replace(b'\r\n', b'\n')).hexdigest().upper()

if a.write:
    assert not manifest_path.exists(), 'Preserve prior closure manifest'
    windows_keys = ['LIVE-TRANSCODE', 'LIVE-RESTART', 'LIVE-REVOCATION', 'LIVE-ENCODER', 'LIVE-CONTRACT',
        'SESSIONS', 'READY', 'CREDENTIALS', 'GLOBAL', 'PUSH', 'PROVIDERS', 'REUSE', 'CLIENT', 'STORAGE']
    tail = {'GLOBAL', 'PUSH', 'PROVIDERS', 'REUSE', 'CLIENT', 'STORAGE'}
    names = [('OCT26TAIL-' if key in tail else 'OCT26WIN-')+key+'-EVIDENCE.json' for key in windows_keys]
    names += ['LINUX-FINAL-oct26-live02-EVIDENCE.json']
    names += ['LINUX-oct26-events03-'+key+'-EVIDENCE.json' for key in ('sessions', 'ready', 'credentials', 'push')]
    build = json.loads((directory/'bin/candidate-build.json').read_text())
    paths = set(build['SourceSHA256']) | set(build['FixtureSourceSHA256'])
    paths |= {str(path.relative_to(root)).replace('\\', '/') for path in directory.glob('*.py')}
    paths |= {str(path.relative_to(root)).replace('\\', '/') for path in directory.glob('*.ps1')}
    manifest = dict(BClosed=True, EmbyVersion='4.10.1.0', TestedPluginSHA256=build['PluginSHA256'],
        Evidence={name:digest(directory/name) for name in names},
        GitNormalizedSourceSHA256={path:digest(root/path) for path in sorted(paths)},
        ContractAuditSHA256=digest(directory/'LINUX-CONTRACT-AUDIT.json'),
        Scope='Server-side access model in SUPPORT-MODEL.md; isolated native Windows and Linux fixtures; no production installation or physical client claim')
else:
    manifest = json.loads(manifest_path.read_text())

assert manifest['BClosed'] and len(manifest['Evidence']) == 19
assert all(digest(root/path) == value for path, value in manifest['GitNormalizedSourceSHA256'].items())
assert digest(directory/'LINUX-CONTRACT-AUDIT.json') == manifest['ContractAuditSHA256']
totals = dict(Windows=0, Linux=0)
for name, expected in manifest['Evidence'].items():
    path = directory/name
    assert digest(path) == expected, name+': evidence changed'
    result = json.loads(path.read_text(encoding='utf-8-sig'))
    rows = result['Observations']
    assert rows and all(row.get('Pass', row.get('IsolationPass', False)) is True for row in rows), name
    assert result['Cleanup'] and all(x is True for x in result['Cleanup'].values()), name+': cleanup'
    assert result['CandidateBuild']['PluginSHA256'] == manifest['TestedPluginSHA256'], name+': candidate'
    assert len(rows) == result.get('NativeControls', result.get('NativeObservations')), name+': count'
    assert result.get('Completed', True), name+': incomplete'
    platform = 'Linux' if name.startswith('LINUX-') else 'Windows'
    if platform == 'Linux':
        assert result['Platform'] == 'Linux'
    totals[platform] += len(rows)
assert totals['Windows'] == 1430 and totals['Linux'] >= 500, totals
if a.write:
    manifest['NativeControls'] = totals
    manifest_path.write_text(json.dumps(manifest, indent=2)+'\n')
else:
    assert manifest['NativeControls'] == totals
print('B closure evidence verified:', totals, '; 19 isolated runs, one candidate; all cleanup passed.')
