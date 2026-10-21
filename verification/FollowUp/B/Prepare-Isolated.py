"""Copy a stopped local baseline into a new fixture; never modify/delete it."""
import argparse, hashlib, json, pathlib, shutil, subprocess, xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parents[3]
p = argparse.ArgumentParser()
p.add_argument('--baseline', type=pathlib.Path, required=True)
p.add_argument('--destination', type=pathlib.Path, required=True)
p.add_argument('--port', type=int, default=18170)
p.add_argument('--disable-hardware-detection', action='store_true')
a = p.parse_args()
source = a.baseline.resolve(strict=True)
destination = a.destination.resolve()
external = pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve()
assert (destination.is_relative_to(ROOT) or destination.is_relative_to(external)) and not destination.exists(), 'A new task-owned location is required'
for ancestor in (destination, *destination.parents):
    assert not ancestor.is_symlink() and not (hasattr(ancestor, 'is_junction') and ancestor.is_junction()), 'Linked destination ancestor'
assert 1024 <= a.port <= 65534
executable = source / 'server/system/EmbyServer.exe'
assert executable.is_file() and (source/'test-auth.json').is_file()
# No credentials or process command lines are printed.
quoted = str(executable).replace("'", "''")
count = subprocess.check_output(['powershell.exe', '-NoProfile', '-Command',
    "@(Get-Process EmbyServer -ErrorAction SilentlyContinue | Where-Object {$_.Path -eq '"+quoted+"'}).Count"], text=True)
assert int(count.strip()) == 0, 'Baseline must be stopped'
for relative in ('server', 'data/config', 'data/data', 'data/plugins'):
    origin = source/relative
    for path in origin.rglob('*'):
        assert not path.is_symlink() and not (hasattr(path, 'is_junction') and path.is_junction()), 'Linked baseline path'
    shutil.copytree(origin, destination/relative,
        ignore=shutil.ignore_patterns('*.log', 'youtube-personal', 'PersonalChannelsFixture.dll', 'FollowUpBFixture.dll'))
shutil.copyfile(source/'test-auth.json', destination/'test-auth.json')
configuration = destination/'data/config/system.xml'
tree = ET.parse(configuration)
for name, value in {'HttpServerPortNumber':a.port, 'PublicPort':a.port, 'HttpsPortNumber':a.port+1,
                    'PublicHttpsPort':a.port+1, 'EnableUPnP':'false'}.items():
    element = tree.getroot().find(name)
    if element is not None:
        element.text = str(value)
for element in tree.getroot().iter():
    if element.text:
        element.text = element.text.replace(str(source), str(destination))
tree.write(configuration, encoding='utf-8', xml_declaration=True)
if a.disable_hardware_detection:
    # The hidden native task ignores saved triggers. The isolated B fixture
    # reads this marker and verifies its exact Execute no-op patch at boot.
    (destination/'data/data/followup-b-software-only.fixture').write_text('software-only\n', encoding='utf-8')
result = dict(Destination=str(destination), Port=a.port, BaselineReadOnly=True,
              HardwareDetectionStartupDisabled=a.disable_hardware_detection,
              BaselinePluginSHA256=hashlib.sha256((source/'data/plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper(),
              PersonalStateAbsent=not (destination/'data/data/youtube-personal').exists())
(destination/'preparation.json').write_text(json.dumps(result, indent=2)+'\n')
print(json.dumps(result))
