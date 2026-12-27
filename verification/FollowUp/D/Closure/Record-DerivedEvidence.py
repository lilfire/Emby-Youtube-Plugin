"""Verify one complete native TCP run and four complete deletion runs per OS."""
import argparse
import hashlib
import json
import pathlib
import subprocess
from FixturePaths import owned, ROOT

HERE = pathlib.Path(__file__).resolve().parent
ALL = {'dynamic', 'universal', 'adaptive', 'legacy'}
CODECS = {'dynamic':['aac','mpeg4'], 'universal':['pcm_s16le'],
          'adaptive':['aac','h264'], 'legacy':['aac','h264']}


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def file_in(folder, relative):
    path = (folder/relative).resolve(strict=True)
    assert path.is_relative_to(folder) and path.is_file()
    return path


def check_media(fixture, info, transport, outputs):
    path = file_in(fixture, info['Artifact'])
    assert path.parent == fixture/'received-derived'
    assert info['ProbeExit'] == info['DecodeExit'] == 0
    assert info['Bytes'] == path.stat().st_size and info['SHA256'] == sha(path)
    assert (info['Bytes'], info['SHA256']) in outputs
    actual = json.loads(subprocess.check_output(['ffprobe','-v','error','-show_entries',
        'stream=codec_name,codec_type','-of','json',str(path)],stderr=subprocess.PIPE,timeout=20))
    assert sorted(s['codec_name'] for s in actual['streams']) == CODECS[transport]
    assert [(s['codec_type'],s['codec_name']) for s in actual['streams']] == [
        (s['Type'],s['Codec']) for s in info['Streams']]
    subprocess.run(['ffmpeg','-v','error','-xerror','-i',str(path),'-f','null','-'],
                   capture_output=True,timeout=75,check=True)


