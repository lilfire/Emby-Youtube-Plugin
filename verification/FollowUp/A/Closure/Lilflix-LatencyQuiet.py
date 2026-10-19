"""Read-only host precondition; never claim the disk fault repaired."""
import pathlib,json,subprocess,re,datetime
text=subprocess.check_output(['journalctl','-k','--since','5 minutes ago','--no-pager','-o','cat'],text=True,timeout=5)
ata_errors=sum(1 for line in text.splitlines() if 'ata6' in line and any(k in line.lower() for k in ('exception','failed command','resetting','timeout','serror')))
pressure=pathlib.Path('/proc/pressure/io').read_text()
avg10=float(re.search(r'^some avg10=([0-9.]+)',pressure,re.M)[1])
state=pathlib.Path('/sys/block/md0/md/array_state').read_text().strip()
degraded=int(pathlib.Path('/sys/block/md0/md/degraded').read_text())
print(json.dumps(dict(ReadOnly=True,UTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),ATA6ErrorLinesLastFiveMinutes=ata_errors,IOSomeAvg10Percent=avg10,MD0State=state,MD0Degraded=degraded,QuietPrecondition=ata_errors==0 and avg10<5 and degraded==0,HardwareRepairProven=False)))
