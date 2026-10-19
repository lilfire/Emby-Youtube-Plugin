"""Read-only backup progress; no logs, process arguments or credentials."""
import pathlib,json,datetime,subprocess
work=pathlib.Path('/tmp/emby-youtube-A-latency-deploy-20261019')
assert (work/'purpose').read_text()=='emby-youtube-A-latency-reviewed-deployment'
state=json.loads((work/'state.json').read_text())
archive=pathlib.Path(state['BackupDirectory'])/'config.tar'
identity=json.loads(subprocess.check_output(['docker','inspect','emby_backup']))[0]
print(json.dumps(dict(ReadOnly=True,Stage=state['Stage'],ArchiveBytes=archive.stat().st_size if archive.exists() else 0,ServerRunning=identity['State']['Running'],ReadUTC=datetime.datetime.now(datetime.timezone.utc).isoformat())))
