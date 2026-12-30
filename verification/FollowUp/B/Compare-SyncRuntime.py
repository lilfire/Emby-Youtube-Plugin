"""Compare the complete disassembled native Sync bodies, including EH and locals."""
import argparse, hashlib, json, pathlib
HERE = pathlib.Path(__file__).resolve().parent
p = argparse.ArgumentParser()
p.add_argument('windows', type=pathlib.Path)
p.add_argument('linux', type=pathlib.Path)
p.add_argument('--output', type=pathlib.Path, required=True)
a = p.parse_args()
def read(path):
    rows = json.loads(path.read_text(encoding='utf-8-sig'))
    return {row['Method']:row for row in rows if row.get('Assembly') == 'Emby.Server.Sync.dll' and 'Method' in row}
def normalized(instruction): return instruction.replace('\r\n', '\n')
x, y = read(a.windows), read(a.linux)
assert x and set(x) == set(y), 'Native Sync signatures differ'
different = []
for name, row in x.items():
    other = y[name]
    keys = ('Parameters', 'MaxStackSize', 'InitLocals', 'Locals', 'Handlers')
    if any(row[key] != other[key] for key in keys) or list(map(normalized, row['Instructions'])) != list(map(normalized, other['Instructions'])):
        different.append(name)
result = dict(Completed=not different, Scope='Native Sync IL/signatures/locals/exception handlers; SQL literal CRLF normalized only. Runtime integration remains required.',
    Methods=len(x), Differences=different, RawILHashDifferences=sum(row['Hash'] != y[name]['Hash'] for name,row in x.items()),
    Inputs={str(path):hashlib.sha256(path.read_bytes()).hexdigest().upper() for path in (a.windows, a.linux)})
a.output.write_text(json.dumps(result, indent=2)+'\n')
print(json.dumps({key:result[key] for key in ('Completed','Methods','Differences','RawILHashDifferences')}))
assert result['Completed']
