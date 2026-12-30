"""Compare pinned native builds without granting runtime support from byte hashes alone."""
import argparse, hashlib, json, pathlib, re, subprocess

root = pathlib.Path(__file__).resolve().parents[4]
p = argparse.ArgumentParser()
p.add_argument('--baseline', type=pathlib.Path, required=True)
p.add_argument('--candidate', type=pathlib.Path, required=True)
p.add_argument('--reference-revision', required=True)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args()
assert not a.output.exists(), 'Preserve previous audit'
baseline = json.loads(a.baseline.read_text(encoding='utf-8-sig'))
candidate = json.loads(a.candidate.read_text(encoding='utf-8-sig'))

def sha(path): return hashlib.sha256(path.read_bytes()).hexdigest().upper()
def methods(rows): return {(r['Assembly'], r['Method']): r for r in rows if 'Method' in r}
def types(rows): return {(r['Assembly'], r['Type']): r for r in rows if 'Type' in r and 'Method' not in r}

current, other = methods(baseline), methods(candidate)
current_types, other_types = types(baseline), types(candidate)
files = subprocess.check_output(['git', '-C', str(root), 'ls-tree', '-r', '--name-only', a.reference_revision], text=True).splitlines()
# A previous candidate's raw IL tokens are not production expectations.
# A token sequence can match a *different* baseline method, so feeding the
# generated table back in would expand the allowlist on every regeneration.
sources = [name for name in files if '/' not in name and name.endswith('.cs')
           and not name.startswith('PersonalYouTubeNativeContractAliases')]
expected = set()
for name in sources:
    content = subprocess.check_output(['git', '-C', str(root), 'show', a.reference_revision+':'+name]).decode('utf-8-sig')
    expected.update(re.findall(r'"([0-9A-F]{64})"', content))

shared = current.keys() & other.keys()
fields = ('Instructions', 'Locals', 'ExceptionHandlers')
resolved = {key for key in shared if all(current[key][field] == other[key][field] for field in fields)}
selected = sorted(key for key in current if current[key]['Hash'] in expected)
contracts, missing, different, shapes = [], [], [], []
for key in selected:
    if key not in other:
        missing.append(dict(Assembly=key[0], Method=key[1])); continue
    if key not in resolved:
        different.append(dict(Assembly=key[0], Method=key[1])); continue
    type_key = (key[0], current[key]['Type'])
    old_type, new_type = other_types.get(type_key), current_types.get(type_key)
    equal_shape = old_type is not None and new_type is not None and all(
        old_type.get(field) == new_type.get(field) for field in ('Base', 'Attributes', 'Properties', 'Fields'))
    if not equal_shape:
        shapes.append(dict(Assembly=key[0], Type=type_key[1])); continue
    contracts.append(dict(Assembly=key[0], Method=key[1], BaselineSHA256=current[key]['Hash'],
        CandidateSHA256=other[key]['Hash'], SameResolvedInstructions=True, SameLocals=True,
        SameExceptionRegions=True, SameDeclaredTypeShape=True))

system = a.candidate.resolve().parent/'system'
assemblies = {name: sha(system/name) for name in sorted({row['Assembly'] for row in candidate})}
result = dict(Completed=True, RuntimeSupportGranted=False, BaselineAuditSHA256=sha(a.baseline), CandidateAuditSHA256=sha(a.candidate),
    ProductionReferenceRevision=subprocess.check_output(['git', '-C', str(root), 'rev-parse', a.reference_revision], text=True).strip(),
    BaselineMethods=len(current), CandidateMethods=len(other), SharedSignatures=len(shared),
    SameILHashes=sum(current[key]['Hash'] == other[key]['Hash'] for key in shared), SameResolvedContracts=len(resolved),
    SelectedProductionContracts=len(selected), VerifiedProductionContracts=len(contracts), MissingContracts=missing,
    DifferentProductionContracts=different, DifferentTypeShapes=shapes, Contracts=contracts, CandidateAssemblySHA256=assemblies,
    OtherChangedMethods=[dict(Assembly=k[0], Method=k[1]) for k in sorted(shared-resolved)],
    Limitations=['This is an offline method/type-shape comparison, not native request/transport evidence.',
        'Direct instruction equality does not prove transitive or virtual-dispatch equivalence.',
        'Different nonselected methods and request behavior require review and actual runtime regression.',
        'Any runtime alias must be bound to the exact assembly and complete method signature; a global hash union is insufficient.'])
a.output.parent.mkdir(parents=True, exist_ok=True)
a.output.write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
print('Compared',len(shared),'native signatures; verified',len(contracts),'of',len(selected),'selected production contracts; runtime support not granted.')
