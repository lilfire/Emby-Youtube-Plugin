"""Build a candidate only when its input sources remain stable throughout."""
import argparse, hashlib, json, pathlib, subprocess

root = pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--fixture',action='store_true')
a=p.parse_args()
def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()
def sources():
    paths = list(root.glob('*.cs')) + list(root.glob('*.csproj'))
    paths += [p for p in (root/'RuntimeAdapters').rglob('*')
              if p.suffix in ('.cs', '.csproj') and not {'bin','obj'}.intersection(p.relative_to(root).parts)]
    paths += list((root/'Configuration').rglob('*.html')) + list((root/'Configuration').rglob('*.js'))
    paths += [root/'YouTubeEmbed.html',root/'thumb.png']
    return {str(p.relative_to(root)).replace('\\','/'):digest(p) for p in sorted(paths)}

before = sources()
fixture_paths=list((root/'verification/FollowUp/B/Fixture').glob('*.cs'))+list((root/'verification/FollowUp/B/Fixture').glob('*.csproj'))
fixture_before={str(path.relative_to(root)).replace('\\','/'):digest(path) for path in fixture_paths}
subprocess.run(['dotnet','build','Emby.YouTubePlugin.csproj','-c','Release','--nologo'],cwd=root,check=True)
if a.fixture:
    # Native runners also deploy this fixture. A checkout may contain an old
    # ignored DLL even when FollowUpBFixture itself has just been rebuilt.
    subprocess.run(['dotnet','build','verification/PersonalChannels/PersonalChannels.csproj','-c','Release','--nologo'],cwd=root,check=True)
    subprocess.run(['dotnet','build','verification/FollowUp/B/Fixture/FollowUpBFixture.csproj','-c','Release','--nologo'],cwd=root,check=True)
    assert all(digest(root/path)==value for path,value in fixture_before.items()), 'Fixture source changed during build'
assert sources() == before, 'Source changed during build; do not deploy this candidate'
result = dict(SourceSHA256=before,PluginSHA256=digest(root/'bin/Release/net6.0/Emby.YouTubePlugin.dll'))
if a.fixture:
    result.update(FixtureSourceSHA256=fixture_before,FixtureDLLSHA256=digest(root/'verification/FollowUp/B/Fixture/bin/Release/net6.0/FollowUpBFixture.dll'))
destination=root/'verification/FollowUp/B/bin/candidate-build.json'
destination.parent.mkdir(parents=True,exist_ok=True)
destination.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
print('Stable-source candidate:',result['PluginSHA256'])
