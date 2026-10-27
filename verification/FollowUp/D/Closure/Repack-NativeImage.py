"""Force a fresh snapshot chain using no-op tar padding, preserving all vendor files."""
import argparse, hashlib, json, pathlib, shutil, tarfile
p=argparse.ArgumentParser(); p.add_argument('--source',type=pathlib.Path,required=True); a=p.parse_args()
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
folder=a.source.resolve(strict=True); assert folder.parent==storage and folder.name.startswith('d-linux-image-20261027-')
def digest(path):
    value=hashlib.sha256()
    with path.open('rb') as stream:
        while chunk:=stream.read(1024*1024): value.update(chunk)
    return value.hexdigest()
verified=json.loads((folder/'verified-image.json').read_text()); assert verified['Completed'] and verified['AllRegistryAndDiffDigestsVerified']
original=folder/verified['ConfigDigest'].split(':')[1]; assert 'sha256:'+digest(original)==verified['ConfigDigest']
config=json.loads(original.read_text()); layers=[folder/(str(i)+'.layer.tar') for i in range(verified['LayerCount'])]
assert all('sha256:'+digest(path)==expected for path,expected in zip(layers,config['rootfs']['diff_ids'],strict=True))
padded=folder/'base-fresh-unpack.tar'; assert not padded.exists(); shutil.copyfile(layers[0],padded)
with padded.open('ab') as stream: stream.write(bytes(10240))
assert padded.stat().st_size==layers[0].stat().st_size+10240
with layers[0].open('rb') as old,padded.open('rb') as new:
    while chunk:=old.read(1024*1024): assert new.read(len(chunk))==chunk
    assert new.read()==bytes(10240)
before=config['rootfs']['diff_ids'][0]; config['rootfs']['diff_ids'][0]='sha256:'+digest(padded); layers[0]=padded
data=json.dumps(config,separators=(',',':')).encode(); name=hashlib.sha256(data).hexdigest()+'.json'
config_path=folder/name; assert not config_path.exists(); config_path.write_bytes(data)
tag='codex-emby-d-verified:4.10.1.0'; manifest=folder/'fresh-unpack-manifest.json'; assert not manifest.exists()
manifest.write_text(json.dumps([dict(Config=name,RepoTags=[tag],Layers=[path.name for path in layers])]))
archive=folder/'emby-4.10.1.0-fresh-unpack.tar'; assert not archive.exists()
with tarfile.open(archive,'w') as output:
    output.add(config_path,arcname=name); output.add(manifest,arcname='manifest.json')
    for path in layers: output.add(path,arcname=path.name)
proof=dict(Completed=True,NativeTransportClaim=False,Tag=tag,Archive=str(archive),RegistryIndex=verified['IndexDigest'],
    Change='10240 trailing zero bytes appended to the base tar; all vendor file contents and metadata unchanged',
    OriginalBaseDiffID=before,FreshBaseDiffID=config['rootfs']['diff_ids'][0],ExpectedDiffIDs=config['rootfs']['diff_ids'])
(folder/'fresh-unpack.json').write_text(json.dumps(proof,indent=2)+'\n'); print(json.dumps(proof))
