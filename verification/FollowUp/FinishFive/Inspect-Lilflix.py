import json,pathlib,sqlite3,subprocess,time,hashlib,shutil
p=pathlib.Path(TASK_ROOT);base=TASK_BASE
db=sqlite3.connect('file:'+str(p/'data/authentication.db')+'?mode=ro',uri=True)
tokens=[x[0] for x in db.execute('select AccessToken from Tokens_2 where IsActive=1 order by DateLastActivityInt desc limit 50').fetchall()];db.close()
def call(route,t):
 r=subprocess.run(['docker','exec','emby_backup','curl','-sS','--max-time','10','-H','X-Emby-Token: '+t,'-w','\n%{http_code}',base+route],capture_output=True,text=True,timeout=12)
 body,code=r.stdout.rsplit('\n',1);return int(code),json.loads(body) if code=='200' and body else None
rows=[]
for token in tokens:
 code,data=call('YouTubePlugin/PersonalServerStatus',token)
 rows.append(code)
 if code==200:break
status,users=call('Users',token)
count_status,counts=call('Items?Recursive=true&IncludeItemTypes=Person&Limit=0&EnableTotalRecordCount=true',token)
print(json.dumps(dict(PersonInventoryCount=counts.get('TotalRecordCount') if counts else None,ManagementAvailable=status==200,OrdinaryAccounts=sum(not x.get('Policy',{}).get('IsAdministrator') for x in users) if isinstance(users,list) else None,Status=code,TriedStatus=rows,Lists=data.get('Lists') if data else None,WorkerRunning=data.get('WorkerRunning') if data else None,ConfigExists=(p/'plugins/configurations/Emby.YouTubePlugin.xml').exists(),FreeBytes=shutil.disk_usage(p).free,ConfigBytes=int(subprocess.check_output(['du','-sb',str(p)],text=True).split()[0]),NativeAssemblyPaths=subprocess.check_output(['docker','exec','emby_backup','find','/app','-name','MediaBrowser.Controller.dll'],text=True).splitlines())))
