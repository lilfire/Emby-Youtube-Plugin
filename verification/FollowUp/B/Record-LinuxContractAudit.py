"""Compare every explicitly accepted Linux IL variant with its Windows pin."""
import argparse, hashlib, json, pathlib, re

root = pathlib.Path(__file__).resolve().parents[3]
p = argparse.ArgumentParser()
for key in ('windows', 'linux', 'output'):
    p.add_argument('--'+key, type=pathlib.Path, required=True)
a = p.parse_args()
windows = json.loads(a.windows.read_text())
linux = json.loads(a.linux.read_text())
pairs = re.findall(r'"([A-F0-9]{64})" => "([A-F0-9]{64})"',
    (root/'src/Emby/Compatibility/PersonalYouTubeNativeContractHash.cs').read_text())
rows = []
for wh, lh in pairs:
    old = next(x for x in windows if x.get('Hash') == wh)
    new = next(x for x in linux if x.get('Hash') == lh)
    for key in ('Method', 'Parameters', 'MaxStackSize', 'InitLocals', 'Locals', 'Handlers', 'Instructions'):
        assert old[key] == new[key], old['Method']+': '+key
    rows.append(dict(Method=old['Method'], Assembly=old['Assembly'], WindowsILSHA256=wh, LinuxILSHA256=lh,
        ResolvedInstructionsIdentical=True, LocalsAndHandlersIdentical=True,
        ResolvedInstructionsSHA256=hashlib.sha256(json.dumps(old['Instructions']).encode()).hexdigest().upper()))
assert len(rows) == 6
a.output.write_text(json.dumps(dict(EmbyVersion='4.10.1.0',
    Scope='Offline native method comparison; runtime tests recorded separately', Contracts=rows), indent=2)+'\n')
print('Verified six exact Linux variants against Windows resolved IL and exception regions')
