"""Independently validate D native captures, source pins, received files and teardown."""
import argparse
from collections import Counter
import hashlib
import json
import pathlib
import re
import subprocess
from FixturePaths import owned,ROOT
from NativeVersions import OLD_IMAGE

HERE = pathlib.Path(__file__).resolve().parent

def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))

def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()

def body_path(fixture, relative, prefix='received-transports'):
    target = (fixture/relative).resolve(strict=True)
    assert target.is_relative_to(fixture/prefix)
    return target

def artifact(fixture, decoded, expected=None):
    path = body_path(fixture,decoded['Artifact'])
    assert decoded['Decoded'] and decoded['ProbeExit']==decoded['DecodeExit']==0
    assert sha(path)==decoded['SHA256'] and path.stat().st_size==decoded['Bytes']>0
    actual = json.loads(subprocess.check_output(['ffprobe','-v','error','-show_entries','stream=codec_name,codec_type',
        '-of','json',str(path)],stderr=subprocess.PIPE,timeout=20))
    assert [(x['codec_type'],x['codec_name']) for x in actual['streams']]==[(x['Type'],x['Codec']) for x in decoded['Streams']]
    if expected: assert sorted(x['codec_name'] for x in actual['streams'])==sorted(expected)
    subprocess.run(['ffmpeg','-v','error','-xerror','-i',str(path),'-f','null','-'],capture_output=True,timeout=30,check=True)

def verify(fixture,output):
    assert __debug__, 'Verification must run with Python assertions enabled'
    assert owned(fixture,'d-closure-verbs-20261027-','d-closure-linux-derived-20261027-')
    assert output.parent==HERE and not output.exists()
    native = fixture/'transport-baseline.json'
    r = read(native)
    assert r['Completed'] and not r['DClosed'] and r['ProductionPublisher']
    assert r['ArtifactMatched'] and r['HarnessStable'] and r['ControlSourcesStable'] and r['SourcesStable']
    assert all(r['Cleanup'].values()) and all(r['NativeCleanup'].values()) and r['NativeCleanup']['ServerStopped']
    assert r['Cleanup']['aRetired'] and r['Cleanup']['bRetired'] and r['NativeCleanup']['UsersGone'] and r['NativeCleanup']['LibrariesGone']
    assert r['Cleanup']['aPrivateSourceAbsentBeforeServerStop'] and r['Cleanup']['bPrivateSourceAbsentBeforeServerStop']
    sources = {**r['CandidateBuild']['SourceSHA256'],**r['ControlSourceSHA256'],**r['FixtureSourceSHA256']}
    assert all((ROOT/path).resolve().is_relative_to(ROOT) and sha(ROOT/path)==digest for path,digest in sources.items())
    assert sha(HERE/'Probe-Transport.py')==r['HarnessSHA256']
    linux = r['Platform']=='Linux'
    assert linux or r['Platform']=='Windows'
    assert r['ExpectedEmbyVersion']==r['EmbyVersion']
    plugins = fixture/('plugins' if linux else 'data/plugins')
    assert sha(plugins/'Emby.YouTubePlugin.dll')==r['InstalledPluginSHA256']==r['CandidateBuild']['PluginSHA256']
    assert sha(plugins/'FollowUpBFixture.dll')==r['TestFixtureDLLSHA256']
    assert sha(HERE/'Fixture/bin/Release/net6.0/FollowUpBFixture.dll')==r['TestFixtureDLLSHA256']
    if r['EmbyVersion']=='4.10.0.40':
        assert linux and r['NativeImage']['RequestedImage']==OLD_IMAGE
        audit = r['NativeContractAudit']
        from VerifyContracts import verify_contracts
        verify_contracts(audit)
    else:
        assert r['EmbyVersion']=='4.10.1.0'
        if linux:
            assert r['NativeImage']['RequestedImage']=='codex-emby-d-verified:4.10.1.0'
            assert r['NativeImage']['RepackProof']['Completed']
    private = fixture/('terminal-private' if linux else 'data/data/youtube-personal')
    if linux:
        export = read(fixture/'private-export.json')
        assert export['Filesystem']=='tmpfs' and export['FilesSHA256']
        for name,digest in export['FilesSHA256'].items():
            assert sha(body_path(fixture,str(pathlib.Path('terminal-private')/name),'terminal-private'))==digest
    proofs = private/'original-content-attestations.json'
    attestations = {k:next(x for x in read(proofs)['Entries'] if x['Path'].endswith('DNative'+k.upper()+'001.mp4')) for k in ['a','b']}
    assert attestations['a']['Sha256']!=attestations['b']['Sha256']
    ledgers = {}
    for kind in ('video','live'):
        path = private/f'{kind}-provenance/sync-provenance.json'
        entries = read(path)['Entries']
        assert entries and all(x['State']=='Purged' for x in entries)
        for entry in entries:
            folder = ((fixture/pathlib.PurePosixPath(entry['Directory']).relative_to('/config')) if linux else pathlib.Path(entry['Directory'])).resolve()
            assert folder.is_relative_to(fixture) and not folder.exists()
        ledgers[kind] = dict(Purged=len(entries),SHA256=sha(path))
    rows = r['Observations']
    assert rows and all(x['Pass'] is True for x in rows)
    verify_matrix = {'clients':clients,'providers':providers,'routes':routes,'providerio':providerio}[r['Matrix']]
    verify_matrix(fixture,rows,attestations,ledgers)
    r.update(ValidatedObservations=len(rows),NativeResultSHA256=sha(native),TerminalLedgers=ledgers,
             FixtureName=fixture.name,OriginalAttestationsSHA256=sha(proofs),
             PublisherSources={k:dict(SHA256=x['Sha256'],Length=x['Length']) for k,x in attestations.items()},
             Scope='Native '+r['Matrix']+' matrix on isolated '+r['Platform']+' '+r['EmbyVersion'])
    text = json.dumps(r,indent=2)+'\n'
    assert not re.search(r'(?i)(api_key=|X-Emby-Token:|pyt-open-v1-|pyt-live-v1-|pythls_|AccessToken"|Authorization"|https?://127\.)',text)
    output.write_text(text,encoding='utf-8')
    print(r['Platform'],r['EmbyVersion'],r['Matrix'],len(rows),'verified;',r['InstalledPluginSHA256'])

