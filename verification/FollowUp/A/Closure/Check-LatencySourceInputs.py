"""Compare review workspace and frozen candidate inputs without building."""
import pathlib,hashlib,json,subprocess
HERE=pathlib.Path(__file__).resolve().parent;ROOT=HERE.parents[3]
WORK=pathlib.Path('C:/git/.codex-worktrees/emby-A-latency-20261019')
paths=[pathlib.Path(p) for p in subprocess.check_output(['rg','--files','-g','*.cs','-g','!verification/**','-g','!bin/**','-g','!obj/**'],cwd=WORK,text=True).splitlines()]
paths.extend([pathlib.Path('Emby.YouTubePlugin.csproj'),pathlib.Path('Configuration/Player/YouTubeEmbed.html'),pathlib.Path('thumb.png')])
for pattern in ('*.html','*.js','guide/*.png'):paths.extend(p.relative_to(WORK) for p in (WORK/'Configuration').glob(pattern))
rows={str(p).replace('\\','/'):hashlib.sha256((WORK/p).read_bytes()).hexdigest().upper() for p in sorted(set(paths))}
different=[p for p in rows if not (ROOT/p).exists() or hashlib.sha256((ROOT/p).read_bytes()).hexdigest().upper()!=rows[p]]
result=dict(CandidateSHA256=hashlib.sha256((WORK/'bin/Release/net6.0/Emby.YouTubePlugin.dll').read_bytes()).hexdigest().upper(),Worktree=str(WORK),ProductionInputs=rows,SharedWorkspaceDifferences=different,ExpectedPendingIntegration=['src/Emby/Discovery/PersonalYouTubeItemListGate.cs','src/Emby/Native/PersonalYouTubeNativeAccess.cs'])
(HERE/'LATENCY-SOURCE-INPUTS.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(dict(Inputs=len(rows),Differences=different,CandidateSHA256=result['CandidateSHA256'])))
assert set(different)<=set(result['ExpectedPendingIntegration']),'Unrelated production inputs differ; inspect before integration'
