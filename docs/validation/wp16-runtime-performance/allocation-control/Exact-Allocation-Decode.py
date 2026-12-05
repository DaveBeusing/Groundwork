import json,struct,bisect,hashlib
from pathlib import Path
HEADER='magic version headerBytes recordBytes pid maskLow maskHigh capacity claimed stored dropped uncommitted sizeHrFailures qpcFailures activeTimeout qpcFrequency qpcStart qpcStop initializeSetHr initializeGetHr actualLow actualHigh ignoredAfterStop clean'.split()
def read_dump(path,pid):
 b=Path(path).read_bytes();c=Path(str(path)+'.complete').read_bytes()
 if len(b)<192 or len(c)!=64:raise ValueError('Wrong profiler schema length')
 h=dict(zip(HEADER,struct.unpack_from('<24Q',b)));completion=struct.unpack('<8Q',c)
 if (h['magic'],h['version'],h['headerBytes'],h['recordBytes'],h['pid'],h['maskLow'],h['maskHigh'],h['actualLow'],h['actualHigh'],h['clean'])!=(0x31434F4C4C415747,1,192,48,pid,0x800100,0,0x800100,0,1):raise ValueError('Profiler identity/mask/clean mismatch')
 if any(h[k] for k in ['dropped','uncommitted','sizeHrFailures','qpcFailures','activeTimeout','initializeSetHr','initializeGetHr','ignoredAfterStop']):raise ValueError('Profiler error/drop/ignored flag')
 if h['stored']!=h['claimed'] or h['stored']>h['capacity'] or h['capacity']!=1048576 or len(b)!=192+h['stored']*48 or h['qpcFrequency']<=0 or h['qpcStop']<h['qpcStart']:raise ValueError('Profiler count/time extent mismatch')
 if completion!=(0x31454E4F44415747,1,pid,len(b),h['stored'],h['qpcStart'],h['qpcStop'],1):raise ValueError('Profiler completion differs')
 groups={};boundary=0
 for i,row in enumerate(struct.iter_unpack('<QQQQIiII',memoryview(b)[192:])):
  seq,qpc,cls,size,tid,hr,committed,reserved=row
  if seq!=i or committed!=1 or reserved or hr<0 or not size or not tid or not qpc:raise ValueError('Invalid profiler record')
  if not h['qpcStart']<=qpc<=h['qpcStop']:boundary+=1
  groups.setdefault(tid,[]).append((qpc,(size+7)&~7,cls))
 if boundary:raise ValueError('Profiler callback outside coverage boundary')
 indexed={}
 for tid,rows in groups.items():
  rows.sort();ticks=[x[0] for x in rows];total=[0]
  for x in rows:total.append(total[-1]+x[1])
  indexed[tid]=(ticks,total,rows)
 return h,indexed,hashlib.sha256(b).hexdigest()
def correlate(dump,pid,scopes,frequency):
 h,indexed,digest=read_dump(dump,pid)
 if frequency!=h['qpcFrequency']:raise ValueError('Counter clock differs')
 byThread={}
 for x in scopes:
  if type(x['tid']) is not int or x['tid']<=0 or type(x['start']) is not int or type(x['end']) is not int or x['start']>x['end']:raise ValueError('Invalid scope identity/extent')
  byThread.setdefault(x['tid'],[]).append((x['start'],x['end']))
 for ranges in byThread.values():
  ranges.sort()
  if any(ranges[i][0]<=ranges[i-1][1] for i in range(1,len(ranges))):raise ValueError('Overlapping/touching same-thread scopes')
 result=[]
 for scope in scopes:
  s=scope['start'];e=scope['end'];tid=scope['tid']
  if not h['qpcStart']<s<=e<h['qpcStop']:raise ValueError('Scope outside profiler coverage')
  ticks,total,rows=indexed.get(tid,([], [0], []));a=bisect.bisect_left(ticks,s);b=bisect.bisect_right(ticks,e)
  result.append({**scope,'callbackCount':b-a,'callbackAlignedBytes':total[b]-total[a]})
 return {'header':h,'dumpSha256':digest,'scopes':result}
def validate_calibration(directory,pid):
 d=Path(directory);q=json.loads((d/'scopes.json').read_text());
 if q['pid']!=pid or q['runtime']!='10.0.14' or len(q['rows'])!=400:raise ValueError('Calibration identity')
 z=correlate(d/'alloc.bin',pid,q['rows'],q['qpcFrequency'])
 for i,x in enumerate(z['scopes']):
  if x['index']!=i or x['expected']!=(80 if i&1 else 0) or x['delta']!=x['expected'] or x['callbackAlignedBytes']!=x['expected'] or x['callbackCount']!=(1 if i&1 else 0):raise ValueError('Known allocation calibration mismatch')
 (d/'correlation.json').write_text(json.dumps(z,indent=2));return {'passed':True,'scopes':400,'knownPositive80':200,'idle':200,'dumpSha256':z['dumpSha256']}
def validate_native(directory,pid):
 d=Path(directory);data=(d/'scopes.log').read_bytes();receipt=json.loads((d/'scopes.log.complete').read_text());lines=data.decode().splitlines();header=json.loads(lines[0][len('PROP ALLOCATION TRACE '):]);scopes=[json.loads(l[len('PROP ALLOCATION SCOPE '):]) for l in lines[1:]]
 if header['pid']!=pid or receipt['pid']!=pid or header['version']!=2 or receipt['version']!=2 or header['dropped'] or header['pending'] or header['count']!=len(scopes) or receipt['count']!=len(scopes) or receipt['sha256'].lower()!=hashlib.sha256(data).hexdigest():raise ValueError('Scope completion/identity mismatch')
 if [s['scope'] for s in scopes]!=list(range(len(scopes))):raise ValueError('Scope indices')
 warm=[{'start':s['startQpc'],'end':s['endQpc'],'tid':s['tid'],'sequence':s['sequence'],'delta':s['bytes']} for s in scopes if s['measured'] and 66<=s['sequence']<=2065]
 if len(warm)!=4000:raise ValueError('Not4000warm scopes')
 for seq in range(66,2066):
  if sum(s['sequence']==seq for s in warm)!=2:raise ValueError('Unexpected scopes/sequence')
 z=correlate(d/'alloc.bin',pid,warm,header['qpcFrequency']);z['warmScopes']=4000;z['positiveScopes']=[x for x in z['scopes'] if x['delta']];z['zeroCounterNonzeroCallbacks']=[x for x in z['scopes'] if not x['delta'] and x['callbackCount']];(d/'allocation-correlation.json').write_text(json.dumps(z,indent=2));return z
