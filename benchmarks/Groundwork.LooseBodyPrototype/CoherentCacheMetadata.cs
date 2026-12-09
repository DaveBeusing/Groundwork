using System.Reflection;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

internal sealed partial class FleetHost
{
    // Post-flight value census only: never called inside timing/allocation counters.
    // No attempt/hit-rate inference; the scoped lease and metadata arrays never escape.
    internal object CaptureCoherentCacheMetadata()
    {
        using var lease=Terrain.TryRead();
        Check(lease is not null,"Coherent metadata lease");
        var generation=MemoryOverlapDiagnostic.Generation(lease!);
        var caches=(VolumeCollisionCoherentCache[])(typeof(LooseBodyFleet).GetField("_collisionCaches",
            BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(Fleet)!);
        int active=0,initialized=0,currentNonce=0,bodyMatches=0,inside=0,stale=0,empty=0,invalidCount=0,leafTriangles=0,eligibleTriangles=0;
        var leafCounts=new int[17]; var bodies=new List<object>();
        foreach(var body in Snapshot)
        {
            if(body.Id.Generation==0 || body.State.Sleeping) continue;
            active++;
            var cache=caches[body.Id.Slot];
            var local=VolumeCollision.Local(generation,body.State.Position);
            bool hasIdentity=cache.CollisionIdentity!=Guid.Empty;
            bool nonceMatches=hasIdentity&&cache.CollisionIdentity==generation.CollisionIdentity;
            bool bodyMatchesCache=cache.Body==body.Id;
            bool contains=hasIdentity&&local.Finite&&local.X>=cache.Minimum.X&&local.X<=cache.Maximum.X&&
                local.Y>=cache.Minimum.Y&&local.Y<=cache.Maximum.Y&&local.Z>=cache.Minimum.Z&&local.Z<=cache.Maximum.Z;
            if(hasIdentity) initialized++;
            if(nonceMatches) currentNonce++;
            if(bodyMatchesCache) bodyMatches++;
            if(contains) inside++;
            if(hasIdentity&&!nonceMatches) stale++;
            if(!hasIdentity||cache.Count==0) empty++;
            if(cache.Count is >=0 and <=16) leafCounts[cache.Count]++; else invalidCount++;
            int bodyLeafTriangles=0,bodyEligibleTriangles=0;
            if(cache.Count is >=0 and <=16)
                for(int index=0;index<cache.Count;index++)
                {
                    var leaf=cache.Leaves[index];
                    Check(leaf.TriangleCount is >=1 and <=32,"Metadata leaf triangle count");
                    uint valid=leaf.TriangleCount==32 ? uint.MaxValue : (1u<<leaf.TriangleCount)-1;
                    bodyLeafTriangles+=leaf.TriangleCount;
                    bodyEligibleTriangles+=System.Numerics.BitOperations.PopCount(leaf.EligibilityMask & valid);
                }
            leafTriangles+=bodyLeafTriangles; eligibleTriangles+=bodyEligibleTriangles;
            bodies.Add(new {body.Id,position=body.State.Position,velocity=body.State.Velocity,stepSeconds=LooseSpherePhysics.StepSeconds,local=local.Planet,
                cacheBody=cache.Body,collisionIdentity=cache.CollisionIdentity,
                minimum=cache.Minimum.Planet,maximum=cache.Maximum.Planet,cache.Radius,cache.SpeedCap,
                leafCount=cache.Count,leafTriangles=bodyLeafTriangles,eligibleTriangles=bodyEligibleTriangles,initialized=hasIdentity,currentNonce=nonceMatches,
                bodyMatches=bodyMatchesCache,currentPositionInsideEnvelope=contains});
        }
        Check(active==LooseBodyFleet.MaximumActive,"Post-flight128active cache census");
        return new {kind="post-flight committed metadata snapshot; stored-envelope candidate capacities, not executed or saved triangle tests, hits or attempts",tick,
            generation=generation.Id,collisionIdentity=generation.CollisionIdentity,active,initialized,
            currentNonce,bodyMatches,currentPositionInsideEnvelope=inside,stale,empty,invalidCount,leafCounts,leafTriangles,eligibleTriangles,bodies};
    }
    // One extra ordinary step AFTER the recorded interval; no probe result supplies simulation authority.
    internal object CaptureLateSweepProbe()
    {
        var caches=(VolumeCollisionCoherentCache[])(typeof(LooseBodyFleet).GetField("_collisionCaches",
            BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(Fleet)!);
        int target=-1, candidateCount=0; double largest=-1; LooseBodyId selected=default;
        VolumeQueryStatus selectedLastStatusBefore=VolumeQueryStatus.Invalid;
        foreach(var body in Snapshot)
        {
            if(body.Id.Generation==0 || body.State.Sleeping || body.LastStatus is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)) continue;
            candidateCount++;
            if(caches[body.Id.Slot].SpeedCap>largest)
            { target=body.Id.Slot; selected=body.Id; largest=caches[target].SpeedCap; selectedLastStatusBefore=body.LastStatus; }
        }
        Check(target>=0,"Late sweep probe unavailable: no active Clear/Contact body has a selectable stored speed cap");
        var entryStamp=World.Publication.Committed.Read().Stamp;
        var trace=new LooseBodyHoldTrace { TargetSlot=target, Tick=tick };
        Fleet.HoldTrace=trace;
        try { Advance(); }
        finally { Fleet.HoldTrace=null; }
        Check(trace.Body==selected && trace.Stamp==entryStamp && trace.SweepCount>0, "Late sweep probe requires actual matching captured data");
        return new { scope="One unmeasured extra ordinary step after all recorded rows; diagnostic only",
            selectionPolicy="Highest stored cache SpeedCap among actual committed active bodies with LastStatus Clear or Contact; equal caps retain first snapshot order; held statuses are ineligible",
            candidateCount, selectedLastStatusBefore,
            storedSpeedCapBefore=largest, trace.Tick, trace.Body, trace.Input, trace.Settings, trace.Result,
            trace.Overflow, trace.Frozen, trace.CellSizeMeters,
            sweeps=trace.Sweeps.AsSpan(0,trace.SweepCount).ToArray(),
            iterations=trace.Iterations.AsSpan(0,trace.IterationCount).ToArray() };
    }
}
