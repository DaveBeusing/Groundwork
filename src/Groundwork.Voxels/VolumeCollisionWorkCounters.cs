#if WP18_COLLISION_WORK_DIAGNOSTIC
namespace Groundwork.Voxels;

// Compile-only, caller-owned scalar observations. No terrain, borrowed read, output state or replay retention.
internal struct VolumeCollisionWorkSnapshot
{
    public VolumeCollisionStageSnapshot Stages;
    public long ActualStepBodies, DuplicateBodyCalls, OtherBodyCalls;
    public ulong ActiveSlotsLow, ActiveSlotsHigh;
    public long SphereSweepCalls, SweepEntries, OrdinaryIterations, CoherentGateNotAttempted;
    public long SampleFirstIterations, SampleSubsequentIterations;
    public long CacheAttempts, CacheFastHits, CacheRefreshAttempts, CacheRefreshSuccesses, CacheFallbacks;
    public long MeshVisits, OrdinarySegmentTriangleCalls, OrdinarySeparatingProofAttempts, OrdinarySeparatingProofSuccesses;
    public long GapEvents, GapOrdinals, LeafCombinedEvents, LeafCombinedOrdinals, MaskEvents, MaskOrdinals;
    public long WholeMeshGapEvents, WholeMeshGapOrdinals, IntraMeshGapEvents, IntraMeshGapOrdinals;
    public long HierarchyCombinedEvents, HierarchyCombinedOrdinals, TriangleBoundEvents, TriangleBoundOrdinals, PlaneEvents, PlaneOrdinals;
}

internal enum VolumeCollisionWorkSkip { WholeMeshGap, IntraMeshGap, LeafCombined, Mask, HierarchyCombined, TriangleBound, Plane }

internal sealed class VolumeCollisionWorkCounters
{
    internal VolumeCollisionWorkSnapshot Values;
    internal bool StageTimingEnabled { get; set; } = true;
    private VolumeCollisionStage _stage;
    private int _depth;
    private long _lastTimestamp;
    internal bool SampleCurrentBody { get; private set; }
    internal void Reset()
    {
        Values = default;
        _stage = default; _depth = 0; _lastTimestamp = 0; SampleCurrentBody = false;
    }
    internal void Reset(int ordinal)
    {
        Reset();
        Values.Stages.SelectedSlot = 1024 + (ordinal & 127);
        // Raw empty timestamp bracket, outside Advance and allocation brackets. Never subtracted.
        long before = System.Diagnostics.Stopwatch.GetTimestamp();
        Values.Stages.EmptyBracketQpc = System.Diagnostics.Stopwatch.GetTimestamp() - before;
    }
    internal VolumeCollisionStageScope Enter(VolumeCollisionStage stage)
    {
        if (!StageTimingEnabled) return default;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_depth != 0) Account(now);
        var scope = new VolumeCollisionStageScope(this, _stage, stage, ++_depth, now);
        _stage = stage; _lastTimestamp = now;
        Values.Stages.OpenScopes = _depth;
        Values.Stages.StageEntries++;
        if (stage == VolumeCollisionStage.SampleGeometry) Values.Stages.SampleGeometryEntries++;
        return scope;
    }
    internal VolumeCollisionStageScope EnterSampled(VolumeCollisionStage stage) => SampleCurrentBody ? Enter(stage) : default;
    internal void Leave(VolumeCollisionStage previous, VolumeCollisionStage stage, int depth, long started)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_depth != depth || _stage != stage || depth <= 0) { Values.Stages.BalanceErrors++; return; }
        Account(now);
        if (depth == 1) { Values.Stages.RootQpc += now - started; Values.Stages.RootScopes++; }
        _stage = previous; _depth--; _lastTimestamp = now;
        Values.Stages.OpenScopes = _depth;
    }
    private void Account(long now)
    {
        long elapsed = now - _lastTimestamp;
        if (elapsed < 0) Values.Stages.NegativeIntervals++;
        ref var s = ref Values.Stages;
        switch (_stage)
        {
            case VolumeCollisionStage.Advance: s.AdvanceOtherQpc += elapsed; break;
            case VolumeCollisionStage.FleetSetup: s.FleetSetupQpc += elapsed; break;
            case VolumeCollisionStage.TerrainStage: s.TerrainStageQpc += elapsed; break;
            case VolumeCollisionStage.BodyLoop: s.BodyLoopOtherQpc += elapsed; break;
            case VolumeCollisionStage.SphereResponse: s.SphereResponseQpc += elapsed; break;
            case VolumeCollisionStage.QueryUnsplit: s.QueryUnsplitQpc += elapsed; break;
            case VolumeCollisionStage.SampleQuerySetup: s.SampleQuerySetupQpc += elapsed; break;
            case VolumeCollisionStage.SampleCertificate: s.SampleCertificateQpc += elapsed; break;
            case VolumeCollisionStage.SampleScanOther: s.SampleScanOtherQpc += elapsed; break;
            case VolumeCollisionStage.SampleGeometry: s.SampleGeometryQpc += elapsed; break;
            case VolumeCollisionStage.FleetIndex: s.FleetIndexQpc += elapsed; break;
            case VolumeCollisionStage.FleetAggregation: s.FleetAggregationQpc += elapsed; break;
            case VolumeCollisionStage.Commit: s.CommitQpc += elapsed; break;
            case VolumeCollisionStage.HostVerification: s.HostVerificationQpc += elapsed; break;
        }
    }
    internal void ActualBody(LooseBodyId body)
    {
        Values.ActualStepBodies++;
        SampleCurrentBody = body.Slot == Values.Stages.SelectedSlot && body.Generation == 1;
        if (SampleCurrentBody) Values.Stages.SampleBodyCalls++;
        int index=body.Slot-1024;
        if ((uint)index>=128 || body.Generation!=1) { Values.OtherBodyCalls++; return; }
        ulong bit=1UL<<(index&63);
        ref ulong mask=ref (index<64?ref Values.ActiveSlotsLow:ref Values.ActiveSlotsHigh);
        if((mask&bit)!=0) Values.DuplicateBodyCalls++;
        mask|=bit;
    }
    internal void Iteration(int iteration)
    {
        Values.OrdinaryIterations++;
        if (!SampleCurrentBody) return;
        if (iteration == 0) Values.SampleFirstIterations++;
        else Values.SampleSubsequentIterations++;
    }
    internal void Skip(VolumeCollisionWorkSkip kind,int requested,int remaining)
    {
        // Logical ordinals actually admitted by the unchanged per-query budget, not physical calls.
        long charged=Math.Min(requested,Math.Max(0,remaining));
        switch(kind)
        {
            case VolumeCollisionWorkSkip.WholeMeshGap:
                Values.GapEvents++; Values.GapOrdinals+=charged;
                Values.WholeMeshGapEvents++; Values.WholeMeshGapOrdinals+=charged; break;
            case VolumeCollisionWorkSkip.IntraMeshGap:
                Values.GapEvents++; Values.GapOrdinals+=charged;
                Values.IntraMeshGapEvents++; Values.IntraMeshGapOrdinals+=charged; break;
            case VolumeCollisionWorkSkip.LeafCombined: Values.LeafCombinedEvents++; Values.LeafCombinedOrdinals+=charged; break;
            case VolumeCollisionWorkSkip.Mask: Values.MaskEvents++; Values.MaskOrdinals+=charged; break;
            case VolumeCollisionWorkSkip.HierarchyCombined: Values.HierarchyCombinedEvents++; Values.HierarchyCombinedOrdinals+=charged; break;
            case VolumeCollisionWorkSkip.TriangleBound: Values.TriangleBoundEvents++; Values.TriangleBoundOrdinals+=charged; break;
            case VolumeCollisionWorkSkip.Plane: Values.PlaneEvents++; Values.PlaneOrdinals+=charged; break;
        }
    }
}