def clients(fixture,rows,attestations,ledgers):
    assert len(rows)==87 and ledgers['live']['Purged']>=20 and ledgers['video']['Purged']>=11
    group = lambda label:[x for x in rows if x['Label']==label]
    played = group('Native client playback')
    expected = {(engine,item,actor,'Direct') for engine in ('VLC','Windows MediaPlayer') for item,actor in
        (('a','a'),('a','anonymous'),('a','b'),('a','retired'),('b','b'),('public','b'))}
    expected |= {('VLC','a',actor,route) for actor in ('a','retired') for route in ('MPEG4','WebM','HLS')}
    children = {'HLS':('playlist','ts0','ts1'),'HLSmp4':('playlist','init','fragment0','fragment1'),
                'HLSsingle':('playlist','init','fragment0')}
    expected |= {('VLC','a',actor,route) for actor in ('a','retired','b','anonymous') for route in children}
    assert len(played)==len(expected)==28 and expected=={(x['Client'],x['Item'],x['Actor'],x['Route']) for x in played}
    for x in played:
        res = x['Result']
        assert res['Engine']==x['Client'] and res['Version'] and len(res['EngineSHA256'])==64
        color = 'red' if x['Item']=='b' else 'blue' if x['Actor']=='a' or x['Item']=='public' else None
        assert color==x['ExpectedColor']
        if not color:
            assert x['HTTPStatus'] in (401,403,404) and not x['Validators'] and not res['Colors']
            assert res['ProgressMs']==res['LengthMs']==res.get('Frames',res.get('Samples'))==0
            assert 'Failed' in res.get('Events',[]) or set(res.get('States',[])) & {6,7}
            continue
        assert x['HTTPStatus']==200 and res['Colors'][color]>=4 and not res['Colors'].get('red' if color=='blue' else 'blue')
        if x['Route']=='Direct':
            assert x['Seek'] and 200<=res['BeforeSeekMs']<=1800 and 4200<=res['ProgressMs']<=6100 and 0<res['SeekElapsedMs']<2500
            assert res.get('FramesAfterSeek',res.get('SamplesAfterSeek'))>=3 and res['LengthMs']==6000
            assert x['HTTPBytes']==attestations['b' if color=='red' else 'a']['Length']
        else:
            assert x['Client']=='VLC' and res['Frames']>=15 and res['DisplaySpanMs']>=600
            if x['Route'] in children:
                assert res['States'][-1]==6 and res['Frames']>=100 and res['DisplaySpanMs']>=4900
                artifact(fixture,x['Rendition'],['h264','aac'])
                body = body_path(fixture,x['Rendition']['Artifact']).read_bytes()
                for step in x['HlsSteps'][1:]:
                    length = step['Bytes']
                    assert hashlib.sha256(body[:length]).hexdigest().upper()==step['SHA256']
                    body = body[length:]
                assert not body
                assert tuple(v['Kind'] for v in x['HlsSteps'])==children[x['Route']]
                assert all(v['OwnerQuery'] and v['Protected'] and v['Status']==200 and v['Bytes']>0 and v['Valid']
                    and v['Playlist']==(v['Kind']=='playlist') and (v['Playlist'] or len(v['SHA256'])==64) for v in x['HlsSteps'])
    issued = {(route,kind) for route,kinds in children.items() for kind in kinds}
    assert {(x['Route'],x['Kind'],x['Actor']) for x in group('Query HLS child rejects missing or conflicting identity')
        if x['Status'] in (401,403,404)}=={(route,kind,k) for route,kind in issued for k in ('anonymous','foreign','conflict')}
    assert {x['Depth'] for x in group('Private HLS playlist remains readable with compression negotiation')
        if x['Encoding']=='identity' and 'no-store' in x['CacheControl']}=={1,2}
    assert {x['Depth'] for x in group('Header authentication stays out of HLS URIs') if x['Links']>0}=={1,2}
    assert {(x['Route'],x['Kind']) for x in group('Issued query HLS link is denied after deletion') if x['Status'] in (401,403,404)}==issued
    assert len(group('Profile deleted before retrying identical player URIs'))==1
    codecs = dict(MPEG4=['mpeg4','aac'],WebM=['vp8','vorbis'],MP3=['mp3'],FLAC=['flac'])
    received = group('Native codec transport')
    assert {(x['Route'],x['Actor']) for x in received}=={(k,a) for k in codecs for a in ('a','b','anonymous')}
    for x in received:
        if x['Actor']=='a':
            assert x['Status']==200
            artifact(fixture,x['DecodedResponse'],codecs[x['Route']])
        else: assert x['Status'] in (401,403,404) and not x['EntityHeaders'] and x['DecodedResponse'] is None
    assert {x['Item'] for x in group('Surviving exact owner or ordinary source')
        if x['SHA256']==attestations['a' if x['Item']=='public' else 'b']['Sha256']}=={'b','public'}

