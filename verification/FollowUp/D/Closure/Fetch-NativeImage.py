"""Fetch the pinned public image via the host when Docker's pull transport fails.

Check every registry digest, unpack layers without filesystem extraction, then
produce a standard docker-load archive. No registry credentials are persisted.
"""
import argparse, gzip, hashlib, json, pathlib, shutil, tarfile, urllib.request

p=argparse.ArgumentParser(); p.add_argument('--destination',type=pathlib.Path,required=True); a=p.parse_args()
storage=pathlib.Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve(strict=True)
dest=a.destination.resolve(); assert dest.parent==storage and dest.name.startswith('d-linux-image-20261027-') and not dest.exists()
for ancestor in dest.parents: assert not ancestor.is_symlink() and not (hasattr(ancestor,'is_junction') and ancestor.is_junction())
dest.mkdir()
registry='https://registry-1.docker.io/v2/emby/embyserver/'
with urllib.request.urlopen('https://auth.docker.io/token?service=registry.docker.io&scope=repository:emby/embyserver:pull',timeout=30) as response:
    token=json.load(response)['token']
class Redirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self,request,*args):
        redirected=super().redirect_request(request,*args)
        if redirected: redirected.remove_header('Authorization')
        return redirected
opener=urllib.request.build_opener(Redirect())
accept=', '.join(['application/vnd.oci.image.index.v1+json','application/vnd.docker.distribution.manifest.list.v2+json',
    'application/vnd.oci.image.manifest.v1+json','application/vnd.docker.distribution.manifest.v2+json'])
def manifest(reference):
    with opener.open(urllib.request.Request(registry+'manifests/'+reference,headers={'Authorization':'Bearer '+token,'Accept':accept}),timeout=30) as response:
        data=response.read(); expected=response.headers['Docker-Content-Digest']
    actual='sha256:'+hashlib.sha256(data).hexdigest(); assert actual==expected
    if reference.startswith('sha256:'): assert actual==reference
    return json.loads(data),actual
index,index_digest=manifest('4.10.1.0')
if 'manifests' in index:
    matches=[row for row in index['manifests'] if row.get('platform',{}).get('os')=='linux' and row['platform'].get('architecture')=='amd64']
    assert len(matches)==1; image,image_digest=manifest(matches[0]['digest'])
else: image,image_digest=index,index_digest
def blob(descriptor):
    algorithm,digest=descriptor['digest'].split(':'); assert algorithm=='sha256' and len(digest)==64
    path=dest/digest; hasher=hashlib.sha256(); size=0
    with opener.open(urllib.request.Request(registry+'blobs/'+descriptor['digest'],headers={'Authorization':'Bearer '+token}),timeout=120) as response,path.open('xb') as output:
        while data:=response.read(1024*1024): output.write(data); hasher.update(data); size+=len(data)
    assert size==descriptor['size'] and hasher.hexdigest()==digest
    return path
config_path=blob(image['config']); config=json.loads(config_path.read_text())
assert config['os']=='linux' and config['architecture']=='amd64'
layers=[]
for number,descriptor in enumerate(image['layers']):
    compressed=blob(descriptor); layer=dest/(str(number)+'.layer.tar')
    with compressed.open('rb') as source:
        magic=source.read(2)
    if magic==b'\x1f\x8b':
        with gzip.open(compressed,'rb') as source,layer.open('xb') as output: shutil.copyfileobj(source,output)
    else: shutil.copyfile(compressed,layer)
    hasher=hashlib.sha256()
    with layer.open('rb') as source:
        while data:=source.read(1024*1024): hasher.update(data)
    assert 'sha256:'+hasher.hexdigest()==config['rootfs']['diff_ids'][number]
    layers.append(layer)
    print(json.dumps(dict(VerifiedLayer=number+1,Total=len(image['layers']),Bytes=layer.stat().st_size)),flush=True)
archive=dest/'emby-4.10.1.0-amd64.tar'; config_name=config_path.name+'.json'
manifest_path=dest/'manifest.json'
manifest_path.write_text(json.dumps([dict(Config=config_name,RepoTags=['emby/embyserver:4.10.1.0'],Layers=[layer.name for layer in layers])]))
with tarfile.open(archive,'w') as output:
    output.add(config_path,arcname=config_name); output.add(manifest_path,arcname='manifest.json')
    for layer in layers: output.add(layer,arcname=layer.name)
proof=dict(Completed=True,Image='emby/embyserver:4.10.1.0',IndexDigest=index_digest,ManifestDigest=image_digest,
    ConfigDigest=image['config']['digest'],Archive=str(archive),LayerCount=len(layers),AllRegistryAndDiffDigestsVerified=True)
(dest/'verified-image.json').write_text(json.dumps(proof,indent=2)+'\n'); print(json.dumps(proof))
