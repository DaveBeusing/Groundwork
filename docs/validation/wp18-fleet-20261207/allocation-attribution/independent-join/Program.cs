using System.Reflection;
using System.Text.Json;
using Microsoft.Diagnostics.Tracing;
var path=@"D:\Codex\worktrees\issue-116-loose-body-fleet\Groundwork\artifacts\loose-body-prototype\c28b334-allocation-events";
const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
var type=Assembly.Load("WP18AllocationTraceDecoder").GetType("ReadWindows")!;
var windows=type.GetMethod("Load",F)!.Invoke(null,new object[]{path,10000000L,1313250763119L,1313397575828L});
var contains=type.GetMethod("Contains",F)!;
bool Hit(int t,long q)=>(bool)contains.Invoke(windows,new object[]{t,q})!;
long start=1313320571793,end=1313320584107;
foreach(var (a,b) in new[]{(1313270093136L,1313270102001L),(start,end)}) Console.WriteLine(JsonSerializer.Serialize(new{endpointCheck=new[]{Hit(13912,a-1),Hit(13912,a),Hit(13912,(a+b)/2),Hit(13912,b),Hit(13912,b+1)},wrongThread=Hit(13913,a)}));
var ranges=(System.Collections.IDictionary)type.GetField("ranges",F)!.GetValue(windows)!;
int checkedRanges=0, endpointFailures=0;
foreach(System.Collections.DictionaryEntry entry in ranges)foreach(var range in (System.Collections.IEnumerable)entry.Value){
 var rt=range.GetType();long a=(long)rt.GetProperty("Start")!.GetValue(range)!,b=(long)rt.GetProperty("End")!.GetValue(range)!;
 checkedRanges++;if(!Hit((int)entry.Key,a)||!Hit((int)entry.Key,b)||!Hit((int)entry.Key,(a+b)/2))endpointFailures++;
}
Console.WriteLine(JsonSerializer.Serialize(new{checkedRanges,endpointFailures}));
var qpcProp=typeof(TraceEvent).GetProperty("TimeStampQPC",F)!;
using var source=new EventPipeEventSource(Path.Combine(path,"profile.48088.nettrace"));
source.Clr.All+=_=>{}; source.Dynamic.All+=_=>{};
new Microsoft.Diagnostics.Tracing.EventPipe.SampleProfilerTraceEventParser(source).All+=_=>{};
long count=0,alloc=0,selected=0,timeIn=0,sampleIn=0;
var threads=new Dictionary<int,long>();var kinds=new Dictionary<string,long>();
long nearestBefore=0,nearestAfter=long.MaxValue;object before=null,after=null;
source.AllEvents+=d=>{
 if(++count>2000000)throw new Exception("bound"); if(d.ProcessID!=48088)return;
 long q=(long)qpcProp.GetValue(d)!;
 bool runtime=d.ProviderName is "Microsoft-Windows-DotNETRuntime" or "Microsoft-Windows-DotNETRuntimeRundown";
 bool isAlloc=runtime && ((d.ProviderName=="Microsoft-Windows-DotNETRuntime" && (int)d.ID is 20 or 32)||d.EventName.Contains("AllocationTick",StringComparison.OrdinalIgnoreCase)||d.EventName.Contains("AllocationSampled",StringComparison.OrdinalIgnoreCase));
 if(d.ProviderName=="Microsoft-DotNETCore-SampleProfiler"&&Hit(d.ThreadID,q))sampleIn++;
 if(!isAlloc)return;
 alloc++;threads[d.ThreadID]=threads.GetValueOrDefault(d.ThreadID)+1;kinds[d.EventName]=kinds.GetValueOrDefault(d.EventName)+1;
 if(Hit(d.ThreadID,q))selected++;if(Hit(13912,q))timeIn++;
 if(d.ThreadID==13912){
  object View()=>new{q,d.ThreadID,d.EventName,payload=d.PayloadNames.Take(16).ToDictionary(n=>n,n=>d.PayloadByName(n)?.ToString())};
  if(q<start&&q>nearestBefore){nearestBefore=q;before=View();}if(q>end&&q<nearestAfter){nearestAfter=q;after=View();}
 }
};
source.Process();Console.WriteLine(JsonSerializer.Serialize(new{count,alloc,selected,timeIn,sampleIn,threads,kinds,nearestBefore=before,nearestAfter=after}));