def providers(fixture,rows,attestations,ledgers):
    assert len(rows)==185 and ledgers['live']['Purged']==10 and ledgers['video']['Purged']==2
    group = lambda label:[x for x in rows if x['Label']==label]
    assert {x['Item'] for x in group('Provider range contains exact requested bytes')
            if x['Status']==206 and x['Bytes']==20 and x['ContentRange']=='bytes 4-23/'+str(attestations[x['Item']]['Length'])}=={'a','b'}
    converted = group('Provider FFmpeg output matches its durable attestation')
    assert {x['Item'] for x in converted}=={'a','b'}
    for x in converted:
        assert x['OutputAttested'] and x['Status']==200
        artifact(fixture,x['DecodedResponse'],['aac','mpeg4'])
    for x in group('Owner receives exact live provider bytes')+group('Ordinary library remains byte-exact'):
        source = attestations['b' if x.get('Item')=='b' else 'a']
        assert x['Status']==200 and x['SHA256']==source['Sha256'] and x['Bytes']==source['Length']
    assert {(x['Item'],x['Verb']) for x in group('Owner stops actual encoder') if x['Status'] in (200,204)}=={
        ('a','DELETE'),('a','POST'),('public','DELETE'),('public','POST')}
    for verb in ('DELETE','POST'):
        expected = {('b',s) for s in ('missing device','missing consumer','forged device','copied pair')}
        expected |= {('anonymous','copied pair'),('serverkey','copied pair')}
        assert {(x['Actor'],x['Selector']) for x in group('Unauthorized encoder stop refused')
            if x['Verb']==verb and x['Status'] in (401,403,404) and not x['Leaked'] and not x['EntityHeaders']}==expected
        assert {(x['Actor'],x['Selector']) for x in group('Unauthorized stop leaves actual encoder active')
            if x['Verb']==verb and x['Active']==1}==expected
    started = group('OS sees the specific owned FFmpeg process')
    stopped = group('The captured FFmpeg process exited')
    assert len(started)==len(stopped)==5
    assert [x['PIDs'] for x in started if len(x['PIDs'])==1 and x['Pending']]==[x['PIDs'] for x in stopped]
    assert all(not x['RemainingPIDs'] and x['Active']==0 for x in stopped)
    assert {x['Action'] for x in group('Interrupted native conversion returns no incomplete media')
        if x['Status'] in (401,403,404) and x['Bytes']<1024}=={'DELETE','POST','DeleteProfile'}
    simultaneous, = group('Reader and encoder simultaneously active at 64 KiB')
    assert simultaneous['Position']==65536 and simultaneous['EncoderPending'] and simultaneous['ReaderPending'] and simultaneous['Paused']
    deletion, = group('Mutation completes during blocked real live reads')
    assert deletion['ElapsedMs']<5000
    prefix, = group('Only the already authorized prefix crossed TCP')
    path = body_path(fixture,prefix['Artifact'])
    assert prefix['ReadAborted'] and prefix['Status']==200 and prefix['Bytes']==path.stat().st_size==65536
    assert sha(path)==prefix['SHA256']==prefix['ExpectedSHA256']
    assert {(x['Item'],x['Opens'],x['Closes']) for x in group('Native provider actually opened and closed')}=={
        ('a',4,4),('b',1,1),('public',4,4)}
    for label in ('Former provider byte link invalid','Former provider conversion invalid','Former provider metadata invalid',
                  'Former provider close invalid','Former provider open invalid'):
        assert Counter(x['Reason'] for x in group(label) if x['Status'] in (401,403,404))==Counter(Close=2,DELETE=1,POST=1,DeleteProfile=1)
    assert len(group('Unused offer revoked with profile'))==1


