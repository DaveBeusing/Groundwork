using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Jobs;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

internal static class BatchExperiment
{
    private static readonly JsonSerializerOptions Options=new() { WriteIndented=true,IncludeFields=true };
    internal static int Run(string mode,string output)
    {
        string path=Path.GetFullPath(output);
        if(File.Exists(path)) throw new IOException("Fresh batch evidence output required");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var arms=new List<object>(); bool complete=true;
        try
        {
            if(mode=="--batch-bootstrap-census") arms.Add(Census());
            else if(mode is "--batch-proof" or "--batch-sequence-proof")
            {
                int ticks=mode=="--batch-proof"?64:10_000;
                foreach(string scenario in new[]{"mixed-lod-plane","mixed-lod-slope-wall"})
                {
                    var serial=Sequence(scenario,false,ticks); arms.Add(serial);
                    var parallel=Sequence(scenario,true,ticks); arms.Add(parallel);
                    complete &= serial.Released && parallel.Released && serial.Completed==ticks && parallel.Completed==ticks &&
                        serial.Failure is null && parallel.Failure is null && serial.Prefixes.AsSpan().SequenceEqual(parallel.Prefixes) &&
                        parallel.ActualDispatches==ticks && parallel.ActualTwoLanes;
                }
                if(mode=="--batch-proof")
                {
                    foreach(bool postReturn in new[]{false,true})
                    {
                        using var proofHost=new FleetHost("mixed-lod-plane",enableBatchExperiment:true);
                        var proof=proofHost.ProveOuterReadFailureGuard(postReturn);
                        arms.Add(proof); complete &= proof.Passed;
                    }
                }
            }
            else
            {
                bool positive=mode=="--batch-allocation-positive-control";
                foreach(string scenario in positive?new[]{"mixed-lod-plane"}:new[]{"mixed-lod-plane","mixed-lod-slope-wall"})
                foreach(bool batch in positive?new[]{true}:new[]{false,true})
                {
                    var arm=Control(scenario,batch,positive,positive?2:10_000); arms.Add(arm);
                    if(positive)
                    {
                        var tailOnly=Control(scenario,true,true,2,true); arms.Add(tailOnly);
                        complete &= tailOnly.Released && tailOnly.Failure is null && tailOnly.PositiveControlDetected;
                    }
                    complete &= arm.Released && arm.Failure is null && arm.Completed==arm.Rows.Length &&
                        (!batch || arm.ActualTwoLanes && arm.ActualDispatches>=arm.Completed) &&
                        (positive?arm.PositiveControlDetected:arm.AllThreadZeroHeap);
                }
            }
        }
        catch(Exception error) { complete=false; arms.Add(new {failure=DescribeFailure(error,"experiment-failed")}); }
        JsonSerializer.Serialize(file,new {schema="wp18-explicit-two-lane-experiment-v1",mode,complete,arms,
            defaultSerialUnchanged=true,featureReservedIncrementBytes=372_800,
            qualification="NOT QUALIFIED: isolated opt-in experiment; timing, actual stack/initialization census and physical peak require independent evidence",
            limitations="No serial fallback is credited as parallel. Sequence hashing is separate from controls. Raw worker intervals include idle/read-finally/completion tail; missing counters fail. Caller and worker counters are never subtracted. Admission reservation is not actual-memory proof. No native/runtime/package gate changed."},Options);
        Console.WriteLine(path); return complete?0:2;
    }

