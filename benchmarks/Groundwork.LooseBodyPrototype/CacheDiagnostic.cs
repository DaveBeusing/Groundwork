using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

// Read-only bounded classification of actual recorded StepBody sweeps. Never supplies
// geometry, a proposal, a cache entry, or a publication/admission decision.
internal static class CacheDiagnostic
{
    internal const int WarmupTicks=256, MeasuredTicks=1024, MaximumRows=2*MeasuredTicks;
    internal const int MaximumSummaryNodes=65536;
    private static readonly JsonSerializerOptions Options=new()
    { WriteIndented=true,IncludeFields=true,NumberHandling=JsonNumberHandling.AllowNamedFloatingPointLiterals };
    internal struct QueryRow
    {
        public ulong Tick,Generation;
        public Guid CollisionIdentity;
        public BarrierStamp Stamp;
        public LooseBodyId Body;
        public int Sweep,IterationCount,ActualSuccessfulActiveStateChanges;
        public HoldSweepTrace Recorded;
        public VolumeQueryLimits Limits;
        public CollisionVector LocalA,LocalB,Displacement;
        public double CellSizeMeters,Radius,Speed,FirstAdvance;
        public bool RuntimeCollectorAttempted;
        public VolumeCollision.LeafRangeCollectionStatus? ProbeStatus;
        public int PublishedLeafCount;
    }
    internal struct MeshSummary
    {
        public int Mesh,Triangles,Nodes,MetadataTriangles,RootFirst,RootCount,RootEscape;
        public bool MetadataValid,MetadataIdentityMatches,HierarchyPresent;
        public LatticeCoordinate MeshOrigin,MetadataOrigin;
        public byte MeshLodMask,MetadataLodMask;
        public CollisionVector MeshOffset,RootMinimum,RootMaximum;
        public int InvalidBoundsDomainNodes,FirstInvalidBoundsDomainNode;
    }
    internal sealed class ScenarioResult
    {
        internal readonly QueryRow[] Rows=new QueryRow[MaximumRows];
        internal readonly MeshSummary[] Meshes=new MeshSummary[VolumePhysicsRead.MaximumMeshRegions];
        internal readonly List<string> Errors=[];
        internal int Warmed,Advanced,Count,MeshCount;
        internal bool Frozen,Overflow;
        internal object? FrozenOriginal,FrozenAcceleratedReplay,FrozenExhaustiveReplay;
    }

