"""Check the D1–D7 candidate, replay its recorders and verify tracked evidence."""
import argparse
import csv
import hashlib
import json
import re
import subprocess
import sys
import uuid
from collections import Counter
from pathlib import Path
from FinalMatrix import (ROOT, HERE, PLUGIN, FIXTURE, BUILT, BASE, COMPONENTS, RAW,
                         RECORD, REVOKE, RUNTIMES, read, sha, plan, suites, check_candidate)
from VerifyContracts import verify_contracts

REVISION = '415f08fa59968e8c206dcc03e49b03abee53ae04'
PLUGIN_SHA = '5BA6E405E8A481C5E1DA38F7EBEFE4F711602A13A9A28D2D4BD70420B9C00543'
FIXTURE_SHA = '3F728DD53F92F09F0277B46D4B7AEC132BBAB34BC6BC81228C5FF70930B12717'
DATE = '20261227'
INDEX = HERE / ('FINAL-' + DATE + '.json')
ROUTES = HERE / ('FINAL-ROUTES-MAP-' + DATE + '.json')
ATTEMPTS = {('WINDOWS','file'): 47}
SECRET = re.compile(r'(?i)(?:api_key=|access_token=|X-Emby-Token:|pyt-open-v1-|pyt-live-v1-|pythls_|"(?:AccessToken|Authorization|Password|Token)"\s*:\s*"[^"]+|[?&]PersonalHlsReference=)')
STOP = {'DELETE':'/Videos/ActiveEncodings','POST':'/Videos/ActiveEncodings/Delete'}
REQUIREMENTS = {
    'D1': ('routes','providers','file','sources'),
    'D2': ('providers','providerio','sources','routes','clients','derived'),
    'D3': ('sources','file','recovery','refresh','derived'),
    'D4': ('recovery','sources','store'),
    'D5': ('refresh',),
    'D6': ('admission','store','owner','pressure','derived','providers','providerio'),
    'D7': ('ranges','clients','routes','sources')
}


def fingerprint(path):
    data = path.read_bytes()
    if b'\0' not in data:
        data = data.replace(b'\r\n', b'\n')
    return hashlib.sha256(data).hexdigest().upper()


def publish(path, data):
    text = json.dumps(data, indent=2, ensure_ascii=False) + '\n'
    assert not SECRET.search(text), path.name
    with path.open('x', encoding='utf-8', newline='\n') as stream:
        stream.write(text)


def suites_to_check():
    for runtime in RUNTIMES:
        for suite in suites(runtime):
            yield runtime, suite
    for suite in COMPONENTS:
        yield 'WINDOWS', suite


def filename(runtime, suite):
    return 'FINAL-' + runtime + '-' + suite.upper() + '-' + DATE + '.json'


def inputs(runtime, suite):
    if suite in COMPONENTS:
        return [HERE / 'bin' / filename(runtime, suite)]
    number = ATTEMPTS.get((runtime,suite), 47 if runtime == 'LINUX-4100040' else 40)
    return [folder / RAW[suite] for folder, _ in plan(runtime, suite, number)]


def invoke(runtime, suite, files, output):
    command = [sys.executable, str(HERE / ('Record-' + RECORD[suite] + '.py'))]
    for raw in files:
        assert raw.is_file(), raw
        if suite in COMPONENTS:
            command.extend(['--result',str(raw)])
        else:
            command.extend(['--fixture',str(raw.parent)])
    if suite == 'sources':
        command.append('--require-same-length')
    subprocess.run(command + ['--output',str(output)], check=True, cwd=ROOT, timeout=480)


