"""Launch a named isolated D suite without changing the candidate in between."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
from FixturePaths import ROOT
from NativeVersions import OLD_IMAGE

HERE = Path(__file__).resolve().parent
PLUGIN = ROOT/'bin/Release/net6.0/Emby.YouTubePlugin.dll'
FIXTURE = HERE/'Fixture/bin/Release/net6.0/FollowUpBFixture.dll'
BUILT = ROOT/'verification/FollowUp/B/bin/candidate-build.json'
RUNTIMES = {'WINDOWS':('Windows','4.10.1.0'), 'LINUX':('Linux','4.10.1.0'),
            'LINUX-4100040':('Linux','4.10.0.40')}
BASE = ('routes','clients','providers','providerio','ranges','sources')
SUPPLEMENT = ('file','owner','recovery','refresh','pressure','derived')
REVOKE = ('dynamic','universal','adaptive','legacy')
COMPONENTS = ('admission','store')
RECORD = dict(routes='Matrix',clients='Matrix',providers='Matrix',providerio='Matrix',
              sources='HlsEvidence',ranges='RangeEvidence',file='FileRouteEvidence',
              recovery='NativeRaceEvidence',refresh='RefreshEvidence',owner='OwnerWaitEvidence',
              pressure='BackpressureEvidence',derived='DerivedEvidence',
              admission='LeaseComponent',store='StoreRegression')
RAW = {**{k:'transport-baseline.json' for k in BASE},'file':'file-route.json',
       'recovery':'native-races.json','refresh':'refresh-runtime.json','owner':'owner-wait.json',
       'pressure':'backpressure.json','derived':'derived-backpressure.json'}


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def suites(runtime):
    return BASE if runtime=='LINUX-4100040' else BASE+SUPPLEMENT


def plan(runtime, suite, number):
    assert suite in suites(runtime) and 10<=number<=95
    side,_ = RUNTIMES[runtime]
    windows = side=='Windows'
    old = runtime=='LINUX-4100040'
    tag = suite+('old' if old else '')+str(number)
    base = ROOT/'bin/d'
    prefix='d-closure-verbs-20261027-' if windows else 'd-closure-linux-derived-20261027-'
    folder=base/(prefix+tag)
    def command(name,*arguments):
        return ['powershell.exe','-NoLogo','-NonInteractive','-File',str(HERE/('Run-'+name+'.ps1')),*arguments]
    if suite in BASE:
        options = ['-Matrix',suite]
        if suite=='ranges': options=['-RangeMatrix']
        if suite=='sources':
            options=(['-SourceBoundaries'] if windows else [])+['-HlsChain','-OtherHls','-MetadataTransports']
        if old: options.extend(['-Image',OLD_IMAGE])
        yield folder,command(side,'-Suffix',tag,*options)
    elif suite=='owner':
        if windows:
            folder=HERE/'bin'/('win-ownerwait-'+str(number))
            yield folder,command('OwnerWait','-Fixture',str(folder.relative_to(ROOT)))
        else:
            yield HERE/'bin'/('linux-source-'+tag),command('LinuxWait','-Suffix',tag)
    elif suite=='refresh':
        if windows:
            folder=HERE/'bin'/('win-refresh-'+str(number))
            yield folder,command('Refresh','-Fixture',str(folder.relative_to(ROOT)),'-Derived')
        else: yield folder,command('LinuxRefresh','-Suffix',tag,'-Derived')
    elif suite=='recovery':
        yield folder,command('NativeRecovery','-Platform',side,'-Suffix',tag,'-ExtendedIO')
    elif suite=='pressure':
        folder=(base/('d-closure-pressure-20261027-'+str(number)) if windows else HERE/'bin'/('linux-source-'+tag))
        yield folder,command(side+'Backpressure','-Suffix',str(number) if windows else tag,'-LoadSeconds','300')
    elif suite=='file':
        if windows: folder=base/('d-closure-file-20261027-'+str(number))
        yield folder,command(side+'FileRoute','-Suffix',str(number) if windows else tag,
                             '-ShortNames' if windows else '-Loopback')
    elif suite=='derived':
        for offset,mode in enumerate(('',*REVOKE)):
            suffix = str(number+offset)
            folder = base/('d-closure-derived-20261027-'+suffix if windows else prefix+'derived'+suffix)
            args = ['-Transport',mode,'-RevokeOnly'] if mode else []
            yield folder,command(side+'Derived','-Suffix',suffix if windows else 'derived'+suffix,*args)


def check_candidate():
    manifest = read(BUILT)
    assert sha(PLUGIN)==manifest['PluginSHA256']
    assert all(sha(ROOT/name)==digest for name,digest in manifest['SourceSHA256'].items())
    return sha(PLUGIN),sha(FIXTURE),sha(BUILT)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('runtime',choices=RUNTIMES)
    parser.add_argument('--number',type=int,required=True)
    parser.add_argument('--only',choices=BASE+SUPPLEMENT,nargs='+')
    parser.add_argument('--skip-completed',action='store_true')
    args=parser.parse_args()
    assert __debug__ and os.name=='nt'
    pin=check_candidate()
    for suite in (args.only or suites(args.runtime)):
        for folder,cmd in plan(args.runtime,suite,args.number):
            raw=folder/RAW[suite]
            assert check_candidate()==pin
            if folder.exists():
                if not args.skip_completed or not raw.is_file():
                    raise FileExistsError('Preserve previous run: '+str(folder))
            else:
                print('Starting',args.runtime,suite,folder.name,flush=True)
                subprocess.run(cmd,cwd=ROOT,check=True)
            observation=read(raw)
            expected,version=RUNTIMES[args.runtime]
            assert observation['Completed'] and observation['Platform']==expected and observation['EmbyVersion']==version
            assert observation.get('PluginSHA256',observation.get('InstalledPluginSHA256'))==pin[0]
            assert observation.get('FixtureSHA256',observation.get('TestFixtureDLLSHA256'))==pin[1]
            cleanup=(read(folder/('native-cleanup.json' if expected=='Windows' else 'client-cleanup.json'))
                     if suite=='file' else observation['NativeCleanup'])
            assert cleanup['ServerStopped'] and all(cleanup.values())
            assert check_candidate()==pin
            print('Completed',args.runtime,suite,folder.name,flush=True)


if __name__=='__main__':
    main()
