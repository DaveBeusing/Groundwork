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
    private readonly bool _projectedContact;
    private readonly VolumeCollisionCoherentCache[] _collisionCaches = new VolumeCollisionCoherentCache[Capacity],
        _proposalCollisionCaches = new VolumeCollisionCoherentCache[Capacity];
    // Mark the slots whose collision cache or failed-step memo is staged for this proposal.
    private readonly bool[] _proposalCollisionCacheTouched = new bool[Capacity], _proposalFailedStepTouched = new bool[Capacity];
    private readonly FailedStepMemo[] _failedSteps = new FailedStepMemo[Capacity], _proposalFailedSteps = new FailedStepMemo[Capacity];
    internal struct FailedStepMemo
    {
        public LooseBodyFailedStepKey Key;
        public VolumeQueryStatus Status;
        public int Sweeps;
    }

    /// <summary>Creates a serial fleet with projected contact.</summary>
    public LooseBodyFleet() : this(true, true, projectedContact: true) { }

    /// <summary>Creates the same fleet as the default constructor.</summary>
    public static LooseBodyFleet CreateWithProjectedContact() => new(true, true, projectedContact: true);

    /// <summary>Creates a fleet with the original contact, for comparisons and for the frozen batch profile,
    /// which supports no other. Trajectories differ from the default fleet.</summary>
    public static LooseBodyFleet CreateWithOriginalContact() => new(true);

    internal LooseBodyFleet(bool enableFailedStepCache, bool enableCoherentCache = true, bool projectedContact = false,
        bool bodyContacts = false)
    {
        _enableFailedStepCache = enableFailedStepCache; _enableCoherentCache = enableCoherentCache;
        _projectedContact = projectedContact && enableCoherentCache;
        if (!bodyContacts) return;
        _bodyContacts = new();
        _terrainContacts = new LooseSphereTerrainContacts[Capacity];
        _proposalTerrainContacts = new LooseSphereTerrainContacts[Capacity];
    }

    /// <summary>WP18 projected contact, the default: separating-plane advancement over the
    /// sweep's coherent leaf candidates, early terminal certificates for grazing sweeps and a second
    /// Contact that ends the step instead of holding it. Requires the coherent cache.</summary>
    public bool ProjectedContact => _projectedContact;

    private LooseSphereStep StepBody(int slot, scoped VolumePhysicsRead terrain, LooseSphereState state,
        LooseSphereSettings settings, VolumeQueryLimits limits, ref int cachedHolds, ref int executedSweeps,
        scoped Span<LooseSphereTerrainContacts> terrainContacts = default)
    {
        return StepBodyKernel(slot, _proposal[slot].Id, terrain, state, settings, limits,
            _enableFailedStepCache, _enableCoherentCache, _projectedContact, _failedSteps, _proposalFailedSteps, _proposalFailedStepTouched,
            _collisionCaches, _proposalCollisionCaches, _proposalCollisionCacheTouched, HoldTrace,
            ref cachedHolds, ref executedSweeps, terrainContacts
#if WP18_COLLISION_WORK_DIAGNOSTIC
            , CollisionWork
#endif
        );
    }

    private static LooseSphereStep StepBodyKernel(int slot, LooseBodyId body, scoped VolumePhysicsRead terrain,
        LooseSphereState state, LooseSphereSettings settings, VolumeQueryLimits limits,
        bool enableFailedStepCache, bool enableCoherentCache, bool projectedContact, FailedStepMemo[] failedSteps, FailedStepMemo[] proposalFailedSteps,
        bool[] proposalFailedStepTouched,
        VolumeCollisionCoherentCache[] collisionCaches, VolumeCollisionCoherentCache[] proposalCollisionCaches,
        bool[] proposalCollisionCacheTouched, LooseBodyHoldTrace? holdTrace, ref int cachedHolds, ref int executedSweeps,
        scoped Span<LooseSphereTerrainContacts> terrainContacts
#if WP18_COLLISION_WORK_DIAGNOSTIC
        , VolumeCollisionWorkCounters? work
#endif
    )
    {
        var key = new LooseBodyFailedStepKey(terrain.CollisionIdentity, body, state, settings, limits);
        // Stage only queried slots. A cancelled proposal cannot become the source of
        // another proposal, and a slot queried twice is copied from committed only once.
        if (!proposalFailedStepTouched[slot])
        {
            proposalFailedSteps[slot] = failedSteps[slot];
            proposalFailedStepTouched[slot] = true;
        }
        ref var memo = ref proposalFailedSteps[slot];
        if (enableFailedStepCache && key.CollisionIdentity != Guid.Empty && Failed(memo.Status) && memo.Key.Matches(key))
        {
            cachedHolds++;
            return new(state, memo.Status, memo.Sweeps);
        }
        var trace = holdTrace is { Frozen: false } candidate &&
            (candidate.TargetSlot<0 || candidate.TargetSlot==body.Slot) ? candidate : null;
        trace?.Begin(body, terrain, state, settings, limits);
        Span<VolumeCollisionCoherentCache> cacheSpan = default;
        if (enableCoherentCache)
        {
            if (!proposalCollisionCacheTouched[slot])
            {
                proposalCollisionCaches[slot] = collisionCaches[slot];
                proposalCollisionCacheTouched[slot] = true;
            }
            ref var cache = ref proposalCollisionCaches[slot];
            if (cache.Body != body) cache = new() { Body = body };
            cacheSpan = proposalCollisionCaches.AsSpan(slot, 1);
        }
#if WP18_COLLISION_WORK_DIAGNOSTIC
        work?.ActualBody(body);
#endif
        var result = LooseSpherePhysics.Step(terrain, state, settings, limits, trace, coherentCache: cacheSpan,
            projectedContact: projectedContact, terrainContacts: terrainContacts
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
                accelerated.Tick=trace.Tick; accelerated.Begin(body, terrain, state, settings, limits);
                accelerated.Result=LooseSpherePhysics.Step(terrain,state,settings,limits,accelerated,projectedContact:projectedContact);
                var exhaustive=trace.ExhaustiveReplay!;
                exhaustive.Tick=trace.Tick; exhaustive.Begin(body, terrain, state, settings, limits);
                exhaustive.Result=LooseSpherePhysics.Step(terrain,state,settings,limits,exhaustive,exhaustive:true);
                if (trace.CompareExactSecond && trace.SweepCount == 2)
                {
                    // Additional diagnostic query only, after both unchanged replays.
                    // Never applies motion or counts as a two-query product step.
                    var second = trace.Sweeps[1];
                    var exact = terrain.SweepImpactDiagnostic(second.Body, second.Displacement, trace.Limits,
                        0, out bool uncertain);
                    trace.ExactSecondComparison = new(second.Body, second.Displacement, trace.Limits, 0,
                        exact, uncertain, terrain.Stamp, terrain.Terrain, terrain.CollisionIdentity);
                }
            }
        }
        executedSweeps += result.Sweeps;
        memo = default;
        // Clear/Contact and partial state changes are never reusable. The entry remains provisional until Core adoption.
        if (enableFailedStepCache && key.CollisionIdentity != Guid.Empty && Failed(result.Status) &&
            LooseBodyFailedStepKey.SameState(state, result.State))
            memo = new() { Key = key, Status = result.Status, Sweeps = result.Sweeps };
        return result;
    }

    private static bool Failed(VolumeQueryStatus status) => status is VolumeQueryStatus.InitialOverlap or
        VolumeQueryStatus.CoverageUnavailable or VolumeQueryStatus.BudgetExceeded or VolumeQueryStatus.Invalid;
}