    private sealed class SequenceArm(string scenario,bool batch,int ticks)
    {
        public string Scenario=scenario;
        public bool Batch=batch,Released,ActualTwoLanes;
        public int Completed;
        public long ActualDispatches;
        public byte[] Prefixes=new byte[32*ticks];
        public FailureRecord? Failure,CleanupFailure;
    }
    private static SequenceArm Sequence(string scenario,bool batch,int ticks)
    {
        var arm=new SequenceArm(scenario,batch,ticks); FleetHost? host=null;
        try
        {
            host=new(scenario,originalContact:true,enableBatchExperiment:batch);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256); FleetVerificationHash.Begin(hash);
            for(int i=0;i<ticks;i++)
            {
                var stats=host.Advance();
                FleetVerificationHash.AppendTick(hash,i,stats,host.Snapshot);
                FleetHost.Check(hash.TryGetCurrentHash(arm.Prefixes.AsSpan(i*32,32),out int written) && written==32,"Complete canonical prefix");
                arm.Completed++;
            }
            arm.ActualDispatches=host.BatchDispatches;
            arm.ActualTwoLanes=!batch || ValidLanes(host.BatchLaneObservation(0),host.BatchLaneObservation(1));
        }
        catch(Exception error) { arm.Failure=DescribeFailure(error,"execution-failed"); }
        finally
        {
            if(host is not null)
                try { host.Dispose(); arm.Released=true; }
                catch(Exception error) { arm.CleanupFailure=DescribeFailure(error,"cleanup-incomplete"); }
        }
        return arm;
    }

    private struct ControlRow
    {
        public int Tick,Held,ActiveChanges;
        public double FullNanoseconds,PrepareNanoseconds;
        public long PrepareBytes,DispatchJoinTicks;
        public SynchronousLaneObservation First,Second;
    }
    private sealed class ControlArm(string scenario,bool batch,bool positive,int ticks)
    {
        public string Scenario=scenario;
        public bool Batch=batch,AllocationPositiveControl=positive,TailOnlyPositiveControl,Released,ActualTwoLanes,AllThreadZeroHeap,PositiveControlDetected;
        public int Completed;
        public long OwnerLoopBytes,ActualDispatches;
        public ControlRow[] Rows=new ControlRow[ticks];
        public SynchronousLaneObservation FirstFinal,SecondFinal;
        public double P95Nanoseconds,P99Nanoseconds;
        public string Timing="UNAVAILABLE";
        public FailureRecord? Failure,CleanupFailure;
    }
    private static ControlArm Control(string scenario,bool batch,bool positive,int ticks,bool tailOnly=false)
    {
        var arm=new ControlArm(scenario,batch,positive,ticks) { TailOnlyPositiveControl=tailOnly }; FleetHost? host=null;
        try
        {
            host=new(scenario,originalContact:true,enableBatchExperiment:batch,batchAllocationPositiveControl:positive,batchTailOnlyPositiveControl:tailOnly);
            for(int i=0;i<256;i++) host.Advance();
            long before=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<ticks;i++)
            {
                long start=Stopwatch.GetTimestamp(); var stats=host.Advance();
                ref var row=ref arm.Rows[i]; row.Tick=i;
                row.FullNanoseconds=Stopwatch.GetElapsedTime(start).TotalNanoseconds;
                row.PrepareNanoseconds=host.PrepareNanoseconds; row.PrepareBytes=host.PrepareAllocatedBytes;
                row.Held=stats.HeldBodies; row.ActiveChanges=host.SuccessfulActiveStateChanges;
                if(batch)
                {
                    row.First=host.BatchLaneObservation(0); row.Second=host.BatchLaneObservation(1);
                    row.DispatchJoinTicks=host.LastBatchDispatchJoinTicks;
                }
                arm.Completed++;
            }
            arm.OwnerLoopBytes=GC.GetAllocatedBytesForCurrentThread()-before;
            arm.ActualDispatches=host.BatchDispatches;
            if(batch)
            {
                arm.ActualTwoLanes=arm.Rows.All(r=>ValidLanes(r.First,r.Second));
                host.StopBatchExperiment();
                arm.FirstFinal=host.BatchLaneObservation(0); arm.SecondFinal=host.BatchLaneObservation(1);
            }
            bool functional=arm.Rows.All(r=>r.Held==0 && r.ActiveChanges==128);
            bool ownerZero=arm.OwnerLoopBytes==0 && arm.Rows.All(r=>r.PrepareBytes==0);
            bool workersZero=!batch || arm.ActualTwoLanes && arm.Rows.All(r=>r.First.AllocatedBytes==0 && r.Second.AllocatedBytes==0) &&
                arm.FirstFinal.TailObserved && arm.SecondFinal.TailObserved && arm.FirstFinal.FinalRawWarmTail==0 && arm.SecondFinal.FinalRawWarmTail==0;
            arm.AllThreadZeroHeap=functional && ownerZero && workersZero;
            arm.PositiveControlDetected=positive && functional && arm.OwnerLoopBytes>0 && arm.Rows.All(r=>r.PrepareBytes>0 &&
                ValidLanes(r.First,r.Second) && r.First.AllocatedBytes>0 && r.Second.AllocatedBytes>0) &&
                arm.FirstFinal.TailObserved && arm.SecondFinal.TailObserved;
            var ordered=arm.Rows.Select(r=>r.FullNanoseconds).Order().ToArray();
            arm.P95Nanoseconds=ordered[(int)Math.Ceiling(.95*ticks)-1]; arm.P99Nanoseconds=ordered[(int)Math.Ceiling(.99*ticks)-1];
            arm.Timing=positive?"NOT APPLICABLE: deliberate allocation control":arm.P95Nanoseconds<=1_000_000 && arm.P99Nanoseconds<=2_000_000?"PASSED CONTROL ONLY":"NO-GO";
        }
        catch(Exception error) { arm.Failure=DescribeFailure(error,"execution-failed"); }
        finally
        {
            if(host is not null)
                try { host.Dispose(); arm.Released=true; }
                catch(Exception error) { arm.CleanupFailure=DescribeFailure(error,"cleanup-incomplete"); }
        }
        return arm;
    }
    private static bool ValidLanes(SynchronousLaneObservation a,SynchronousLaneObservation b)
        => a.ManagedThreadId>0 && b.ManagedThreadId>0 && a.ManagedThreadId!=b.ManagedThreadId &&
            a.ManagedThreadId!=Environment.CurrentManagedThreadId && b.ManagedThreadId!=Environment.CurrentManagedThreadId &&
            a.OsThreadId!=0 && b.OsThreadId!=0 && a.OsThreadId!=b.OsThreadId;

    // Never serialize exception Message/ToString/Data or attacker-controlled type names.
    // Original kernel causes remain owned by Jobs fault evidence, not this exported report.
    private sealed record FailureRecord(string Code,string Category,bool ExceptionDetailsOmitted=true,
        bool DetailsMissing=true,bool Truncated=false);
    private static FailureRecord DescribeFailure(Exception error,string code)=>new(code,error switch
    {
        OperationCanceledException=>"cancellation",
        ArgumentException=>"argument",
        InvalidOperationException=>"invalid-operation",
        IOException=>"io",
        AggregateException=>"aggregate",
        _=>"other",
    });

    private static object Census()
    {
        long before=GC.GetTotalAllocatedBytes(true); FleetHost? host=null;
        long allocated=0,privateBytes=0,workingSet=0; bool released=false;
        try
        {
            host=new("mixed-lod-plane",enableBatchExperiment:true);
            allocated=GC.GetTotalAllocatedBytes(true)-before;
            using var process=Process.GetCurrentProcess(); process.Refresh(); privateBytes=process.PrivateMemorySize64; workingSet=process.WorkingSet64;
        }
        finally { if(host is not null) { host.Dispose(); released=true; } }
        return new {rawWholeHostInitializationAllocatedBytes=allocated,privateBytes,workingSet,released,
            frozenInputBytes=19_488,frozenOutputBytes=17_440,adapterCap=4_096,coreCap=4_096,jobsBootstrapCap=32_768,
            workerCommittedStackScratchCapEach=131_072,ownerAdditionalCap=32_768,
            actualInitializationCategoryCensus="BLOCKED: raw whole-host allocation is not retained feature backing",
            actualCommittedStackAndPhysicalPeak="BLOCKED: independent committed stack/native-handle/CLR worker and overlap census required",
            status="UNVERIFIED"};
    }
}