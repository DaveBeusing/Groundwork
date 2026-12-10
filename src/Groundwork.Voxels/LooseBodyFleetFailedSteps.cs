namespace Groundwork.Voxels;

/// <summary>Exact deterministic kernel inputs; floating components compare by bits, including signed zero.</summary>
internal readonly record struct LooseBodyFailedStepKey(Guid CollisionIdentity, LooseBodyId Body,
    LooseSphereState State, LooseSphereSettings Settings, VolumeQueryLimits Limits)
{
    internal bool Matches(in LooseBodyFailedStepKey other) => CollisionIdentity == other.CollisionIdentity && Body == other.Body &&
        SameState(State, other.State) && Same(Settings.Radius, other.Settings.Radius) &&
        Same(Settings.Friction, other.Settings.Friction) && Same(Settings.Restitution, other.Settings.Restitution) && Limits == other.Limits;

    internal static bool SameState(LooseSphereState a, LooseSphereState b) => Same(a.Position, b.Position) &&
        Same(a.Velocity, b.Velocity) && Same(a.AngularVelocity, b.AngularVelocity) && a.RestTicks == b.RestTicks &&
        Same(a.Orientation.X, b.Orientation.X) && Same(a.Orientation.Y, b.Orientation.Y) &&
        Same(a.Orientation.Z, b.Orientation.Z) && Same(a.Orientation.W, b.Orientation.W);
    private static bool Same(PlanetVector a, PlanetVector b) => Same(a.X, b.X) && Same(a.Y, b.Y) && Same(a.Z, b.Z);
    private static bool Same(double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);
    private static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
}

public sealed partial class LooseBodyFleet
{
    internal LooseBodyHoldTrace? HoldTrace { get; set; }
    private readonly bool _enableFailedStepCache;
    private readonly bool _enableCoherentCache;
    private readonly VolumeCollisionCoherentCache[] _collisionCaches = new VolumeCollisionCoherentCache[Capacity],
        _proposalCollisionCaches = new VolumeCollisionCoherentCache[Capacity];
    private readonly bool[] _proposalCollisionCacheTouched = new bool[Capacity];
    private readonly FailedStepMemo[] _failedSteps = new FailedStepMemo[Capacity], _proposalFailedSteps = new FailedStepMemo[Capacity];
    private struct FailedStepMemo
    {
        public LooseBodyFailedStepKey Key;
        public VolumeQueryStatus Status;
        public int Sweeps;
    }

    public LooseBodyFleet() : this(true) { }
    internal LooseBodyFleet(bool enableFailedStepCache, bool enableCoherentCache = true)
    { _enableFailedStepCache = enableFailedStepCache; _enableCoherentCache = enableCoherentCache; }

    private LooseSphereStep StepBody(int slot, scoped VolumePhysicsRead terrain, LooseSphereState state,
        LooseSphereSettings settings, VolumeQueryLimits limits, ref int cachedHolds, ref int executedSweeps)
    {
        var key = new LooseBodyFailedStepKey(terrain.CollisionIdentity, _proposal[slot].Id, state, settings, limits);
        ref var memo = ref _proposalFailedSteps[slot];
        if (_enableFailedStepCache && key.CollisionIdentity != Guid.Empty && Failed(memo.Status) && memo.Key.Matches(key))
        {
            cachedHolds++;
            return new(state, memo.Status, memo.Sweeps);
        }
        var trace = HoldTrace is { Frozen: false } candidate &&
            (candidate.TargetSlot<0 || candidate.TargetSlot==_proposal[slot].Id.Slot) ? candidate : null;
        trace?.Begin(_proposal[slot].Id, terrain, state, settings, limits);
        Span<VolumeCollisionCoherentCache> cacheSpan = default;
        if (_enableCoherentCache)
        {
            // Stage only queried slots. A cancelled proposal cannot become the source of
            // another proposal, and a slot queried twice is copied from committed only once.
            if (!_proposalCollisionCacheTouched[slot])
            {
                _proposalCollisionCaches[slot] = _collisionCaches[slot];
                _proposalCollisionCacheTouched[slot] = true;
            }
            ref var cache = ref _proposalCollisionCaches[slot];
            if (cache.Body != _proposal[slot].Id) cache = new() { Body = _proposal[slot].Id };
            cacheSpan = _proposalCollisionCaches.AsSpan(slot, 1);
        }
#if WP18_COLLISION_WORK_DIAGNOSTIC
        var work=CollisionWork;
        work?.ActualBody(_proposal[slot].Id);
#endif
        var result = LooseSpherePhysics.Step(terrain, state, settings, limits, trace, coherentCache: cacheSpan
#if WP18_COLLISION_WORK_DIAGNOSTIC
            , work: work
#endif
);
        if(trace is not null)
        {
            trace.Result=result; trace.Frozen=Failed(result.Status);
            if(trace.Frozen)
            {
                var accelerated=trace.AcceleratedReplay!;
                accelerated.Tick=trace.Tick; accelerated.Begin(_proposal[slot].Id, terrain, state, settings, limits);
                accelerated.Result=LooseSpherePhysics.Step(terrain,state,settings,limits,accelerated);
                var exhaustive=trace.ExhaustiveReplay!;
                exhaustive.Tick=trace.Tick; exhaustive.Begin(_proposal[slot].Id, terrain, state, settings, limits);
                exhaustive.Result=LooseSpherePhysics.Step(terrain,state,settings,limits,exhaustive,exhaustive:true);
            }
        }
        executedSweeps += result.Sweeps;
        memo = default;
        // Clear/Contact and partial state changes are never reusable. The entry remains provisional until Core adoption.
        if (_enableFailedStepCache && key.CollisionIdentity != Guid.Empty && Failed(result.Status) &&
            LooseBodyFailedStepKey.SameState(state, result.State))
            memo = new() { Key = key, Status = result.Status, Sweeps = result.Sweeps };
        return result;
    }

    private static bool Failed(VolumeQueryStatus status) => status is VolumeQueryStatus.InitialOverlap or
        VolumeQueryStatus.CoverageUnavailable or VolumeQueryStatus.BudgetExceeded or VolumeQueryStatus.Invalid;
}