def providerio(fixture,rows,attestations,ledgers):
    def group(label):
        return [row for row in rows if row['Label']==label]
    stages={'reset-one','reset-two','close','delete'}
    source=attestations['a']
    assert source['Length']>=8*1024*1024 and ledgers['live']['Purged']==3
    assert len(group('Provider progress observer installed'))==1
    length=source['Length']
    assert {r['Stage'] for r in group('Provider reader plateaus before EOF') if r['Length']==length
            and 128<=r['Position']<length and r['SteadySamples']>=4}==stages
    assert {r['Stage'] for r in group('Foreign live read denied while provider active')
            if r['Status'] in (401,403,404) and not r['EntityHeaders']}==stages
    assert {r['Stage'] for r in group('Provider reader remains stalled during B and public access')}==stages
    assert {r['Stage'] for r in group('Provider survives TCP reset with exact retry')
            if r['Status']==206 and r['Bytes']==8192}=={'reset-one','reset-two'}
    assert {r['Stage'] for r in group('Mutation returns while provider is stalled')
            if 0<=r['ElapsedSeconds']<5}=={'close','delete'}
    public=group('Public range remains exact during provider IO')
    assert len(public)==6 and {r['Stage'] for r in public if r['Status']==206 and r['Bytes']==4096}==stages|{'after-close','after-delete'}
    assert len({r['SHA256'] for r in public})==1
    for item, count in [('a',1),('b',6)]:
        matches=[r for r in group('Owner receives exact live provider bytes') if r['Item']==item]
        assert len(matches)==count
        assert all(r['SHA256']==r['ExpectedSHA256']==attestations[item]['Sha256'] for r in matches)
    prefixes=group('Stopped provider sends only the authorized buffered prefix')
    assert {r['Stage'] for r in prefixes}=={'close','delete'}
    for prefix in prefixes:
        file=body_path(fixture,prefix['Artifact'])
        assert sha(file)==prefix['SHA256']==prefix['ExpectedSHA256']
        assert 128<=prefix['Bytes']==file.stat().st_size<=prefix['Bound'] and prefix['Bytes']<prefix['Length']==length
    assert {(x['Item'],x['Opens'],x['Closes']) for x in group('Each pressured provider closes once')}=={('a',2,2),('b',1,1)}
    assert group('All pressured provider leases purged')[0]['Purged']==3

