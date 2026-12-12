using System.Numerics;
using System.Runtime.CompilerServices;
var mode=args.Single();
var v=new Vector3(1,2,3);var a=new Original(v,7);var b=new Original(v,7);var c=new Typed(v,7);var d=new Typed(v,7);
if(mode=="warm") GC.KeepAlive(Compare(a,b));
if(mode=="uintwarm") GC.KeepAlive(EqualityComparer<uint>.Default.Equals(1,1));
if(mode=="vectorwarm") GC.KeepAlive(EqualityComparer<Vector3>.Default.Equals(v,v));
long start=GC.GetAllocatedBytesForCurrentThread();
bool equal=mode switch {"original" or "warm" or "uintwarm" or "vectorwarm"=>Compare(a,b),"typed"=>CompareTyped(c,d),"control"=>a.Payload==b.Payload,_=>throw new ArgumentException()};
long end=GC.GetAllocatedBytesForCurrentThread();
Console.WriteLine($"mode={mode}; runtime={Environment.Version}; bytes={end-start}; equal={equal}; pid={Environment.ProcessId}");
[MethodImpl(MethodImplOptions.NoInlining)] static bool Compare(Original a,Original b)=>a==b;
[MethodImpl(MethodImplOptions.NoInlining)] static bool CompareTyped(Typed a,Typed b)=>a==b;
readonly record struct Original(Vector3 Offset,uint Payload);
readonly record struct Typed(Vector3 Offset,uint Payload)
{
 public bool Equals(Typed other)=>Offset.Equals(other.Offset)&&Payload==other.Payload;
 public override int GetHashCode()=>unchecked(Offset.GetHashCode()*-1521134295+Payload.GetHashCode());
}