    internal static int Run(string output)
    {
        string path=Path.GetFullPath(output);
        if(File.Exists(path)) throw new IOException("Fresh cache diagnostic output required.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Reflection metadata is prepared before any diagnostic lease is acquired.
        var generationField=typeof(VolumeStreamingLease).GetField("_generation",BindingFlags.Instance|BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Diagnostic generation binding unavailable.");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var reports=new List<object>(2);
        bool complete=true;
        foreach(string scenario in new[] {"mixed-lod-plane","mixed-lod-slope-wall"})
        {
            if(deadline.IsCancellationRequested) { complete=false; break; }
            var result=FleetHost.MeasureCacheScenario(scenario,generationField,deadline.Token);
            complete&=result.Warmed==WarmupTicks && result.Advanced==MeasuredTicks && result.Errors.Count==0 && !result.Frozen && !result.Overflow;
            // Formatting and reason names are produced only after every diagnostic lease exits.
            var rows=result.Rows.AsSpan(0,result.Count).ToArray();
            reports.Add(new
            {
                scenario,warmupTicks=result.Warmed,advancedTicks=result.Advanced,rows=result.Count,
                traceSelection="One selected actual active StepBody per tick, rotating through all128 stable active IDs eight times over1024 ticks; not all bodies within one tick or universal cache statistics.",
                result.Frozen,result.Overflow,errors=result.Errors,
                runtimeAttemptedReasonCounts=rows.Where(r=>r.RuntimeCollectorAttempted).GroupBy(r=>r.ProbeStatus)
                    .Select(g=>new {reason=g.Key?.ToString(),count=g.Count()}).ToArray(),
                runtimeCollectorNotAttempted=rows.Count(r=>!r.RuntimeCollectorAttempted),
                rawQueries=rows.Select(r=>new
                {
                    r.Tick,r.Generation,r.CollisionIdentity,r.Stamp,r.Body,r.Sweep,r.IterationCount,r.ActualSuccessfulActiveStateChanges,
                    r.Recorded,r.Limits,r.LocalA,r.LocalB,r.Displacement,r.CellSizeMeters,r.Radius,r.Speed,r.FirstAdvance,
                    r.RuntimeCollectorAttempted,probeReason=r.ProbeStatus?.ToString(),r.PublishedLeafCount,
                    inputBits=new {a=Bits(r.Recorded.Body.A),b=Bits(r.Recorded.Body.B),displacement=Bits(r.Recorded.Displacement),
                        radius=BitConverter.DoubleToInt64Bits(r.Recorded.Body.Radius),cell=BitConverter.DoubleToInt64Bits(r.CellSizeMeters)},
                    localBits=new {a=Bits(r.LocalA.Planet),b=Bits(r.LocalB.Planet),displacement=Bits(r.Displacement.Planet),
                        radius=BitConverter.DoubleToInt64Bits(r.Radius),speed=BitConverter.DoubleToInt64Bits(r.Speed)}
                }).ToArray(),
                meshSummary=result.Meshes.AsSpan(0,result.MeshCount).ToArray(),
                frozenOriginal=result.FrozenOriginal,frozenAcceleratedReplay=result.FrozenAcceleratedReplay,frozenExhaustiveReplay=result.FrozenExhaustiveReplay
            });
            if(result.Frozen) { complete=false; break; }
        }
        complete&=reports.Count==2 && !deadline.IsCancellationRequested;
        var report=new
        {
            schema="wp18-actual-sweep-leaf-cache-diagnostic-v1",diagnosticOnly=true,complete,coherentCacheEnabled=false,
            cooperativeDeadlineSeconds=80,timedOut=deadline.IsCancellationRequested,
            collectorCapacity=16,maximumProbeRowsPerScenario=MaximumRows,maximumSummaryNodesPerScenario=MaximumSummaryNodes,
            reports,
            method="The original runtime bool wrapper and diagnostic invoke the same status-returning collector. A row is probed only when its original traced first advancement reached a second iteration under the point-axis query-local-cache gate, with coherent reuse explicitly disabled for this path ablation. This is not a trace of the new default coherent path. Inputs come from recorded live sphere sweeps; Local/cell/displacement/radius/speed arithmetic matches Sweep. Each probe uses the exact identity-matched immutable generation retained by a separate post-Advance lease, which exits before another Core barrier.",
            limitations="Additional tracing and collector probes perturb execution. No timing/allocation/qualification claim. No new geometry query, index, observer authority, admission, proposal or publication. Rotating one-body samples do not classify every body query in every tick. A frozen actual failure stops capture and retains original/replay evidence. Runtime counters, contact thresholds, query budgets and16-leaf/1024-node limits remain unchanged."
        };
        File.WriteAllText(path,JsonSerializer.Serialize(report,Options));
        Console.WriteLine(path);
        return complete?0:2;
    }

    internal static object ExportTrace(LooseBodyHoldTrace trace) => new
    {
        trace.Tick,trace.Body,trace.CollisionIdentity,trace.Stamp,trace.Terrain,trace.Input,trace.Settings,trace.Limits,trace.Result,
        trace.CellSizeMeters,trace.Frozen,trace.Overflow,
        sweeps=trace.Sweeps.AsSpan(0,trace.SweepCount).ToArray(),iterations=trace.Iterations.AsSpan(0,trace.IterationCount).ToArray()
    };
    private static long[] Bits(PlanetVector v) => [BitConverter.DoubleToInt64Bits(v.X),BitConverter.DoubleToInt64Bits(v.Y),BitConverter.DoubleToInt64Bits(v.Z)];
}

internal sealed partial class FleetHost
{
    internal static CacheDiagnostic.ScenarioResult MeasureCacheScenario(string scenario,FieldInfo generationField,CancellationToken cancellation)
    {
        var result=new CacheDiagnostic.ScenarioResult();
        var trace=new LooseBodyHoldTrace(); // Replay backing is required if a real failure freezes capture.
        Span<VolumeCollision.LeafRangeRef> leafScratch=stackalloc VolumeCollision.LeafRangeRef[16];
        FleetHost? host=null;
        Guid capturedGeneration=Guid.Empty;
        try
        {
            host=new FleetHost(scenario, enableCoherentCache:false);
            for(;result.Warmed<CacheDiagnostic.WarmupTicks;result.Warmed++)
            { cancellation.ThrowIfCancellationRequested(); host.Advance(); }
            Span<int> activeSlots=stackalloc int[LooseBodyFleet.MaximumActive];
            int activeCount=0;
            foreach(var body in host.Snapshot)
                if(!body.State.Sleeping) { Check(activeCount<activeSlots.Length,"Active trace selector capacity."); activeSlots[activeCount++]=body.Id.Slot; }
            Check(activeCount==LooseBodyFleet.MaximumActive,"Active trace selector population.");
            host.Fleet.HoldTrace=trace;
            for(;result.Advanced<CacheDiagnostic.MeasuredTicks;)
            {
                cancellation.ThrowIfCancellationRequested();
                // No prior trace may masquerade as this tick if a future route executes no body.
                trace.SweepCount=trace.IterationCount=0;
                trace.TargetSlot=activeSlots[result.Advanced%activeCount];
                trace.Tick=host.tick;
                host.Advance(); result.Advanced++;
                Check(trace.SweepCount is >0 and <=2 && trace.Body.Slot==trace.TargetSlot,"No selected actual sweep trace captured.");
                Check(host.Fleet.Statistics.HeldBodies==0,"Actual held bodies prevent crediting this diagnostic route.");
                // The following lease is acquired AFTER Advance and released BEFORE the next
                // Advance/borrow-drain/Core publication. Only value copies survive this scope.
                using(var lease=host.Terrain.TryRead())
                {
                    Check(lease is not null,"Cache diagnostic terrain lease.");
                    var generation=(VolumeGeneration)(generationField.GetValue(lease!)
                        ?? throw new InvalidOperationException("Diagnostic generation binding unavailable."));
                    Check(trace.CollisionIdentity!=Guid.Empty && trace.CollisionIdentity==generation.CollisionIdentity &&
                        trace.Terrain.Generation==generation.Id,"Trace and leased collision generation must match.");
                    if(capturedGeneration==Guid.Empty)
                    {
                        capturedGeneration=generation.CollisionIdentity;
                        CaptureCacheMeshSummaries(generation,result);
                    }
                    Check(capturedGeneration==generation.CollisionIdentity,"Cache diagnostic does not span changed generations.");
                    for(int sweep=0;sweep<trace.SweepCount;sweep++)
                    {
                        Check(result.Count<result.Rows.Length,"Cache diagnostic fixed row capacity.");
                        ref var row=ref result.Rows[result.Count++];
                        row.Tick=trace.Tick; row.Generation=generation.Id; row.CollisionIdentity=trace.CollisionIdentity;
                        row.Stamp=trace.Stamp; row.Body=trace.Body; row.Sweep=sweep; row.Recorded=trace.Sweeps[sweep]; row.Limits=trace.Limits;
                        row.ActualSuccessfulActiveStateChanges=host.SuccessfulActiveStateChanges;
                        row.LocalA=VolumeCollision.Local(generation,row.Recorded.Body.A);
                        row.LocalB=VolumeCollision.Local(generation,row.Recorded.Body.B);
                        row.CellSizeMeters=generation.Selection.Descriptor.CellSizeMeters;
                        // No endA/endB override is present in the recorded sphere query.
                        row.Displacement=new CollisionVector(row.Recorded.Displacement)/row.CellSizeMeters;
                        row.Radius=row.Recorded.Body.Radius/row.CellSizeMeters;
                        row.Speed=Math.Max(row.Displacement.Length,row.Displacement.Length);
                        bool firstAdvance=false,nextIteration=false;
                        for(int i=0;i<trace.IterationCount;i++)
                        {
                            ref readonly var iteration=ref trace.Iterations[i];
                            if(iteration.Sweep!=sweep) continue;
                            row.IterationCount++;
                            if(iteration.Iteration==0)
                            {
                                row.FirstAdvance=iteration.Advance;
                                firstAdvance=iteration.ReturnReason=="Advance" && iteration.Advance>1e-12 &&
                                    iteration.Fraction+iteration.Advance<=1;
                            }
                            if(iteration.Iteration==1) nextIteration=true;
                        }
                        row.RuntimeCollectorAttempted=!trace.Overflow && trace.Limits.Iterations>1 && firstAdvance && nextIteration &&
                            row.LocalA.X==row.LocalB.X && row.LocalA.Y==row.LocalB.Y && row.LocalA.Z==row.LocalB.Z;
                        if(row.RuntimeCollectorAttempted)
                            row.ProbeStatus=VolumeCollision.CollectLeafRanges(generation,row.LocalA,row.LocalB,
                                row.Displacement,row.Displacement,row.Radius,1e-4,row.Speed,leafScratch,out row.PublishedLeafCount);
                    }
                }
                if(trace.Frozen)
                {
                    result.Frozen=true;
                    // Export only after lease disposal. No next Advance overwrites the trace.
                    result.FrozenOriginal=CacheDiagnostic.ExportTrace(trace);
                    result.FrozenAcceleratedReplay=CacheDiagnostic.ExportTrace(trace.AcceleratedReplay!);
                    result.FrozenExhaustiveReplay=CacheDiagnostic.ExportTrace(trace.ExhaustiveReplay!);
                    break;
                }
                result.Overflow|=trace.Overflow;
                if(trace.Overflow) break;
            }
        }
        catch(Exception ex) { result.Errors.Add(ex.ToString()); }
        finally
        {
            // Preserve a frozen original even if a later lease/summary/disposal check failed.
            result.Frozen|=trace.Frozen; result.Overflow|=trace.Overflow;
            if(trace.Frozen && result.FrozenOriginal is null)
            {
                result.FrozenOriginal=CacheDiagnostic.ExportTrace(trace);
                result.FrozenAcceleratedReplay=CacheDiagnostic.ExportTrace(trace.AcceleratedReplay!);
                result.FrozenExhaustiveReplay=CacheDiagnostic.ExportTrace(trace.ExhaustiveReplay!);
            }
            if(host is not null)
            {
                host.Fleet.HoldTrace=null;
                try { host.Dispose(); }
                catch(Exception ex) { result.Errors.Add(ex.ToString()); }
            }
        }
        return result;
    }

    private static void CaptureCacheMeshSummaries(VolumeGeneration generation,CacheDiagnostic.ScenarioResult result)
    {
        var artifacts=generation.Artifacts ?? throw new InvalidOperationException("Cache diagnostic requires live artifacts.");
        Check(artifacts.Meshes.Length<=result.Meshes.Length,"Cache diagnostic mesh summary capacity.");
        var origin=generation.Selection.Minimum.Vertex(0,0,0);
        int visitedNodes=0;
        for(int m=0;m<artifacts.Meshes.Length;m++)
        {
            ref var summary=ref result.Meshes[result.MeshCount++];
            var mesh=artifacts.Meshes[m]; var metadata=artifacts.CollisionMetadata[m]; var hierarchy=artifacts.CollisionHierarchy[m];
            summary.Mesh=m; summary.Triangles=mesh.Triangles.Length; summary.Nodes=hierarchy?.Length??0;
            summary.MetadataValid=metadata.Valid; summary.MetadataTriangles=metadata.Region.TriangleCount;
            summary.MeshOrigin=mesh.Origin; summary.MetadataOrigin=metadata.Region.Origin;
            summary.MeshLodMask=mesh.LodMask; summary.MetadataLodMask=metadata.Region.LodMask;
            summary.MetadataIdentityMatches=metadata.Region.TriangleCount==mesh.Triangles.Length && metadata.Region.Origin==mesh.Origin && metadata.Region.LodMask==mesh.LodMask;
            summary.MeshOffset=new((double)((Int128)mesh.Origin.X-origin.X),(double)((Int128)mesh.Origin.Y-origin.Y),(double)((Int128)mesh.Origin.Z-origin.Z));
            summary.FirstInvalidBoundsDomainNode=-1;
            summary.HierarchyPresent=hierarchy is not null;
            if(hierarchy is null || hierarchy.Length==0) continue;
            ref readonly var root=ref hierarchy[0];
            summary.RootFirst=root.FirstTriangle; summary.RootCount=root.TriangleCount; summary.RootEscape=root.Escape;
            summary.RootMinimum=root.Bounds.Minimum; summary.RootMaximum=root.Bounds.Maximum;
            for(int n=0;n<hierarchy.Length;n++)
            {
                Check(++visitedNodes<=CacheDiagnostic.MaximumSummaryNodes,"Cache diagnostic node summary capacity.");
                if(hierarchy[n].Bounds.HasFiniteTranslatedDomain(summary.MeshOffset)) continue;
                summary.InvalidBoundsDomainNodes++;
                if(summary.FirstInvalidBoundsDomainNode<0) summary.FirstInvalidBoundsDomainNode=n;
            }
        }
    }
}
