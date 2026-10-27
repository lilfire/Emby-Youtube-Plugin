"""Verify real refresh evidence without claiming the full D matrix is closed."""
import argparse, hashlib, json, pathlib

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args()
fixture = a.fixture.resolve(strict=True)
assert fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin') and not a.output.exists()
result = json.loads((fixture/'refresh-runtime.json').read_text(encoding='utf-8-sig'))
assert result['Completed'] and not result['DClosed'] and result['SourcesUnchanged']
assert result['CatalogHTTPControlled'] and result['ActualDownloader']
assert all(value is True for value in result['NativeCleanup'].values())
assert all(hashlib.sha256((root/path).read_bytes()).hexdigest().upper() == digest for path,digest in result['SourceSHA256'].items())
assert hashlib.sha256((fixture/'data/plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper() == result['PluginSHA256']
assert hashlib.sha256((fixture/'data/plugins/FollowUpBFixture.dll').read_bytes()).hexdigest().upper() == result['FixtureSHA256']
rows = result['Observations']
assert len(rows) == 21 and all(row['Passed'] for row in rows)
publications = result['Runtime']['Publications']
assert len(publications) == 5 and len({row['RootId'] for row in publications}) == 5
assert len({row['Generation'] for row in publications}) == 5
assert publications[0]['Owner'] == publications[2]['Owner'] == publications[3]['Owner'] == publications[4]['Owner'] != publications[1]['Owner']
assert [row['Revision'] for row in publications] == [1,1,2,3,4]
assert [row['KeyRevision'] for row in publications] == [1,1,1,1,2]
for publication in publications:
    assert len(publication['Buffers']) == 1
    buffer = publication['Buffers'][0]
    assert buffer['Owner'] == publication['Owner'] and buffer['Generation'] == publication['Generation']
    assert buffer['Revision'] == publication['Revision'] and buffer['SHA256'] == buffer['ActualSHA256'] and buffer['Bytes'] > 1024
assert not result['Runtime']['Active'] and not result['Runtime']['TimedOut']
personal = fixture/'data/data/youtube-personal'
journal = json.loads((personal/'publication-journal.json').read_text())['Entries']
assert len(journal) == 5 and sum(entry['State'] == 'Preparing' for entry in journal) == 2
assert not list((personal/'media').rglob('*.mp4')) and not list((personal/'buffer').rglob('*.mp4'))
for owner in {row['Owner'] for row in publications}:
    profile = json.loads((personal/(owner.replace('-','')+'.json')).read_text())
    assert profile['Current']['State'] == 'Deleted' and profile['Current']['EncryptedApiKey'] is None
result['Scope'] = 'Windows 4.10.1.0 actual JobRuntime/SaveForRefresh/VideoBuffer/NativePublisher; controlled catalog HTTP; static-original revocation and ordinary/B controls'
result['Remaining'] = ['Linux real publication', 'Derived transport references across full refresh', 'Active source/parent/library races and corrupt binding isolation',
    'Bounded lock/cancellation and TCP/load matrix', 'Actual clients, ranges, codecs and multiple native builds', 'Remaining D route/provider/options inventory']
a.output.write_text(json.dumps(result,indent=2)+'\n')
print('Verified', len(rows), 'real refresh controls; D remains open')
