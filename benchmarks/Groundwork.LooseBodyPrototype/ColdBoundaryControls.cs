using System.Diagnostics;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

// One case per fresh child; no product comparer is touched deliberately to warm a boundary.
internal static class ColdBoundaryControls
{
    internal const int Warmup=256;
    internal const long Budget=256L*1024*1024;
    private static int ran;
    private static readonly JsonSerializerOptions ReportOptions=new(){WriteIndented=true,IncludeFields=true};
    internal readonly record struct GcObservation(int Gen0,int Gen1,int Gen2,GCLatencyMode Mode)
    {
        internal static GcObservation Read()=>new(GC.CollectionCount(0),GC.CollectionCount(1),GC.CollectionCount(2),GCSettings.LatencyMode);
        internal bool SameCounts(in GcObservation other)=>Gen0==other.Gen0&&Gen1==other.Gen1&&Gen2==other.Gen2;
    }
    internal sealed class Result
    {
        internal readonly AllocationSample[] Rows=new AllocationSample[2];
        internal readonly AllocationControlRow[] PrepareRows=new AllocationControlRow[2],PositiveRows=new AllocationControlRow[2];
        internal readonly int[][] ActiveStatuses=[new int[6],new int[6]];
        internal readonly bool[] RetainedAfterObservation=new bool[2];
        internal readonly LooseBodySnapshot[] Before=new LooseBodySnapshot[LooseBodyFleet.Capacity];
        internal readonly VolumePhysicsMeshRegion[] OldRegions=new VolumePhysicsMeshRegion[VolumePhysicsRead.MaximumMeshRegions],NewRegions=new VolumePhysicsMeshRegion[VolumePhysicsRead.MaximumMeshRegions];
        public string Kind="";
        public int Warmed,MeasuredRows,PositiveCount,OldRegionCount,NewRegionCount;
        public bool ExactAdvanceWarmed,ExactProbeWarmed,PositiveRouteWarmed,RegionStarted,RegionEnded,ControlValid,BoundaryExercised,StatesRetained,GeometryEqualByFields;
        public Guid OldCollisionIdentity,NewCollisionIdentity;
        public ulong OldGeneration,NewGeneration,OldRevision,NewRevision;
        public GcObservation BeforeStart,AfterStart,BeforeEnd,AfterEnd;
        public long RegionCallingThreadBytes;
        public int ManagedThreadBefore,ManagedThreadAfter;
        public string? Failure,EndFailure,DisposeFailure;
    }

