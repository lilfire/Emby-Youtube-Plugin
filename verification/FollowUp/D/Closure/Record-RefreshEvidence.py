"""Verify real refresh evidence without claiming the full D matrix is closed."""
import argparse, hashlib, json, pathlib, subprocess

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser()
p.add_argument('--fixture', type=pathlib.Path, required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args()
fixture = a.fixture.resolve(strict=True)
from FixturePaths import owned as owned_fixture
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
assert (fixture.is_relative_to(root/'verification/FollowUp/D/Closure/bin') or owned_fixture(fixture,'d-closure-refresh-20261027-','d-closure-linux-derived-20261027-')) and not a.output.exists()
result = json.loads((fixture/'refresh-runtime.json').read_text(encoding='utf-8-sig'))
assert result['Completed'] and not result['DClosed'] and result['SourcesUnchanged']
assert result['CatalogHTTPControlled'] and result['ActualDownloader']
linux = result.get('Platform') == 'Linux'
derived = result.get('Derived',False)
assert __debug__ and a.output.resolve().parent==pathlib.Path(__file__).resolve().parent
assert result['EmbyVersion']=='4.10.1.0' and result['Platform'] in ('Windows','Linux')
generated=fixture/('data' if linux else 'data/data')/'D5Fixture01.mp4'
assert generated.stat().st_size==result['GeneratedBytes'] and hashlib.sha256(generated.read_bytes()).hexdigest().upper()==result['GeneratedSHA256']
frames=json.loads(subprocess.check_output(['ffprobe','-v','error','-select_streams','v:0','-show_entries',
    'frame=key_frame','-of','json',str(generated)],timeout=25))['frames']
assert len(frames)==200 and sum(row['key_frame'] for row in frames)==1
shared=pathlib.Path(subprocess.check_output(['git','-C',str(root),'rev-parse','--path-format=absolute','--git-common-dir'],text=True).strip()).parent
downloader=shared/('verification/FollowUp/J/bin/tools/yt-dlp' if linux else 'verification/PersonalChannels/bin/media-tools/yt-dlp.exe')
assert hashlib.sha256(downloader.read_bytes()).hexdigest().upper()==result['DownloaderSHA256']
assert result['Runtime']['LocalCalls']==5
result['FixtureName']=fixture.name
result['RawSHA256']=hashlib.sha256((fixture/'refresh-runtime.json').read_bytes()).hexdigest().upper()
assert all(value is True for value in result['NativeCleanup'].values())
assert all(hashlib.sha256((root/path).read_bytes()).hexdigest().upper() == digest for path,digest in result['SourceSHA256'].items())
plugins = fixture/('plugins' if linux else 'data/plugins')
assert hashlib.sha256((plugins/'Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper() == result['PluginSHA256']
assert hashlib.sha256((plugins/'FollowUpBFixture.dll').read_bytes()).hexdigest().upper() == result['FixtureSHA256']
rows = result['Observations']
assert len(rows) >= 21 and all(row['Passed'] for row in rows)
if not derived: assert len(rows) == 21
else:
    retired = [row for row in rows if row['Check'] == 'Full refresh retires issued derived reference']
    groups = [[row for row in retired if row['Stage'] == stage] for stage in ('ChannelChanged','KeyChanged','FinalReady')]
    assert len(groups[0]) > 5 and all(len(group) == len(groups[0]) for group in groups)
    assert all([row['ReferenceSHA256'] for row in group] == [row['ReferenceSHA256'] for row in groups[0]] for group in groups)
    assert all(row['Status'] in (401,403,404) for row in retired)
    decoded = [row for row in rows if row['Check'] == 'Actual received derived media decodes']
    assert len(decoded) >= 10
    for row in decoded:
        value = row['Decoded']; path = (fixture/value['Artifact']).resolve()
        assert path.is_relative_to(fixture/'received-refresh') and value['ProbeExit'] == value['DecodeExit'] == 0
        assert value['SHA256'] == hashlib.sha256(path.read_bytes()).hexdigest().upper()
        assert value['Bytes']==path.stat().st_size
        assert value['TransportStream']==(not row['Label'].endswith(('-dynamic','-universal')))
        container=['-f','mpegts'] if value['TransportStream'] else []
        if container: assert path.stat().st_size%188==0 and all(x==0x47 for x in path.read_bytes()[::188])
        subprocess.run(['ffmpeg','-v','error','-xerror',*container,'-i',str(path),'-f','null','-'],check=True,capture_output=True,timeout=25)
        expected = [('video','mpeg4'),('audio','aac')] if row['Label'].endswith('-dynamic') else [('audio','mp3')] if row['Label'].endswith('-universal') else None
        streams = [(stream['Type'],stream['Codec']) for stream in value['Streams']]
        if expected is not None: assert streams == expected
        else: assert streams in ([('video','h264'),('audio','aac')],[('audio','aac')])
    for label in ('initial','final'):
        segments=[row for row in rows if row['Check']=='Actual runtime owner receives issued HLS segment' and row['Label']==label+'-master-0']
        assert [row['Index'] for row in segments]==[0,1] and all(row['Status']==200 and row['Bytes']>0 for row in segments)
        assert any(row['Label'] == label+'-dynamic' for row in decoded)
        assert any(row['Label'] == label+'-universal' for row in decoded)
        assert any(row['Label'].startswith(label+'-master-') for row in decoded)
        assert any(row['Label'].startswith(label+'-live-') for row in decoded)
        assert any(row['Label'].startswith(label+'-audio-') for row in decoded)
publications = result['Runtime']['Publications']
assert len(publications) == 5 and len({row['RootId'] for row in publications}) == 5
assert len({row['Generation'] for row in publications}) == 5
assert publications[0]['Owner'] == publications[2]['Owner'] == publications[3]['Owner'] == publications[4]['Owner'] != publications[1]['Owner']
assert [row['Revision'] for row in publications] == [1,1,2,3,4]
assert [row['KeyRevision'] for row in publications] == [1,1,1,1,2]
calls = result['Runtime']['CatalogCalls']
assert [row['Channel'] for row in calls] == ['UC'+letter*22 for letter in ('a','a','b','b','a','a','c','c','c','c')]
key_one = hashlib.sha256(b'd-runtime-synthetic-key-one').hexdigest().upper()
key_b = hashlib.sha256(b'd-runtime-synthetic-key-b').hexdigest().upper()
key_three = hashlib.sha256(b'd-runtime-synthetic-key-three').hexdigest().upper()
assert [row['KeySHA256'] for row in calls] == [key_one,key_one,key_b,key_b,key_one,key_one,key_one,key_one,key_three,key_three]
for publication in publications:
    assert len(publication['Buffers']) == 1
    buffer = publication['Buffers'][0]
    assert buffer['Owner'] == publication['Owner'] and buffer['Generation'] == publication['Generation']
    assert buffer['Revision'] == publication['Revision'] and buffer['SHA256'] == buffer['ActualSHA256']==result['GeneratedSHA256'] and buffer['Bytes']==result['GeneratedBytes'] > 1024
assert not result['Runtime']['Active'] and not result['Runtime']['TimedOut']
personal = fixture/'terminal-private' if linux else fixture/'data/data/youtube-personal'
if linux:
    exported = json.loads((fixture/'private-export.json').read_text())
    assert exported['Filesystem'] == 'tmpfs' and exported['FilesSHA256']
    for name,digest in exported['FilesSHA256'].items():
        assert hashlib.sha256((personal/name).read_bytes()).hexdigest().upper() == digest
journal = json.loads((personal/'publication-journal.json').read_text())['Entries']
assert len(journal) == 5 and sum(entry['State'] == 'Preparing' for entry in journal) == 2
assert not list((personal/'media').rglob('*.mp4')) and not list((personal/'buffer').rglob('*.mp4'))
for owner in {row['Owner'] for row in publications}:
    profile = json.loads((personal/(owner.replace('-','')+'.json')).read_text())
    assert profile['Current']['State'] == 'Deleted' and profile['Current']['EncryptedApiKey'] is None
result['Scope'] = ('Linux' if linux else 'Windows')+' 4.10.1.0 actual JobRuntime/SaveForRefresh/VideoBuffer/NativePublisher; fixture catalog and generated silent MP4 through real yt-dlp; '+('decoded dynamic/universal/HLS and issued reference revocation; ' if derived else '')+'static-original revocation and ordinary/B controls'
result['ScopeLimit'] = 'D5 only. Catalog and downloader input are local. No upstream service or production installation.'
a.output.write_text(json.dumps(result,indent=2)+'\n')
print('Verified', len(rows), 'real refresh controls; D remains open')
