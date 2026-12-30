using Groundwork.Core;
namespace Groundwork.Voxels;

public readonly record struct LooseBodyId(int Slot, ulong Generation);
public readonly record struct LooseBodySnapshot(LooseBodyId Id, LooseSphereState State,
    LooseSphereSettings Settings, ulong RequiredTerrainRevision, bool WakePending, VolumeQueryStatus LastStatus);
/// <summary>Immutable identity only. Contains no mutable snapshot storage.</summary>
public readonly record struct LooseBodyFleetProposal
{
    internal LooseBodyFleetProposal(LooseBodyFleet owner, ulong sequence, BarrierStamp stamp, VolumePublicationInfo terrain, Guid collisionIdentity)
    { Owner = owner; Sequence = sequence; Stamp = stamp; Terrain = terrain; CollisionIdentity = collisionIdentity; }
    internal LooseBodyFleet? Owner { get; }
    public ulong Sequence { get; }
    public BarrierStamp Stamp { get; }
    public VolumePublicationInfo Terrain { get; }
    internal Guid CollisionIdentity { get; }
    public bool IsValid => Owner is not null && Sequence != 0;
}
public readonly record struct LooseBodyFleetPublication
{
    internal LooseBodyFleetPublication(LooseBodyFleet owner, ulong sequence, BarrierStamp stamp)
    { Owner = owner; Sequence = sequence; Stamp = stamp; }
    internal LooseBodyFleet? Owner { get; }
    public ulong Sequence { get; }
    public BarrierStamp Stamp { get; }
}
public interface ILooseBodyFleetWorldState : IWorldStateRoot { LooseBodyFleetProposal FleetProposal { get; } }
public readonly record struct LooseBodyFleetStatistics(int Bodies, int Active, int Sleeping,
    int WakeDebt, int WakeRechecks, int Sweeps, int HeldBodies)
{
    public int CachedHolds { get; init; }
    public int ExecutedSweeps { get; init; }
    /// <summary>Sphere pairs that met in this step. Zero without body contacts.</summary>
    public int BodyContacts { get; init; }
    /// <summary>Close sphere pairs above the fixed contact capacity, which this step did not resolve.</summary>
    public int DroppedBodyContacts { get; init; }
}

/// <summary>Bounded sphere proposals. Host serializes lifecycle, terrain, Core commit and adoption.
/// Snapshot copies and adoption are atomic. Rejected proposals never mutate committed bodies/debt/cursor.</summary>
public sealed partial class LooseBodyFleet
{
    public const int MaximumActive = 128, MaximumSleeping = 1024, Capacity = 1152, WakeRechecksPerTick = 32, WakeAttemptsPerTick = 128;
    /// <summary>Conservative fixed managed storage allowance, including array/object headers. No terrain backing is owned.</summary>
    public static long FixedStorageBytes => 4096L + IntPtr.Size + Capacity * (2L * System.Runtime.CompilerServices.Unsafe.SizeOf<Entry>() +
        System.Runtime.CompilerServices.Unsafe.SizeOf<Command>() + sizeof(ulong) + 2L * System.Runtime.CompilerServices.Unsafe.SizeOf<Footprint>() +
        2L * System.Runtime.CompilerServices.Unsafe.SizeOf<FailedStepMemo>() + 2L * System.Runtime.CompilerServices.Unsafe.SizeOf<VolumeCollisionCoherentCache>() + 2L * sizeof(bool)) +
        4L * VolumePhysicsRead.MaximumMeshRegions * System.Runtime.CompilerServices.Unsafe.SizeOf<VolumePhysicsMeshRegion>();
    private readonly object _gate = new();
    // One opt-in adapter owns the shared provisional backing until authenticated outer settlement.
    private BatchAdapter? _batchAdapter;
    private bool BatchCustodyHeld => _batchAdapter?.HasCustody == true;
    private readonly Entry[] _committed = new Entry[Capacity], _proposal = new Entry[Capacity];
    private readonly Command[] _commands = new Command[Capacity];
    private readonly ulong[] _generations = new ulong[Capacity];
    private ulong _sequence, _publishedSequence;
    private int _cursor, _proposalCursor;
    private LooseBodyFleetProposal _pending;
    private LooseBodyFleetPublication _publication;
    private LooseBodyFleetStatistics _statistics, _proposalStatistics;
    private VolumePublicationInfo _terrain;
    private struct Entry
    {
        public bool Used, Wake;
        public LooseBodyId Id;
        public LooseSphereState State;
        public LooseSphereSettings Settings;
        public ulong RequiredRevision;
        public VolumeQueryStatus Status;
    }
    private struct Command { public byte Kind; public Entry Body; }
    public LooseBodyFleetPublication Publication { get { lock (_gate) return _publication; } }
    public LooseBodyFleetStatistics Statistics { get { lock (_gate) return _statistics; } }