def validate_native(record, suite, runtime, cleanup):
    platform, version = RUNTIMES[runtime]
    assert record['Completed'] and record['Platform'] == platform and record['EmbyVersion'] == version
    assert record.get('PluginSHA256',record.get('InstalledPluginSHA256')) == PLUGIN_SHA
    assert record.get('FixtureSHA256',record.get('TestFixtureDLLSHA256')) == FIXTURE_SHA
    assert cleanup['ServerStopped'] and cleanup['LibrariesGone'] and cleanup['UsersGone'] and all(cleanup.values())
    assert all(record.get('Cleanup',{}).values())
    if suite in BASE:
        assert record['CandidateBuild']['PluginSHA256'] == PLUGIN_SHA
        assert record['SourcesStable'] and record['ControlSourcesStable'] and record['ArtifactMatched']
        assert record['HarnessStable'] and record['ProductionPublisher']
        if runtime == 'LINUX-4100040':
            verify_contracts(record['NativeContractAudit'])
    else:
        assert record['SourcesUnchanged']
    rows = record['Observations']
    assert rows
    for row in rows:
        if 'Pass' in row or 'Passed' in row:
            assert row.get('Pass',row.get('Passed')) is True
        else:
            assert suite in ('sources','ranges') and 'ForeignIsolation' in row
            if row['Actor'] == 'a':
                absent = 'subtitles.m3u8' in row['Route'] or '/hls/missing/' in row['Route']
                assert row['Status'] == (404 if absent else 200)
            else:
                assert row['ForeignIsolation'] and row['Status'] in (401,403,404)
                assert not row['EntityHeaders'] and not row['PrivateReference'] and not row['Playlist']
    if suite in ('routes','clients','providers','providerio'):
        assert record['Matrix'] == suite
    elif suite == 'sources':
        assert record['SourceBoundaries'] and record['OtherHls'] and record['MetadataTransports']
    elif suite == 'recovery':
        assert record['NativeRestartChecks'] and record['NativeRescanRecovery'] and record['ExtendedSourceIO']
        assert record['WholeConfiguredLibraryMove'] and record['NativePluginFilesUnchanged']
        assert record['NativeFileIdentityRetirements']
    elif suite == 'refresh':
        assert record['Derived'] and record['ActualDownloader'] and record['Runtime']['LocalCalls'] == 5
    elif suite == 'file':
        if platform == 'Windows':
            assert sum(x['PathVariant']=='ShortName' for x in rows) == 12
        else:
            assert record['RawRequestOrigin'] == 'container loopback via actual TCP'
    elif suite == 'owner':
        assert record['FixtureHeldOwnerGate']
    elif suite == 'pressure':
        load = record['Load']
        assert load['Workers'] == 2 and load['ElapsedSeconds'] >= 300 and len(load['Checkpoints']) >= 30
        assert all(x['Purged'] and not x['Held'] and not x['Waiting'] for x in load['Checkpoints'])
    expected = {'ranges':397, 'clients':87, 'providers':185, 'providerio':63, 'owner':16,
                'recovery':204, 'refresh':112, 'file':48 if platform=='Windows' else 12,
                'sources':235 if platform=='Windows' else 239}
    if suite in expected:
        assert len(rows) == expected[suite], (suite, len(rows))
    return len(rows)


def inspect(runtime, suite, doc):
    assert doc['Completed']
    if suite in COMPONENTS:
        assert doc['PluginSHA256'] == PLUGIN_SHA and doc['TestDataGone']
        assert doc['Count'] == len(doc['Checks']) == (37 if suite=='admission' else 229)
        return doc['Count']
    if suite == 'derived':
        assert set(doc['ProfileRevocationTransports']) == set(doc['PositiveTransports']) == set(REVOKE)
        assert len(doc['Runs']) == 5 and doc['PluginSHA256'] == PLUGIN_SHA and doc['FixtureSHA256'] == FIXTURE_SHA
        runs = [x['Evidence'] for x in doc['Runs']]
        assert sum(r['RevocationOnly'] for r in runs) == 4
        return sum(validate_native(r,suite,runtime,r['NativeCleanup']) for r in runs)
    return validate_native(doc.get('Evidence',doc),suite,runtime,doc['NativeCleanup'])

