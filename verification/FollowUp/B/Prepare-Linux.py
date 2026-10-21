"""Prepare a new B-owned Linux data directory from a stopped fixture."""
import argparse, pathlib, shutil, xml.etree.ElementTree as ET, json, hashlib, subprocess, ipaddress

root=pathlib.Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--baseline',type=pathlib.Path,required=True)
p.add_argument('--destination',type=pathlib.Path,required=True)
a=p.parse_args()
baseline=a.baseline.resolve(strict=True)
destination=a.destination.resolve()
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve()
assert destination.is_relative_to(storage) and not destination.exists()
for ancestor in (destination,*destination.parents):
 assert not ancestor.is_symlink() and not (hasattr(ancestor,'is_junction') and ancestor.is_junction())
for relative in ('config','data'):
 shutil.copytree(baseline/'data'/relative,destination/relative,
  ignore=shutil.ignore_patterns('youtube-personal','personal-channels-fixture*','*.log'))
shutil.copyfile(baseline/'test-auth.json',destination/'test-auth.json')
(destination/'plugins').mkdir()
for source in [root/'bin/Release/net6.0/Emby.YouTubePlugin.dll',
 root/'verification/PersonalChannels/bin/Release/net6.0/PersonalChannelsFixture.dll',
 root/'verification/FollowUp/B/Fixture/bin/Release/net6.0/FollowUpBFixture.dll']:
 shutil.copyfile(source,destination/'plugins'/source.name)
configuration=destination/'config/system.xml'
tree=ET.parse(configuration)
for name,value in dict(HttpServerPortNumber='18170',PublicPort='18170',HttpsPortNumber='18171',PublicHttpsPort='18171',EnableUPnP='false',EnableAutoUpdate='false').items():
 element=tree.getroot().find(name)
 if element is not None:element.text=value
network=json.loads(subprocess.check_output(['docker','network','inspect','bridge'],text=True))[0]['IPAM']['Config'][0]
subnet,gateway=network['Subnet'],network['Gateway']
assert ipaddress.ip_address(gateway) in ipaddress.ip_network(subnet) and ipaddress.ip_address(gateway).is_private
for name,values in {'LocalNetworkSubnets':['127.0.0.0/8',subnet],'RemoteIPFilter':['127.0.0.1',gateway],'LocalNetworkAddresses':[]}.items():
 element=tree.getroot().find(name)
 if element is None:element=ET.SubElement(tree.getroot(),name)
 element.clear()
 for value in values:ET.SubElement(element,'string').text=value
tree.write(configuration,encoding='utf-8',xml_declaration=True)
for path in (destination/'config').rglob('*'):
 if path.is_file() and path.suffix=='.xml':
  data=path.read_text(encoding='utf-8-sig')
  data=data.replace(str(baseline/'data'),'/config').replace(str(baseline),'/fixture')
  path.write_text(data,encoding='utf-8')
proof=dict(Image='emby/embyserver:4.10.1.0',BaselineReadOnly=True,Destination=str(destination),
 PluginSHA256=hashlib.sha256((destination/'plugins/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper())
(destination/'preparation.json').write_text(json.dumps(proof,indent=2)+'\n')
print(json.dumps(proof))