    public bool TryQueueAdd(LooseSphereState state, LooseSphereSettings settings, out LooseBodyId id)
    {
        lock (_gate)
        {
            id = default;
            if (BatchCustodyHeld || _pending.IsValid || !Valid(state, settings)) return false;
            int active = 0, sleeping = 0;
            for (int i = 0; i < Capacity; i++)
            {
                var e = _commands[i].Kind == 1 ? _commands[i].Body : _committed[i];
                if (_commands[i].Kind == 2 || !e.Used) continue;
                if (e.State.Sleeping) sleeping++; else active++;
            }
            if (state.Sleeping ? sleeping >= MaximumSleeping : active >= MaximumActive) return false;
            for (int i = 0; i < Capacity; i++)
            {
                if (_committed[i].Used || _commands[i].Kind != 0 || _generations[i] == ulong.MaxValue) continue;
                id = new(i, ++_generations[i]);
                _commands[i] = new() { Kind = 1, Body = new() { Used = true, Id = id, State = state, Settings = settings, Wake = state.Sleeping } };
                return true;
            }
            return false;
        }
    }
    public bool TryQueueRemove(LooseBodyId id)
    {
        lock (_gate)
        {
            if (BatchCustodyHeld || _pending.IsValid || !Matches(id, _committed)) return false;
            _commands[id.Slot] = new() { Kind = 2 };
            return true;
        }
    }
    /// <summary>Writes nothing if the token is stale or the caller's span cannot hold the whole snapshot.</summary>
    public bool CopySnapshot(LooseBodyFleetPublication publication, Span<LooseBodySnapshot> destination, out int count)
    {
        lock (_gate)
        {
            count = 0;
            if (publication.Owner != this || publication != _publication || destination.Length < _statistics.Bodies) return false;
            foreach (var e in _committed)
                if (e.Used) destination[count++] = new(e.Id, e.State, e.Settings, e.RequiredRevision, e.Wake, e.Status);
            return true;
        }
    }
    public bool Prepare(scoped VolumePhysicsRead terrain, out LooseBodyFleetProposal proposal, VolumeQueryLimits? limits = null)
        => PrepareCore(terrain,out proposal,limits,null,null);

    internal bool PrepareBatch(scoped VolumePhysicsRead terrain, BatchAdapter adapter, ILooseBodyBatchDispatcher dispatcher,
        out LooseBodyFleetProposal proposal, VolumeQueryLimits? limits = null)
        => PrepareCore(terrain,out proposal,limits,adapter,dispatcher);