def routes(fixture,rows,attestations,ledgers):
    import csv
    group = lambda label:[x for x in rows if x['Label']==label]
    with (HERE.parent/'ROUTES.csv').open(encoding='utf-8-sig') as file:
        declared={(x['Route'],x['Verbs']) for x in csv.DictReader(file)}
    stop={('/Videos/ActiveEncodings','DELETE'),('/Videos/ActiveEncodings/Delete','POST')}
    assert len(declared)==38 and stop.issubset(declared)
    private = {key:[] for key in declared-stop}
    for row in rows:
        pair = (row.get('Route'),row.get('Verb'))
        if pair in private: private[pair].append(row)
    for pair,checks in private.items():
        owners = [x for x in checks if x['Actor']=='a' and x['Status'] in (200,206)]
        assert owners, pair
        for owner in owners:
            negative = [x for x in checks if x['Label']=='Private denial' and x['Case']==owner['Case']]
            assert {x['Actor'] for x in negative}=={'b','anonymous','serverkey','forged','retired'}, (pair,owner['Case'])
            if pair[1]=='GET':
                for field in ('UserId','DeviceId'):
                    assert any(x['Actor']=='a' and x['Case']==owner['Case']+'-conflict-'+field and x['Label']=='Private denial'
                               for x in checks), (pair,owner['Case'],field)
    for x in group('Private denial'):
        assert x['Status'] in (401,403,404) and not x['EntityHeaders'] and x['Bytes']<=1024
        if x['Verb']=='HEAD':assert x['Bytes']==0
    for x in group('Owner HEAD'):
        assert x['Status']==200 and x['Bytes']==0
        if x['ExpectedLength']!=None:assert int(x['ContentLength'])==x['ExpectedLength']
    for x in group('Native OPTIONS'):
        assert x['Bytes']==0 and x['Status'] in (200,204,401,403,404,405)
    for x in group('Owner exact original'):
        assert x['Bytes']==attestations['a']['Length'] and x['SHA256']==x['ExpectedSHA256']==attestations['a']['Sha256']
    for family in ('Videos','Audio'):
        for case in ('numeric-original','guid-original','numeric-original.mp4','guid-original.mp4'):
            assert any(x['Case']==case and x['Route'].startswith('/'+family+'/') for x in group('Owner exact original'))
    assert len(group('Owner universal audio'))==2
    for x in group('Owner universal audio'):artifact(fixture,x['DecodedResponse'],['mp3'])
    assert {x['Verb'] for x in group('Owner native discovery') if x['SourceCount']==x['MatchedCount']==1}=={'GET','POST'}
    assert Counter(x['Item'] for x in group('Surviving original control') if x['Status']==200 and x['SHA256']==
        attestations['b' if x['Item']=='b' else 'a']['Sha256'])==Counter(b=2,public=2)
    assert len(group('Production profile retired with issued references outstanding'))==1
    assert len(group('Raw original suffix'))==1 and group('Raw original suffix')[0]['Bytes']==128
    playlists = group('Owner HLS playlist')
    assert len(playlists)==14 and all(x['References']>0 and x['Status']==200 for x in playlists)
    parts = {}
    for row in group('Owner HLS segment'):
        file = body_path(fixture,row['Artifact'],'received-routes')
        assert sha(file)==row['SHA256'] and file.stat().st_size==row['Bytes']>0
        parts[row['Artifact']]=file.read_bytes()
        if row['Caption']:
            assert parts[row['Artifact']].startswith(b'WEBVTT') and b'FixtureBlueCaption' in parts[row['Artifact']] and b'EndOfCue' in parts[row['Artifact']]
    assert {x['Case'] for x in group('Owner HLS segment') if x['Caption']}=={'subtitles','live_subtitles'}
    assert {x['Case'] for x in group('Decoded full HLS rendition')}=={family+'-'+kind+'-'+container
        for family in ('Videos','Audio') for kind in ('master','live') for container in ('mp4','ts')}
    for row in group('Decoded full HLS rendition'):
        data = [parts[part] for part in row['Parts']]
        expected = ['aac','h264'] if row['Case'].startswith('Videos') else ['aac']
        if row['Case'].endswith('-mp4'):
            assert len(data)>=3 and data[0][4:8]==b'ftyp' and b'moov' in data[0]
            assert all(b'moof' in part and b'mdat' in part for part in data[1:])
        if '-master-' in row['Case']:
            parallel,=[x for x in group('Concurrent out-of-order adaptive fetch') if x['Case']==row['Case']]
            assert parallel['ReverseOrderSHA256']==[hashlib.sha256(part).hexdigest().upper() for part in reversed(data)]
        decoded=row['DecodedResponse']
        assert b''.join(data)==body_path(fixture,decoded['Artifact']).read_bytes()
        artifact(fixture,decoded,expected)
    assert len(group('Concurrent out-of-order adaptive fetch'))==4

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--fixture',type=pathlib.Path,required=True)
    parser.add_argument('--output',type=pathlib.Path,required=True)
    args = parser.parse_args()
    verify(args.fixture.resolve(strict=True),args.output.resolve())
