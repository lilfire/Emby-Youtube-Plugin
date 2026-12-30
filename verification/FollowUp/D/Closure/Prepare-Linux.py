"""Prepare fresh D-owned Linux data; private originals live on Linux tmpfs."""
import argparse, hashlib, ipaddress, json, pathlib, shutil, subprocess, xml.etree.ElementTree as ET
from docker_control import command as docker_command
from NativeVersions import IMAGES, LINUXSERVER_4103, version_for_image
from FixturePaths import owned

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser()
p.add_argument('--baseline', type=pathlib.Path, required=True)
p.add_argument('--destination', type=pathlib.Path, required=True)
p.add_argument('--image',choices=tuple(IMAGES),default='emby/embyserver:4.10.1.0')
a = p.parse_args(); baseline = a.baseline.resolve(strict=True); destination = a.destination.resolve()
assert (destination.is_relative_to(root/'verification/FollowUp/D/Closure/bin')
    or owned(destination,'d-closure-linux-derived-preview-')) and not destination.exists()
for ancestor in destination.parents:
    assert not ancestor.is_symlink() and not (hasattr(ancestor, 'is_junction') and ancestor.is_junction())
for name in ('config', 'data'):
    shutil.copytree(baseline/'data'/name, destination/name,
        ignore=shutil.ignore_patterns('youtube-personal', 'personal-channels-fixture*', '*.log'))
shutil.copyfile(baseline/'test-auth.json', destination/'test-auth.json')
(destination/'plugins').mkdir()
plugins = ['bin/Release/net6.0/Emby.YouTubePlugin.dll',
           'verification/FollowUp/D/Closure/Fixture/bin/Release/net6.0/FollowUpBFixture.dll']
if a.image != LINUXSERVER_4103:
    # The synthetic test channel registers two synthetic URLs with no playable
    # streams. They break native DLNA Search before the actual device checks.
    plugins.append('verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll')
for path in plugins:
    shutil.copyfile(root/path, destination/'plugins'/pathlib.Path(path).name)
(destination/'data/followup-b-software-only.fixture').write_text('software-only\n')
(destination/'data/youtube-personal').mkdir(parents=True)
network = json.loads(subprocess.check_output(docker_command(['network','inspect','bridge']), text=True,timeout=20))[0]['IPAM']['Config'][0]
subnet, gateway = network['Subnet'], network['Gateway']
assert ipaddress.ip_address(gateway).is_private and ipaddress.ip_address(gateway) in ipaddress.ip_network(subnet)
path = destination/'config/system.xml'; tree = ET.parse(path)
for name, value in dict(HttpServerPortNumber='18180', PublicPort='18180', HttpsPortNumber='18181',
    PublicHttpsPort='18181', EnableUPnP='false', EnableAutoUpdate='false').items():
    element = tree.getroot().find(name)
    if element is not None: element.text = value
for name, values in {'LocalNetworkSubnets':['127.0.0.0/8', subnet],
    'RemoteIPFilter':['127.0.0.1', gateway], 'LocalNetworkAddresses':[]}.items():
    element = tree.getroot().find(name)
    if element is None: element = ET.SubElement(tree.getroot(), name)
    element.clear()
    for value in values: ET.SubElement(element, 'string').text = value
tree.write(path, encoding='utf-8', xml_declaration=True)
for path in (destination/'config').rglob('*.xml'):
    data = path.read_text(encoding='utf-8-sig').replace(str(baseline/'data'), '/config').replace(str(baseline), '/fixture')
    path.write_text(data, encoding='utf-8')
proof = dict(Image=a.image, EmbyVersion=version_for_image(a.image), PrivateOriginalsFilesystem='Linux tmpfs; terminal private state exported before stop; no crash-durability claim',
    BaselineReadOnly=True, PluginSHA256=hashlib.sha256((destination/'plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper())
(destination/'preparation.json').write_text(json.dumps(proof, indent=2)+'\n')
print('Prepared fresh D Linux fixture; private originals require owned tmpfs.')