// Exclusive QPC wall-time partitions, not CPU-time or qualification measurements.
internal enum VolumeCollisionStage
{
    Advance, FleetSetup, TerrainStage, BodyLoop, SphereResponse, QueryUnsplit,
    SampleQuerySetup, SampleCertificate, SampleScanOther, SampleGeometry,
    FleetIndex, FleetAggregation, Commit, HostVerification
}
internal struct VolumeCollisionStageSnapshot
{
    public int SelectedSlot, OpenScopes;
    public long SampleBodyCalls, SampleGeometryEntries, StageEntries, RootScopes, BalanceErrors, NegativeIntervals;
    public long EmptyBracketQpc, RootQpc, AdvanceOtherQpc, FleetSetupQpc, TerrainStageQpc, BodyLoopOtherQpc;
    public long SphereResponseQpc, QueryUnsplitQpc, SampleQuerySetupQpc, SampleCertificateQpc, SampleScanOtherQpc, SampleGeometryQpc;
    public long FleetIndexQpc, FleetAggregationQpc, CommitQpc, HostVerificationQpc;
    public readonly long PartitionQpc => AdvanceOtherQpc + FleetSetupQpc + TerrainStageQpc + BodyLoopOtherQpc +
        SphereResponseQpc + QueryUnsplitQpc + SampleQuerySetupQpc + SampleCertificateQpc + SampleScanOtherQpc +
        SampleGeometryQpc + FleetIndexQpc + FleetAggregationQpc + CommitQpc + HostVerificationQpc;
    public readonly long ResidualQpc => RootQpc - PartitionQpc;
    public readonly bool Balanced => OpenScopes == 0 && BalanceErrors == 0 && NegativeIntervals == 0 && ResidualQpc == 0;
}
internal readonly struct VolumeCollisionStageScope(VolumeCollisionWorkCounters? owner, VolumeCollisionStage previous,
    VolumeCollisionStage stage, int depth, long started) : IDisposable
{
    public void Dispose() => owner?.Leave(previous, stage, depth, started);
}

public sealed partial class LooseBodyFleet
{
    internal VolumeCollisionWorkCounters? CollisionWork { get; set; }
}
#endif