    internal static int Run(string kind,string output)
    {
        if(kind is not ("failure" or "region"))throw new ArgumentException("Cold-boundary kind must be failure or region.");
        if(Interlocked.Exchange(ref ran,1)!=0)throw new InvalidOperationException("Each cold-boundary case requires a fresh child process.");
        string path=Path.GetFullPath(output);
        if(File.Exists(path))throw new IOException("Fresh cold-boundary output required.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var result=FleetHost.MeasureColdBoundary(kind,deadline.Token);
        var report=new
        {
            schema="wp18-independent-cold-boundary-control-v1",diagnosticOnly=true,kind,
            complete=result.MeasuredRows==2&&!deadline.IsCancellationRequested,result.ControlValid,result.BoundaryExercised,
            cooperativeDeadlineSeconds=80,timedOut=deadline.IsCancellationRequested,fixedProcessWideNoGcBudgetBytes=Budget,
            environment=new {pid=Environment.ProcessId,runtime=RuntimeInformation.FrameworkDescription,architecture=RuntimeInformation.ProcessArchitecture.ToString(),
                stopwatchFrequency=Stopwatch.Frequency,binarySha256=Hash(Assembly.GetExecutingAssembly().Location),voxelsSha256=Hash(typeof(LooseBodyFleet).Assembly.Location)},
            protocol=new {result.Warmed,result.ExactAdvanceWarmed,result.ExactProbeWarmed,result.PositiveRouteWarmed,result.RegionStarted,result.RegionEnded,
                result.BeforeStart,result.AfterStart,result.BeforeEnd,result.AfterEnd,result.RegionCallingThreadBytes,result.ManagedThreadBefore,result.ManagedThreadAfter,
                result.Failure,result.EndFailure,result.DisposeFailure},
            boundary=new {result.OldGeneration,result.NewGeneration,result.OldRevision,result.NewRevision,result.OldCollisionIdentity,result.NewCollisionIdentity,
                result.OldRegionCount,result.NewRegionCount,result.GeometryEqualByFields,result.StatesRetained,
                oldRegions=result.OldRegions.AsSpan(0,result.OldRegionCount).ToArray(),newRegions=result.NewRegions.AsSpan(0,result.NewRegionCount).ToArray()},
            rawSamples=result.Rows.AsSpan(0,result.MeasuredRows).ToArray().Select((sample,index)=>new
            {
                index,sample.Tick,sample.A0,sample.A1,sample.A2,sample.A3,sample.A4,sample.A5,rawReadPrepareBytes=sample.LegacyDelta,callbackBytes=sample.A3-sample.A2,
                sample.FullStepAllocatedBytes,sample.PrepareNanoseconds,sample.QpcBefore,sample.QpcAfter,sample.ManagedThreadBefore,sample.ManagedThreadAfter,sample.OsThreadBefore,sample.OsThreadAfter,
                sample.Gc0Before,sample.Gc1Before,sample.Gc2Before,sample.Gc0After,sample.Gc1After,sample.Gc2After,sample.BoundaryComplete,sample.StepCompleted,
                failureStatistics=kind=="failure"?(LooseBodyFleetStatistics?)sample.Statistics:null,
                proposalPrepared=kind=="region"?(bool?)result.PrepareRows[index].ProposalPrepared:null,
                proposalCanceled=kind=="region"?(bool?)result.PrepareRows[index].ProposalCanceled:null
            }).ToArray(),
            retainedAfterObservation=result.RetainedAfterObservation,
            failureActiveStatusCounts=kind=="failure"?result.ActiveStatuses:null,
            failureStatusOrder=Enum.GetNames<VolumeQueryStatus>(),
            positiveControls=result.PositiveRows.AsSpan(0,result.PositiveCount).ToArray().Select(row=>new {row.Sample,rawBytes=row.Sample.LegacyDelta,callbackBytes=row.Sample.A3-row.Sample.A2}).ToArray(),
            sequence="Fresh child, one case. Warm256 normal steps and the exact diagnostic callback/prepare+cancel routes with default limits before the boundary. Never touch record comparers, new-generation comparisons or the failing-limit route deliberately to prewarm. Fixed no-GC control starts after warmup. Region: publish identical actual geometry with the existing Core/frame owner outside A0..A5, then two Prepare+Cancel probes; cancellation preserves old committed region metadata. Failure: first(1,1) failure commits/adopts, then the same-limit memo hit; raw counter boundaries and last-valid states remain intact. Retained64B positives before/after; EndNoGCRegion always attempted.",
            limitations="No counter subtraction or timing qualification. A first/second difference is evidence for this controlled boundary only; no cause is asserted without observations and attribution. This does not explain historical5976B, R09 or nativeWP16 values. FullHost bytes include Core/publication/assertions outside A0..A5 and remain separate. No product equality implementation is changed."
        };
        File.WriteAllText(path,JsonSerializer.Serialize(report,ReportOptions));
        Console.WriteLine(path);
        return result.ControlValid&&result.BoundaryExercised?0:2;
    }
    private static string Hash(string path)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    internal static bool ValidSample(in AllocationSample row)=>row.BoundaryComplete&&row.StepCompleted&&row.QpcBefore<row.QpcAfter&&
        row.ManagedThreadBefore==row.ManagedThreadAfter&&row.OsThreadBefore==row.OsThreadAfter&&
        row.Gc0Before==row.Gc0After&&row.Gc1Before==row.Gc1After&&row.Gc2Before==row.Gc2After;
    internal static bool SameRegionsByFields(Result result)
    {
        if(result.OldRegionCount!=result.NewRegionCount)return false;
        for(int i=0;i<result.OldRegionCount;i++)
        {
            var a=result.OldRegions[i];var b=result.NewRegions[i];
            if(a.Origin.X!=b.Origin.X||a.Origin.Y!=b.Origin.Y||a.Origin.Z!=b.Origin.Z||a.LodMask!=b.LodMask||a.TriangleCount!=b.TriangleCount||
                !Same(a.Minimum,b.Minimum)||!Same(a.Maximum,b.Maximum)||a.Fingerprint.A!=b.Fingerprint.A||a.Fingerprint.B!=b.Fingerprint.B||
                a.Fingerprint.C!=b.Fingerprint.C||a.Fingerprint.D!=b.Fingerprint.D)return false;
        }
        return true;
    }
    internal static bool SameStatesByBits(LooseBodySnapshot[] before,LooseBodySnapshot[] after)
    {
        for(int i=0;i<before.Length;i++)
        {
            var a=before[i];var b=after[i];
            if(a.Id.Slot!=b.Id.Slot||a.Id.Generation!=b.Id.Generation||!Same(a.State.Position,b.State.Position)||!Same(a.State.Velocity,b.State.Velocity)||
                !Same(a.State.AngularVelocity,b.State.AngularVelocity)||a.State.RestTicks!=b.State.RestTicks||
                BitConverter.SingleToInt32Bits(a.State.Orientation.X)!=BitConverter.SingleToInt32Bits(b.State.Orientation.X)||
                BitConverter.SingleToInt32Bits(a.State.Orientation.Y)!=BitConverter.SingleToInt32Bits(b.State.Orientation.Y)||
                BitConverter.SingleToInt32Bits(a.State.Orientation.Z)!=BitConverter.SingleToInt32Bits(b.State.Orientation.Z)||
                BitConverter.SingleToInt32Bits(a.State.Orientation.W)!=BitConverter.SingleToInt32Bits(b.State.Orientation.W))return false;
        }
        return true;
    }
    private static bool Same(PlanetVector a,PlanetVector b)=>BitConverter.DoubleToInt64Bits(a.X)==BitConverter.DoubleToInt64Bits(b.X)&&
        BitConverter.DoubleToInt64Bits(a.Y)==BitConverter.DoubleToInt64Bits(b.Y)&&BitConverter.DoubleToInt64Bits(a.Z)==BitConverter.DoubleToInt64Bits(b.Z);
}

internal sealed partial class FleetHost
{
    internal static ColdBoundaryControls.Result MeasureColdBoundary(string kind,CancellationToken cancellation)
    {
        var result=new ColdBoundaryControls.Result{Kind=kind};
        var positiveReferences=new byte[]?[2];
        FleetHost? host=null;
        Exception? failure=null,endFailure=null,disposeFailure=null;
        long regionCounter=0;
        try
        {
            host=new FleetHost("mixed-lod-slope-wall");
            for(;result.Warmed<ColdBoundaryControls.Warmup;result.Warmed++){cancellation.ThrowIfCancellationRequested();host.Advance();}
            var warmSample=default(AllocationSample);host.AdvanceAllocationDiagnostic(ref warmSample);result.ExactAdvanceWarmed=true;
            var warmProbe=default(AllocationControlRow);host.ObserveAllocationControl(AllocationControlArm.Prepare,ref warmProbe,out _);result.ExactProbeWarmed=true;
            var warmPositive=default(AllocationControlRow);host.ObserveAllocationControl(AllocationControlArm.RetainedByteArray,ref warmPositive,out var warmReference);result.PositiveRouteWarmed=true;GC.KeepAlive(warmReference);
            Array.Copy(host.Snapshot,result.Before,host.Snapshot.Length);
            GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,blocking:true,compacting:false);GC.WaitForPendingFinalizers();GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,blocking:true,compacting:false);
            cancellation.ThrowIfCancellationRequested();
            result.BeforeStart=ColdBoundaryControls.GcObservation.Read();
            result.RegionStarted=GC.TryStartNoGCRegion(ColdBoundaryControls.Budget,disallowFullBlockingGC:true);
            if(!result.RegionStarted)throw new InvalidOperationException("Fixed cold-boundary no-GC budget unavailable.");
            result.AfterStart=ColdBoundaryControls.GcObservation.Read();result.ManagedThreadBefore=Environment.CurrentManagedThreadId;regionCounter=GC.GetAllocatedBytesForCurrentThread();
            host.ObserveAllocationControl(AllocationControlArm.RetainedByteArray,ref result.PositiveRows[0],out positiveReferences[0]);result.PositiveCount=1;
            if(kind=="region")host.PublishColdBoundaryGeometry(result,cancellation);
            for(int i=0;i<2;i++)
            {
                cancellation.ThrowIfCancellationRequested();
                long before=GC.GetAllocatedBytesForCurrentThread();
                try
                {
                    if(kind=="failure")host.AdvanceAllocationDiagnostic(ref result.Rows[i],new VolumeQueryLimits(1,1));
                    else
                    {
                        host.ObserveAllocationControl(AllocationControlArm.Prepare,ref result.PrepareRows[i],out _);
                        result.Rows[i]=result.PrepareRows[i].Sample;
                    }
                }
                finally{result.Rows[i].FullStepAllocatedBytes=GC.GetAllocatedBytesForCurrentThread()-before;result.MeasuredRows=i+1;}
                if(kind=="region") Check(host.Fleet.CopySnapshot(host.Fleet.Publication,host.Snapshot,out int count)&&count==host.Snapshot.Length,"Refresh actual committed state after canceled probe.");
                result.RetainedAfterObservation[i]=ColdBoundaryControls.SameStatesByBits(result.Before,host.Snapshot);
                if(kind=="failure")Array.Copy(host.ActiveStatusCounts,result.ActiveStatuses[i],host.ActiveStatusCounts.Length);
            }
            // These field/bit checks happen only AFTER both observations; they do not warm the boundary.
            result.StatesRetained=ColdBoundaryControls.SameStatesByBits(result.Before,host.Snapshot);
            if(kind=="region")
                result.GeometryEqualByFields=ColdBoundaryControls.SameRegionsByFields(result);
            host.ObserveAllocationControl(AllocationControlArm.RetainedByteArray,ref result.PositiveRows[1],out positiveReferences[1]);result.PositiveCount=2;
        }
        catch(Exception ex){failure=ex;}
        finally
        {
            if(host is not null)
            {
                try{host.Dispose();}catch(Exception ex){disposeFailure=ex;}
            }
            if(result.RegionStarted)
            {
                result.ManagedThreadAfter=Environment.CurrentManagedThreadId;
                result.RegionCallingThreadBytes=GC.GetAllocatedBytesForCurrentThread()-regionCounter;
                result.BeforeEnd=ColdBoundaryControls.GcObservation.Read();
                try{GC.EndNoGCRegion();result.RegionEnded=true;}catch(Exception ex){endFailure=ex;}
            }
            result.AfterEnd=ColdBoundaryControls.GcObservation.Read();
            GC.KeepAlive(positiveReferences);
        }
        result.Failure=failure?.ToString();result.EndFailure=endFailure?.ToString();result.DisposeFailure=disposeFailure?.ToString();
        bool positives=result.PositiveCount==2;
        for(int i=0;i<result.PositiveCount;i++)positives&=ColdBoundaryControls.ValidSample(result.PositiveRows[i].Sample)&&result.PositiveRows[i].Sample.LegacyDelta==64&&result.PositiveRows[i].Sample.A3-result.PositiveRows[i].Sample.A2==64;
        bool samples=result.MeasuredRows==2;
        for(int i=0;i<result.MeasuredRows;i++)samples&=ColdBoundaryControls.ValidSample(result.Rows[i]);
        result.ControlValid=result.Warmed==ColdBoundaryControls.Warmup&&result.ExactAdvanceWarmed&&result.ExactProbeWarmed&&result.PositiveRouteWarmed&&
            result.RegionStarted&&result.RegionEnded&&result.AfterStart.Mode==GCLatencyMode.NoGCRegion&&result.BeforeEnd.Mode==GCLatencyMode.NoGCRegion&&result.AfterEnd.Mode!=GCLatencyMode.NoGCRegion&&
            result.AfterStart.SameCounts(result.BeforeEnd)&&result.ManagedThreadBefore==result.ManagedThreadAfter&&
            result.RegionCallingThreadBytes>=0&&result.RegionCallingThreadBytes<=ColdBoundaryControls.Budget&&positives&&samples&&failure is null&&endFailure is null&&disposeFailure is null&&!cancellation.IsCancellationRequested;
        if(kind=="failure")
        {
            var first=result.Rows[0].Statistics;var second=result.Rows[1].Statistics;
            result.BoundaryExercised=result.StatesRetained&&result.RetainedAfterObservation[0]&&result.RetainedAfterObservation[1]&&
                result.ActiveStatuses[0][(int)VolumeQueryStatus.BudgetExceeded]==128&&result.ActiveStatuses[1][(int)VolumeQueryStatus.BudgetExceeded]==128&&
                first.HeldBodies==128&&first.CachedHolds==0&&first.ExecutedSweeps>=128&&
                second.HeldBodies==128&&second.CachedHolds==128&&second.ExecutedSweeps==0;
        }
        else result.BoundaryExercised=result.StatesRetained&&result.GeometryEqualByFields&&result.OldCollisionIdentity!=result.NewCollisionIdentity&&result.OldGeneration!=result.NewGeneration&&
            result.PrepareRows[0].ProposalPrepared&&result.PrepareRows[0].ProposalCanceled&&result.PrepareRows[1].ProposalPrepared&&result.PrepareRows[1].ProposalCanceled;
        return result;
    }

    private void PublishColdBoundaryGeometry(ColdBoundaryControls.Result result,CancellationToken cancellation)
    {
        var oldFrame=frame??throw new InvalidOperationException("Cold-boundary old frame unavailable.");
        var old=((VolumeWorldRoot)World.Publication.Committed.Read().Root).Generation;
        result.OldGeneration=old.Id;result.OldCollisionIdentity=old.CollisionIdentity;result.OldRevision=old.TargetRevision;
        Check(old.Artifacts is not null&&old.Artifacts.CollisionMetadata.Length<=result.OldRegions.Length,"Cold-boundary old metadata.");
        result.OldRegionCount=old.Artifacts!.CollisionMetadata.Length;
        for(int i=0;i<result.OldRegionCount;i++)result.OldRegions[i]=old.Artifacts.CollisionMetadata[i].Region;
        frame=null;
        try
        {
            var selection=VolumeStreamingSelection.Select(Descriptor,new(0,0,32),new(-1,0,0));
            var unit=new VolumeResources(VolumeStreamingCoordinator.RequiredCpuBytes(selection,10_000_000),100,20,100,1,1,1,selection.Requests.Length,1);
            Terrain.ChangeView(Terrain.View.Frame,Terrain.View.RendererEpoch);Check(Terrain.ConfirmMask(Terrain.View),"Cold-boundary mask.");
            Check(Terrain.TryStage(VolumeWorkClass.Movement,selection,result.OldRevision,result.OldRevision+1,10_000_000,unit,new Source("mixed-lod-slope-wall"),out var replacement)==VolumeAdmission.Accepted&&replacement is not null,"Cold-boundary replacement admission.");
            using(replacement)
            {
                Check(replacement!.Execute(cancellation),"Cold-boundary replacement execute.");
                var cut=Seal(tick,BarrierKind.CommitResults); // Existing BeginTick is already open.
                var prepared=Terrain.TryPreparePublication(replacement.Generation,cut,[])??throw new InvalidOperationException("Cold-boundary terrain prepare.");
                var outcome=World.Publication.Finalization.TryFinalize(prepared);Check(outcome.Status==BarrierStatus.Committed,"Cold-boundary terrain commit.");Observer(outcome.Stamp!.Value);
                frame=Terrain.TryRegisterFrame(replacement.Generation,Terrain.View,checked(oldFrame.Frame+1))??throw new InvalidOperationException("Cold-boundary current frame.");
            }
            Check(Terrain.AcknowledgeFrame(frame),"Cold-boundary acknowledge.");Begin();
            var current=((VolumeWorldRoot)World.Publication.Committed.Read().Root).Generation;
            result.NewGeneration=current.Id;result.NewCollisionIdentity=current.CollisionIdentity;result.NewRevision=current.TargetRevision;
            Check(current.Artifacts is not null&&current.Artifacts.CollisionMetadata.Length<=result.NewRegions.Length,"Cold-boundary new metadata.");
            result.NewRegionCount=current.Artifacts!.CollisionMetadata.Length;
            for(int i=0;i<result.NewRegionCount;i++)result.NewRegions[i]=current.Artifacts.CollisionMetadata[i].Region;
        }
        finally{oldFrame.Dispose();}
    }
}