    private bool PrepareCore(scoped VolumePhysicsRead terrain, out LooseBodyFleetProposal proposal, VolumeQueryLimits? limits,
        BatchAdapter? adapter, ILooseBodyBatchDispatcher? dispatcher)
    {
        lock (_gate)
        {
#if WP18_COLLISION_WORK_DIAGNOSTIC
            WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.PrepareEntry);
            using var stageSetup = CollisionWork?.Enter(VolumeCollisionStage.FleetSetup) ?? default;
#endif
            proposal = default;
            var queryLimits = limits ?? VolumeQueryLimits.Default;
            if (!queryLimits.Valid || terrain.Stamp.Kind != BarrierKind.BeginTick || terrain.Terrain.Generation == 0 ||
                _sequence == ulong.MaxValue || (_publication.Sequence != 0 && terrain.Stamp.Tick <= _publication.Stamp.Tick)) return false;
            // This check precedes EVERY shared-backing copy/clear and pending-token reset.
            if(BatchCustodyHeld || adapter is not null && (!ReferenceEquals(adapter,_batchAdapter) ||
                !adapter.BelongsTo(_proposalFailedSteps,_proposalCollisionCaches) || HoldTrace is not null)) return false;
#if WP18_COLLISION_WORK_DIAGNOSTIC
            if(adapter is not null && CollisionWork is not null) return false;
#endif
            if(adapter is not null && !adapter.Begin(terrain)) return false;
            _pending = default;
            Array.Copy(_committed, _proposal, Capacity);
            Array.Clear(_proposalCollisionCacheTouched);
            Array.Clear(_proposalFailedStepTouched);
            for (int i = 0; i < Capacity; i++)
            {
                if (_commands[i].Kind == 1) _proposal[i] = _commands[i].Body;
                else if (_commands[i].Kind == 2) _proposal[i] = default;
            }
            foreach (ref readonly var e in _proposal.AsSpan())
                if (e.Used && e.Settings.Radius > 32 * terrain.CellSizeMeters) return false;
#if WP18_COLLISION_WORK_DIAGNOSTIC
            using (CollisionWork?.Enter(VolumeCollisionStage.TerrainStage) ?? default)
#endif
            StageTerrainChanges(terrain);
#if WP18_COLLISION_WORK_DIAGNOSTIC
            WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.AfterTerrainStage);
#endif
            int active = 0, sleeping = 0, sweeps = 0, held = 0, rechecks = 0, cachedHolds = 0, executedSweeps = 0;
            foreach (ref readonly var e in _proposal.AsSpan()) if (e.Used) { if (e.State.Sleeping) sleeping++; else active++; }
            if(adapter is not null)
            {
                if(dispatcher is null) return false;
                for(int slot=0;slot<Capacity;slot++)
                {
                    ref var entry=ref _proposal[slot];
                    if(entry.Used && !entry.State.Sleeping && !adapter.Add(entry.Id,entry.State,entry.Settings,queryLimits,slot)) return false;
                }
                if(!dispatcher.Execute(terrain.Stamp,terrain.CollisionIdentity,adapter.Count) || !adapter.Validate()) return false;
            }
#if WP18_COLLISION_WORK_DIAGNOSTIC
            using (CollisionWork?.Enter(VolumeCollisionStage.BodyLoop) ?? default)
            {
#endif
            if (_bodyContacts is not null) SolveBodyContacts(terrain.Terrain.TerrainRevision, ref active, ref sleeping);
            int descriptor=0, solved=0;
            for (int i = 0; i < Capacity; i++)
            {
                ref var e = ref _proposal[i];
                if (!e.Used || e.State.Sleeping) continue;
                LooseSphereStep result;
                if (_bodyContacts is not null)
                {
                    ref readonly var body = ref _bodyContacts[solved++];
                    LooseSphereTerrainContacts met = default;
                    result = StepBody(i, terrain, body.Touched && !body.Fixed ? LooseBodyContactSolver.Input(body, e.State) : e.State,
                        e.Settings, queryLimits, ref cachedHolds, ref executedSweeps, new(ref met));
                    if (!Failed(result.Status))
                    {
                        _proposalTerrainContacts[i] = met;
                        if (body.Touched && !body.Fixed)
                            result = result with { State = LooseBodyContactSolver.Output(body, result.State, met, e.Settings.Friction) };
                    }
                }
                else if(adapter is null) result=StepBody(i, terrain, e.State, e.Settings, queryLimits, ref cachedHolds, ref executedSweeps);
                else
                {
                    var output=adapter.Output(descriptor++);
                    if(output.Id!=e.Id || output.Slot!=i) return false;
                    result=output.Step; cachedHolds+=output.CachedHolds; executedSweeps+=output.ExecutedSweeps;
                }
                sweeps += result.Sweeps;
                e.Status = result.Status;
                if (result.Status is VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)
                {
                    if (result.State.Sleeping && sleeping == MaximumSleeping) { held++; continue; }
                    e.State = result.State;
                    if (e.State.Sleeping) { active--; sleeping++; }
                }
                else held++;
            }
            if (_bodyContacts is not null) WakeAbandonedSleepers(terrain.Terrain.TerrainRevision);
            _proposalCursor = _cursor;
            int attempts = 0;
            for (int visited = 0; visited < Capacity && rechecks < WakeRechecksPerTick && attempts < WakeAttemptsPerTick; visited++)
            {
                int i = (_cursor + visited) % Capacity;
                ref var e = ref _proposal[i];
                if (!e.Used || !e.State.Sleeping || !e.Wake) continue;
                if (active == MaximumActive) break;
                attempts++;
                var woken = e.State with { RestTicks = 0 };
                // A sleeper that leans on another body is rechecked in place. It moves from the next step on, with contacts.
                bool inPlace = _bodyContacts is not null && TouchesAnotherBody(i);
                if (inPlace) woken = woken with { Velocity = LooseBodyContactSolver.GravityCompensation(e.State.Position) };
                LooseSphereTerrainContacts met = default;
                var result = StepBody(i, terrain, woken, e.Settings, queryLimits, ref cachedHolds, ref executedSweeps, new(ref met));
                sweeps += result.Sweeps;
                e.Status = result.Status;
                _proposalCursor = (i + 1) % Capacity;
                if (result.Status is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)) { held++; continue; }
                rechecks++;
                e.State = result.State;
                if (_bodyContacts is not null && (!inPlace || met.Count > 0)) _proposalTerrainContacts[i] = met;
                e.Wake = false;
                active++; sleeping--;
            }
#if WP18_COLLISION_WORK_DIAGNOSTIC
            WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.AfterStepBodies);
            }
            using (CollisionWork?.Enter(VolumeCollisionStage.FleetIndex) ?? default)
