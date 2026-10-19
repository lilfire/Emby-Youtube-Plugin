"""Read existing sanitized timings and aggregate scale, without issuing Items."""
import pathlib,json,re,sqlite3,datetime
root=pathlib.Path(TASK_ROOT)
rows=[];http=[]
logfiles=[p for p in (root/'logs').glob('*') if p.is_file() and p.suffix in ('.txt','.log','')]
if (root/'data/youtube-plugin.log').is_file():logfiles.append(root/'data/youtube-plugin.log')
for path in sorted(logfiles,key=lambda p:p.stat().st_mtime)[-3:]:
 with path.open('rb') as f:
  f.seek(max(0,path.stat().st_size-12*1024*1024));text=f.read().decode('utf-8','replace')
 for line in text.splitlines():
  if '/Items?' in line and 'HTTP Response ' in line:
   measured=re.search(r'HTTP Response (\d+).*?Time:\s*([\d.]+)\s*ms',line)
   timestamp=re.match(r'\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}',line)
   if measured and timestamp and timestamp.group()>='2026-10-19 17:19:01':
    http.append(dict(LogLocalTimestamp=timestamp.group(),Status=int(measured.group(1)),Milliseconds=float(measured.group(2)),ParentScoped='ParentId=' in line,Limit12='Limit=12' in line))
  if '[YT] Item-list gate ' not in line:continue
  entry={k:v for k,v in re.findall(r'\b(dto|phase|auth|error|elapsedMs|scanned|denied|scanMs|ordinaryMs|metadataMs|metadataItems|metadataQueryMs|metadataLinkMs|metadataSources|metadataLinkReads)=([A-Za-z0-9_.-]+)',line)}
  stamp=re.match(r'\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}',line)
  if entry and stamp:entry['LogLocalTimestamp']=stamp.group();rows.append(entry)
db=sqlite3.connect('file:'+str(root/'data/library.db')+'?mode=ro',uri=True)
columns={r[1] for r in db.execute('PRAGMA table_info(MediaItems)')}
typecolumn=next((c for c in columns if c.lower() in ('type','itemtype')),None)
counts=dict(db.execute('select "'+typecolumn+'",count(*) from MediaItems group by "'+typecolumn+'"')) if typecolumn else dict(Total=db.execute('select count(*) from MediaItems').fetchone()[0])
db.close()
authority=root/'data/youtube-personal'
sizes={name:(authority/name).stat().st_size for name in ('native-reference-bindings.json','publication-journal.json','private-source-scopes.json') if (authority/name).exists()}
print(json.dumps(dict(ReadOnly=True,AdditionalItemsRequests=0,LogFiles=len(logfiles),SanitizedGateDiagnostics=rows[-35:],ExistingHttpItemsTimings=http[-40:],MediaCounts=counts,AuthorityBytes=sizes,ReadUTC=datetime.datetime.now(datetime.timezone.utc).isoformat())))
