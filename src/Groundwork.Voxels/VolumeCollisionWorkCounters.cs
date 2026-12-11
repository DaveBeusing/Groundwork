#if WP18_COLLISION_WORK_DIAGNOSTIC
namespace Groundwork.Voxels;

// Compile-only, caller-owned scalar observations. No terrain, borrowed read, output state or replay retention.
internal struct VolumeCollisionWorkSnapshot
{
    public long ActualStepBodies, DuplicateBodyCalls, OtherBodyCalls;
    public ulong ActiveSlotsLow, ActiveSlotsHigh;
    public long SphereSweepCalls, SweepEntries, OrdinaryIterations, CoherentGateNotAttempted;
    public long CacheAttempts, CacheFastHits, CacheRefreshAttempts, CacheRefreshSuccesses, CacheFallbacks;
    public long MeshVisits, OrdinarySegmentTriangleCalls, OrdinarySeparatingProofAttempts, OrdinarySeparatingProofSuccesses;
    public long GapEvents, GapOrdinals, LeafCombinedEvents, LeafCombinedOrdinals, MaskEvents, MaskOrdinals;
    public long HierarchyCombinedEvents, HierarchyCombinedOrdinals, TriangleBoundEvents, TriangleBoundOrdinals, PlaneEvents, PlaneOrdinals;
}

internal enum VolumeCollisionWorkSkip { Gap, LeafCombined, Mask, HierarchyCombined, TriangleBound, Plane }

internal sealed class VolumeCollisionWorkCounters
{
    internal VolumeCollisionWorkSnapshot Values;
    internal void Reset() => Values = default;
    internal void ActualBody(LooseBodyId body)
    {
        Values.ActualStepBodies++;
        int index=body.Slot-1024;
        if ((uint)index>=128 || body.Generation!=1) { Values.OtherBodyCalls++; return; }
        ulong bit=1UL<<(index&63);
        ref ulong mask=ref (index<64?ref Values.ActiveSlotsLow:ref Values.ActiveSlotsHigh);
        if((mask&bit)!=0) Values.DuplicateBodyCalls++;
        mask|=bit;
    }
    internal void Skip(VolumeCollisionWorkSkip kind,int requested,int remaining)
    {
        // Logical ordinals actually admitted by the unchanged per-query budget, not physical calls.
        long charged=Math.Min(requested,Math.Max(0,remaining));
        switch(kind)
        {
            case VolumeCollisionWorkSkip.Gap: Values.GapEvents++; Values.GapOrdinals+=charged; break;
            case VolumeCollisionWorkSkip.LeafCombined: Values.LeafCombinedEvents++; Values.LeafCombinedOrdinals+=charged; break;
            case VolumeCollisionWorkSkip.Mask: Values.MaskEvents++; Values.MaskOrdinals+=charged; break;
            case VolumeCollisionWorkSkip.HierarchyCombined: Values.HierarchyCombinedEvents++; Values.HierarchyCombinedOrdinals+=charged; break;
            case VolumeCollisionWorkSkip.TriangleBound: Values.TriangleBoundEvents++; Values.TriangleBoundOrdinals+=charged; break;
            case VolumeCollisionWorkSkip.Plane: Values.PlaneEvents++; Values.PlaneOrdinals+=charged; break;
        }
    }
}

public sealed partial class LooseBodyFleet
{
    internal VolumeCollisionWorkCounters? CollisionWork { get; set; }
}
#endif