def verify(fixture):
    assert owned(fixture,'d-closure-derived-20261027-','d-closure-linux-derived-20261027-')
    source = fixture/'derived-backpressure.json'
    r = read(source)
    linux = r['Platform']=='Linux'
    assert linux or r['Platform']=='Windows'
    assert fixture.name.startswith('d-closure-linux-') == linux
    assert r['Completed'] and r['SourcesUnchanged'] and r['EmbyVersion']=='4.10.1.0'
    assert all(sha(file_in(ROOT,k))==v for k,v in r['SourceSHA256'].items())
    assert r['SourceSHA256'] and r['Cleanup']['AllLiveBindingsPurged'] and all(r['Cleanup'].values())
    assert r['NativeCleanup']['ServerStopped'] and all(r['NativeCleanup'].values())
    folder = fixture/('plugins' if linux else 'data/plugins')
    assert sha(folder/'Emby.YouTubePlugin.dll') == r['PluginSHA256']
    assert sha(folder/'FollowUpBFixture.dll') == r['FixtureSHA256']
    base = fixture/('terminal-private' if linux else 'data/data/youtube-personal')
    if linux:
        export=read(fixture/'private-export.json')
        assert export['Filesystem']=='tmpfs' and export['FilesSHA256']
        assert all(sha(file_in(base,name))==digest for name,digest in export['FilesSHA256'].items())
        assert r['NativeImage']['RepackProof']['Completed']
    entries=read(base/'live-provenance/sync-provenance.json')['Entries']
    assert entries and all(e['State']=='Purged' for e in entries)
    for e in entries:
        path = (fixture/pathlib.PurePosixPath(e['Directory']).relative_to('/config') if linux
                else pathlib.Path(e['Directory'])).resolve()
        assert path.is_relative_to(fixture) and not path.exists()
    asset = r['Asset']
    assert asset['Completed'] and asset['DecodeExit']==0 and asset['Bytes']>100_000_000
    assert any((o['Length'],o['Sha256'])==(asset['Bytes'],asset['SHA256'])
        for e in entries for o in e['Outputs'] if o['Original'])
    outputs = {(o['Length'],o['Sha256']) for e in entries for o in e['Outputs'] if not o['Original']}
    assert outputs
    rows = r['Observations']
    assert rows and all(row['Passed'] for row in rows)
    assert rows[-1]['Check']=='Production and fixture sources remain stable'
    def one(name, tag=None):
        matches=[row for row in rows if row['Check']==name and row.get('Transport')==tag]
        assert len(matches)==1, (name,tag,len(matches))
        return matches[0]
    def controls(tag):
        hashes=set()
        for name in ('B retains exact private bytes during derived IO','Ordinary source retains exact bytes during derived IO'):
            check=one(name,tag)
            assert check['Status']==200 and check['Bytes']>1024
            assert check['SHA256']==check['ExpectedSHA256'] and len(check['SHA256'])==64
            hashes.add(check['SHA256'])
        assert len(hashes)==2 and asset['SHA256'] not in hashes
        assert 0<one('B profile saves during unread derived body',tag)['ElapsedSeconds']<3
        return hashes
    modes = set(r['Transports'])
    assert modes<=ALL and len(modes)==len(r['Transports'])==(1 if r['RevocationOnly'] else 4)
    for mode in sorted(modes):
        data = one('Derived native body is large enough for TCP backpressure',mode)
        plateau = one('Actual derived reader stalls with Ready output before EOF',mode)
        assert data['Status']==200 and data['Length']==plateau['Length']>1024*1024
        assert 128<=plateau['Position']<plateau['Length']
        samples = plateau['Samples']
        assert len(samples)>=3 and all(x['Position']==plateau['Position']
            and x['Length']==plateau['Length'] for x in samples[-3:])
        surviving=controls(mode)
        if r['RevocationOnly']:
            assert controls(mode+'-after-delete')==surviving
            assert 0<one('Profile deletion completes during unread derived body',mode)['ElapsedSeconds']<3
            denied=one('Deleted owner cannot restart derived transport',mode)
            assert denied['Status'] in (401,403,404) and denied['Bytes']<1024
            cut=one('Revoked derived body ends at exact authorized buffered prefix',mode)
            assert plateau['Position']<=cut['AuthorizedPosition']<cut['FullLength']==plateau['Length']
            assert 128<=cut['Bytes']<=cut['ReadBound']==cut['AuthorizedPosition']+65536
            assert cut['Bytes']<cut['FullLength']
            prefix=file_in(fixture,cut['Artifact'])
            full=file_in(fixture,cut['Reference'])
            assert prefix.parent==full.parent==fixture/'revoked-derived' and prefix!=full
            assert prefix.stat().st_size==cut['Bytes'] and full.stat().st_size==cut['FullLength']
            assert sha(full)==cut['FullSHA256'] and (cut['FullLength'],cut['FullSHA256']) in outputs
            assert sha(prefix)==cut['ExpectedSHA256']==cut['SHA256']
            with full.open('rb') as stream:
                assert prefix.read_bytes()==stream.read(cut['Bytes'])
        else:
            owner=one('Owner receives complete native derived output',mode)
            assert owner['Status']==200
            decoded=one('Actual owner derived response decodes',mode)['Decoded']
            assert (owner['SHA256'],owner['Bytes'])==(decoded['SHA256'],decoded['Bytes'])
            check_media(fixture,decoded,mode,outputs)
            negative=[x for x in rows if x.get('Transport')==mode and x['Check']=='Derived output denies another actor']
            assert len(negative)==2 and {x['Actor'] for x in negative}=={'foreign','serverkey'}
            assert all(x['Status'] in (401,403,404) and x['Bytes']<1024 for x in negative)
            if mode in ('adaptive','legacy'):
                retry=one('Actual owner derived response decodes',mode+'-retry')['Decoded']
                check_media(fixture,retry,mode,outputs)
                assert one('Owner can retry HLS reference after client abort',mode)['Bytes']==retry['Bytes']
                assert retry['SHA256']==decoded['SHA256']
            else:
                assert 0<one('Aborted finite derived writer releases conversion and source',mode)['ElapsedSeconds']<10
            if mode=='dynamic':
                one('Unrelated native metadata changes during the active derived body')
                change=one('Large owner body remains valid after unrelated native mutation')
                assert change['MutationObserved'] and change['Status']==200 and change['Bytes']==owner['Bytes']
    # Raw diagnostic traces, server paths and random reader IDs stay local.
    r.pop('Diagnostics',None)
    return dict(Fixture=fixture.name,SourceResultSHA256=sha(source),Evidence=r)


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--fixture',type=pathlib.Path,action='append',required=True)
    parser.add_argument('--output',type=pathlib.Path,required=True)
    args=parser.parse_args()
    assert __debug__ and args.output.resolve().parent==HERE and not args.output.exists()
    runs=[verify(p.resolve(strict=True)) for p in args.fixture]
    assert len(runs)==len({x['Fixture'] for x in runs})==5
    records=[x['Evidence'] for x in runs]
    assert len({(r['Platform'],r['PluginSHA256'],r['FixtureSHA256'],r['Asset']['SHA256']) for r in records})==1
    assert sum(not r['RevocationOnly'] for r in records)==1
    assert {r['Transports'][0] for r in records if r['RevocationOnly']}==ALL
    result=dict(Completed=True,DClosed=False,Scope='D6 finite native bodies, TCP abort and profile deletion',
        Platform=records[0]['Platform'],PluginSHA256=records[0]['PluginSHA256'],FixtureSHA256=records[0]['FixtureSHA256'],
        PositiveTransports=sorted(ALL),ProfileRevocationTransports=sorted(ALL),Runs=runs)
    args.output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
    print('Verified',result['Platform'],len(runs),'complete runs and',sum(len(r['Observations']) for r in records),'controls')


if __name__=='__main__':
    main()