def coverage():
    with (HERE.parent / 'ROUTES.csv').open(encoding='utf-8-sig') as stream:
        declared = [(row['Route'],row['Verbs']) for row in csv.DictReader(stream)]
    assert len(declared) == len(set(declared)) == 38
    result = []
    for runtime in RUNTIMES:
        routes = read(HERE / filename(runtime,'routes'))['Observations']
        providers = read(HERE / filename(runtime,'providers'))['Observations']
        for route, verb in declared:
            stop = STOP.get(verb) == route
            if stop:
                source = providers
                positive = [i for i,x in enumerate(source) if x['Label']=='Owner stops actual encoder'
                            and x['Verb']==verb and x['Item']=='a' and x['Status'] in (200,204)]
                denied = [i for i,x in enumerate(source) if x['Label']=='Unauthorized encoder stop refused'
                          and x['Verb']==verb]
                assert len(positive)==1 and len(denied)==6
                assert sum(x['Label']=='Unauthorized stop leaves actual encoder active'
                           and x['Verb']==verb and x['Active']==1 for x in source)==6
            else:
                source = routes
                matching = [i for i,x in enumerate(source) if (x.get('Route'),x.get('Verb')) == (route,verb)]
                positive = [i for i in matching if source[i]['Actor']=='a' and source[i]['Status'] in (200,206)]
                denied = [i for i in matching if source[i]['Label']=='Private denial']
                assert positive and denied, (runtime,route,verb)
                for i in positive:
                    negative = {source[j]['Actor'] for j in denied if source[j]['Case']==source[i]['Case']}
                    assert negative == {'anonymous','b','serverkey','forged','retired'}, (route,verb,negative)
            assert all(source[i]['Status'] in (401,403,404) and not source[i]['EntityHeaders']
                       and source[i]['Bytes'] <= 1024 for i in denied)
            result.append(dict(Runtime=runtime,Route=route,Verb=verb,
                               Evidence=filename(runtime,'providers' if stop else 'routes'),
                               OwnerRows=positive,DeniedRows=denied))
    return dict(IndexBase=0,DeclaredPairs=38,CheckedPairs=result)


def source_files():
    files = list(ROOT.glob('*.cs')) + list(ROOT.glob('*.csproj'))
    files += [p for p in (ROOT/'RuntimeAdapters').rglob('*') if p.suffix in ('.cs','.csproj')
              and not {'bin','obj'}.intersection(p.relative_to(ROOT).parts)]
    files += list((ROOT/'Configuration').rglob('*.html')) + list((ROOT/'Configuration').rglob('*.js'))
    files += [ROOT/'YouTubeEmbed.html',ROOT/'thumb.png']
    return {p.relative_to(ROOT).as_posix():p for p in files}


def verify_sources(expected):
    files = source_files()
    assert files.keys() == expected.keys()
    for name,path in files.items():
        assert fingerprint(path)==expected[name], name
    current = subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip()
    subprocess.run(['git','merge-base','--is-ancestor',REVISION,current],cwd=ROOT,check=True)
    assert not subprocess.check_output(['git','diff','--name-only',REVISION,'--',*files],cwd=ROOT)


def record_digests(doc, suite):
    if suite=='derived':
        return [x['SourceResultSHA256'] for x in doc['Runs']]
    return [doc.get('RawSHA256',doc.get('NativeResultSHA256',doc.get('SourceResultSHA256')))]



