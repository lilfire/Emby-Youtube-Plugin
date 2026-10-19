"""Derive a qualified comparison from immutable successful native observations."""
import pathlib,json,hashlib,statistics,datetime
HERE=pathlib.Path(__file__).resolve().parent
names=('METADATA-SCALE-353-BASELINE.json','METADATA-SCALE-LATENCY-CANDIDATE.json')
evidence=[json.loads((HERE/name).read_text()) for name in names]
for e in evidence:
 assert e['Completed'] and all(o['Pass'] for o in e['Observations'])
 assert e['ArtifactReadback']['Matched'] and all(e['Cleanup'].values())
 assert e['ActualRestartAfterSetup']
assert evidence[0]['PluginSHA256']=='353EDCC71ED3F5590354B496EC3D3AAFD1ED2EE9E043DFD9C151636869B8B984'
assert evidence[1]['PluginSHA256']=='F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A'
for key in ('Image','Platform','NativeSHA256','TestSourceSHA256','Scope'):
 assert evidence[0][key]==evidence[1][key],key+' differs; qualify before comparison'
rows=[]
for name,e in zip(names,evidence):
 warm=[r for r in e['MetadataScaleSamples'] if r['Repeat']>0]
 assert len(warm)==6 and all(r['Status']==200 and r['InventoryBuilds']==0 and r['InventoryHits']>=1 for r in warm)
 rows.append(dict(File=name,SHA256=hashlib.sha256((HERE/name).read_bytes()).hexdigest().upper(),PluginSHA256=e['PluginSHA256'],FixtureSHA256=e['FixtureSHA256'],Controls=len(e['Observations']),WarmItemsMilliseconds=[r['Milliseconds'] for r in warm],WarmItemsMedianMs=statistics.median(r['Milliseconds'] for r in warm),WarmMetadataMedianMs=statistics.median(r['Timings']['DeniedMetadata']['Milliseconds'] for r in warm),WarmMetadataLinkReads=sorted({r['Timings']['MetadataLinkReads']['Count'] for r in warm}),WarmNativeSourceRows=sorted({r['Timings']['MetadataSources']['Count'] for r in warm}),CleanupVerified=True))
assert rows[0]['WarmMetadataLinkReads']==[11300] and rows[1]['WarmMetadataLinkReads']==[3301]
result=dict(Completed=True,GeneratedUTC=datetime.datetime.now(datetime.timezone.utc).isoformat(),Scope='Sequential isolated Linux runs, same native server image and test source, synthetic metadata and policies. Ambient desktop load is not controlled; observed timings are not a production latency guarantee.',Evidence=rows,ObservedWarmMedianReductionPercent=round(100*(1-rows[1]['WarmItemsMedianMs']/rows[0]['WarmItemsMedianMs']),2),ProductionPerformanceClaim=False,CandidateDeployedToLilflix=False)
(HERE/'METADATA-SCALE-COMPARISON.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(result))