#endif
            BuildProposalIndex(terrain.CellSizeMeters);
#if WP18_COLLISION_WORK_DIAGNOSTIC
            WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.AfterProposalIndex);
            using var stageAggregation = CollisionWork?.Enter(VolumeCollisionStage.FleetAggregation) ?? default;
#endif
            int bodies = 0, debt = 0;
            foreach (ref readonly var e in _proposal.AsSpan()) if (e.Used) { bodies++; if (e.Wake) debt++; }
            _proposalStatistics = new(bodies, active, sleeping, debt, rechecks, sweeps, held)
                { CachedHolds = cachedHolds, ExecutedSweeps = executedSweeps,
                    BodyContacts = _bodyContacts?.LatchedContacts ?? 0, DroppedBodyContacts = _bodyContacts?.Dropped ?? 0 };
            _pending = proposal = new(this, ++_sequence, terrain.Stamp, terrain.Terrain, terrain.CollisionIdentity);
#if WP18_COLLISION_WORK_DIAGNOSTIC
            WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.PrepareReturn);
#endif
            return true;
        }
    }
    public bool Cancel(LooseBodyFleetProposal proposal)
    {
        lock (_gate)
        {
            if (BatchCustodyHeld || !proposal.IsValid || proposal != _pending) return false;
            _pending = default;
            return true;
        }
    }
    public bool TryAdopt(LooseBodyFleetProposal proposal, VolumeStreamingCoordinator coordinator, BarrierOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        lock (_gate)
        {
            if (BatchCustodyHeld || !proposal.IsValid || proposal != _pending || !coordinator.ValidateCommittedLooseBodyFleet(proposal, outcome)) return false;
            Array.Copy(_proposal, _committed, Capacity);
            for (int i = 0; i < Capacity; i++)
            {
                if (_proposalFailedStepTouched[i]) _failedSteps[i] = _proposalFailedSteps[i];
                if (_proposalCollisionCacheTouched[i]) _collisionCaches[i] = _proposalCollisionCaches[i];
            }
            if (_bodyContacts is not null) Array.Copy(_proposalTerrainContacts, _terrainContacts, Capacity);
            Array.Clear(_commands);
            CommitTerrainChanges();
            _cursor = _proposalCursor;
            _statistics = _proposalStatistics;
            _terrain = proposal.Terrain;
            _publication = new(this, ++_publishedSequence, outcome.Stamp!.Value);
            _pending = default;
            return true;
        }
    }
    private static bool Matches(LooseBodyId id, Entry[] entries) => id.Slot is >= 0 and < Capacity && entries[id.Slot].Used && entries[id.Slot].Id == id;
    private static bool Valid(LooseSphereState state, LooseSphereSettings settings) =>
        new CollisionVector(state.Position).Finite && new CollisionVector(state.Position).Length is > 0 and < double.MaxValue &&
        new CollisionVector(state.Velocity).Finite && double.IsFinite(new CollisionVector(state.Velocity).Length) &&
        new CollisionVector(state.AngularVelocity).Finite && new CollisionVector(state.AngularVelocity).Length <= float.MaxValue &&
        float.IsFinite(state.Orientation.LengthSquared()) && Math.Abs(state.Orientation.LengthSquared() - 1) <= 1e-5 &&
        state.RestTicks is >= 0 and <= LooseSpherePhysics.TicksToSleep && double.IsFinite(settings.Radius) && settings.Radius > 0 &&
        settings.Friction is >= 0 and <= 1 && settings.Restitution is >= 0 and <= 1;
}