def check_record_files(runtime, suite, doc):
    """Bind the recorded native binaries and exact harness inputs to this checkout."""
    files = inputs(runtime,suite)
    captures = [run['Evidence'] for run in doc['Runs']] if suite=='derived' else [doc.get('Evidence',doc)]
    assert len(files)==len(captures)
    assert [sha(file) for file in files]==record_digests(doc,suite)
    for file, capture in zip(files,captures):
        for field in ('SourceSHA256','ControlSourceSHA256','FixtureSourceSHA256'):
            for name, digest in capture.get(field,{}).items():
                source = (ROOT/name).resolve(strict=True)
                assert source.is_relative_to(ROOT) and sha(source)==digest, name
        if suite in COMPONENTS:
            test = ROOT/'verification/PersonalYouTubeStore/bin/Release/net8.0'
            assert sha(test/'Emby.YouTubePlugin.dll')==PLUGIN_SHA
            assert sha(test/'PersonalYouTubeVerification.dll')==capture['TestAssemblySHA256']
            continue
        plugin_dir = file.parent/('data/plugins' if runtime=='WINDOWS' else 'plugins')
        assert sha(plugin_dir/'Emby.YouTubePlugin.dll')==PLUGIN_SHA
        assert sha(plugin_dir/'FollowUpBFixture.dll')==FIXTURE_SHA
        if suite in BASE:
            assert capture['CandidateBuild']==read(BUILT)
            assert sha(HERE/'Probe-Transport.py')==capture['HarnessSHA256']
        if suite=='file':
            cleanup = 'native-cleanup.json' if runtime=='WINDOWS' else 'client-cleanup.json'
            assert read(file.parent/cleanup)==doc['NativeCleanup']
        if suite=='recovery':
            assert not doc['Remaining']
            assert sum('Restart' in x for x in capture['Observations'])==6
        if suite=='refresh':
            assert capture['GeneratedSHA256']==read(HERE/filename('LINUX','refresh'))['GeneratedSHA256']
            assert Counter(x['Stage'] for x in capture['Observations']
                           if x['Check']=='Full refresh retires issued derived reference') == {
                               'ChannelChanged':13,'KeyChanged':13,'FinalReady':13}
        if suite=='sources' and runtime!='WINDOWS':
            labels = {row.get('Label') for row in capture['Observations'] if row.get('Pass')}
            assert 'Actual Linux rename replaces the original inode after frozen input' in labels
            assert 'Actual Linux symlink to B at attested A path is denied without B bytes' in labels
        if suite=='ranges':
            assert capture['VerifiedRangeResponses']==364
        if suite=='derived':
            assert capture['Transports']==list(REVOKE) or len(capture['Transports'])==1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument('--create', action='store_true')
    modes.add_argument('--replay', action='store_true')
    args = parser.parse_args()
    if not __debug__:
        raise RuntimeError('Run with Python assertions enabled')
    if args.create or args.replay:
        assert check_candidate()[:2] == (PLUGIN_SHA,FIXTURE_SHA)
    if args.create:
        assert not INDEX.exists()
        manifest = read(BUILT)
        assert manifest['SourceSHA256'].keys() == source_files().keys()
        sources = {name:fingerprint(path) for name,path in source_files().items()}
    else:
        sources = read(INDEX)['ProductionSources']
    verify_sources(sources)
    records = []
    totals = Counter()
    for runtime,suite in suites_to_check():
        path = HERE / filename(runtime,suite)
        if args.create and not path.exists():
            invoke(runtime,suite,inputs(runtime,suite),path)
        doc = read(path)
        assert not SECRET.search(path.read_text(encoding='utf-8-sig')), path.name
        count = inspect(runtime,suite,doc)
        hashes = record_digests(doc,suite)
        assert all(re.fullmatch('[A-F0-9]{64}',value) for value in hashes)
        if args.create or args.replay:
            files = inputs(runtime,suite)
            check_record_files(runtime,suite,doc)
            if args.replay:
                scratch = HERE / ('replay-' + uuid.uuid4().hex + '.json')
                try:
                    invoke(runtime,suite,files,scratch)
                    assert read(scratch)==doc, path.name
                finally:
                    scratch.unlink(missing_ok=True)
        totals[runtime] += count
        records.append(dict(Runtime=runtime,Suite=suite,File=path.name,Observations=count,
                            SHA256=fingerprint(path),RawSHA256=hashes))
    mapping = coverage()
    assert len(mapping['CheckedPairs']) == 114
    if args.create and not ROUTES.exists():
        publish(ROUTES,mapping)
    else:
        assert read(ROUTES)==mapping
    assert len(records)==32
    index = dict(Completed=True,Revision=REVISION,PluginSHA256=PLUGIN_SHA,FixtureSHA256=FIXTURE_SHA,
                 ProductionSources=sources,HashConvention='SHA-256. Text normalized to LF for Git files. Raw captures and DLLs hashed as bytes.',
                 Runtimes=RUNTIMES,Requirements=REQUIREMENTS,RouteMapSHA256=fingerprint(ROUTES),
                 Evidence=records,ObservationsByRuntime=dict(totals),Observations=sum(totals.values()),
                 Verifiers={p.name:fingerprint(p) for p in sorted([HERE/'FinalMatrix.py', HERE/'VerifyContracts.py',
                     HERE/'NativeVersions.py', HERE/'FixturePaths.py',Path(__file__), *[HERE/('Record-'+name+'.py')
                         for name in sorted(set(RECORD.values()))]])})
    index = json.loads(json.dumps(index))
    if args.create:
        publish(INDEX,index)
    else:
        assert read(INDEX)==index
    print('Verified',len(records),'evidence files,',sum(totals.values()),'observations, 38 route/verb pairs per runtime')


if __name__=='__main__':
    main()
