using System.Collections.Immutable;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.Physics.Bepu.Tests;

// A real single-threaded Core/terrain publication host shared with the executable, without a test framework dependency.
internal sealed class SolverPrototypeHost : IDisposable
{
    private static readonly PlanetDescriptor Descriptor = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
        new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
    private readonly Clock clock = new();
    private readonly RuntimeSafetyAuthority runtime;
    private readonly VolumeStreamingSelection selection;
    private readonly VolumeResources unit;
    private readonly AggregateBodyState[] scratch = new AggregateBodyState[SolverAdapter.MaximumBodies];
    private readonly SolverContact[] contacts = new SolverContact[SolverAdapter.MaximumContacts];
    private readonly SolverBody[] orderedBodies = new SolverBody[SolverAdapter.MaximumBodies];
    private readonly AggregateBodyState[] orderedStates = new AggregateBodyState[SolverAdapter.MaximumBodies];
    private readonly AggregateWrench[] orderedWrenches = new AggregateWrench[SolverAdapter.MaximumBodies];
    private VolumeFrameRegistration? frame;
    private ulong tick, generation, terrainRevision, frameSequence;
    private Source source = new(16);
    public WorldSafetyPorts World { get; }
    public VolumeStreamingCoordinator Terrain { get; }
    public SolverAdapter Adapter { get; }
    public AggregateBodyState[] States { get; private set; } = [];
    public ReadOnlySpan<AggregateBodyState> CommittedStates => ((ActorRoot)((VolumeWorldRoot)World.Publication.Committed.Read().Root).State).States;
    public SolverProposal Last { get; private set; }
    public int Contacts => Last.ContactCount;
    public ReadOnlySpan<SolverContact> ContactValues => contacts.AsSpan(0, Last.Status == SolverStatus.Ready ? Last.ContactCount : 0);
    public ulong GlobalTick => tick;

    public SolverPrototypeHost(int terrainHalfWidth = 8, long maximumRetainedPoolBytes = long.MaxValue)
    {
        Adapter = new(maximumRetainedPoolBytes); source = new(16, terrainHalfWidth);
        var quota = new ResourceQuota(1, 16, new JobQuota(8, 4, 16, 16, 4, 8, 16, 65536, 65536, 65536),
            new DiagnosticQuota(1, 16384, 12, 32768, 4, 4, 64, 1024));
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(1, quota));
        var reservation = budget.TryReserveRuntime(quota) ?? throw new InvalidOperationException("Runtime reservation failed.");
        runtime = RuntimeSafetyAuthority.Create(clock, new RuntimeTimingLimits(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)), reservation);
        Check(runtime.TryAllocateWorldId(out var id), "World ID");
        var worldQuota = quota with { OutstandingOperations = 8, Diagnostics = quota.Diagnostics with { EmergencyRecords = 9, EmergencyBytes = 28672 } };
        World = runtime.OpenWorld(id, worldQuota, new ContinuePolicy(), new ActorRoot(id, []), new ScopePolicy());
        selection = VolumeStreamingSelection.Select(Descriptor, new(0, 0, 16), new(1, 0, 0), width: 4);
        unit = new(VolumeStreamingCoordinator.RequiredCpuBytes(selection, 10_000_000), 100, 20, 100, 1, 1, 1, selection.Requests.Length, 1);
        var baseline = unit.Retained + unit.Retained;
        baseline = baseline with { LeaseSlots = baseline.LeaseSlots + 16 };
        Terrain = new(World, Descriptor, new(baseline + unit + unit + unit + unit, baseline, unit, unit, unit, unit, 16, 16, 1024));
        Check(Terrain.ConfirmMask(Terrain.View), "Mask");
        ReplaceTerrain(16);
    }

    public void SetStates(AggregateBodyState[] states)
    {
        Commit((AggregateBodyState[])states.Clone());
        Begin();
    }

    public SolverStatus Advance(SolverBody[] bodies, PlanetVector gravity = default,
        SolverBallSocket[]? joints = null, bool pause = false, bool reverse = false, bool forceReadRejection = false, AggregateWrench[]? wrenches = null)
    {
        var proposed = ProposeOnly(bodies, gravity, joints, pause, reverse, out var outcome, wrenches);
        bool copied = Adapter.TryCopyProposal(proposed, forceReadRejection ? VolumePhysicsReadStatus.CoverageUnavailable : outcome, Terrain, scratch, contacts);
        Last = proposed;
        if (copied) Commit(scratch.AsSpan(0, proposed.BodyCount).ToArray());
        else Commit(null);
        Begin();
        return proposed.Status;
    }

    public SolverProposal ProposeOnly(SolverBody[] bodies, PlanetVector gravity, SolverBallSocket[]? joints,
        bool pause, bool reverse, out VolumePhysicsReadStatus outcome, AggregateWrench[]? wrenches = null)
    {
        for (int i = 0; i < bodies.Length; i++)
        {
            int sourceIndex = reverse ? bodies.Length - 1 - i : i;
            orderedBodies[i] = bodies[sourceIndex]; orderedStates[i] = States[sourceIndex];
            orderedWrenches[i] = wrenches is null ? default : wrenches[sourceIndex];
        }
        var state = new StepScratch(this, bodies.Length, gravity, joints ?? [], pause, wrenches is not null);
        outcome = Terrain.ReadPhysicsTick(World.Publication.Committed.Read().Stamp, ref state,
            static (scoped VolumePhysicsRead read, ref StepScratch data) => data.Proposal = data.Host.Adapter.Propose(read,
                data.Host.orderedBodies.AsSpan(0, data.Count), data.Host.orderedStates.AsSpan(0, data.Count),
                data.HasWrenches ? data.Host.orderedWrenches.AsSpan(0, data.Count) : default,
                data.Gravity, data.Joints, data.Paused));
        return outcome == VolumePhysicsReadStatus.Completed ? state.Proposal :
            new(0, SolverStatus.CoverageUnavailable, World.Publication.Committed.Read().Stamp, default, bodies.Length, 0, 0, 0, Adapter.PoolCapacityBytes, default);
    }

    public bool Copy(SolverProposal proposal, VolumePhysicsReadStatus outcome, Span<AggregateBodyState> output,
        Span<SolverContact> outputContacts) => Adapter.TryCopyProposal(proposal, outcome, Terrain, output, outputContacts);

    public void ReplaceTerrain(long top, int? halfWidth = null)
    {
        if (tick != 0 && World.Publication.Committed.Read().Stamp.Kind == BarrierKind.BeginTick) Commit(null);
        frame?.Dispose(); frame = null;
        if (terrainRevision > 0) Terrain.ChangeView(Terrain.View.Frame, Terrain.View.RendererEpoch);
        Check(Terrain.ConfirmMask(Terrain.View), "Publication mask");
        source = new(top, halfWidth ?? source.HalfWidth);
        Check(Terrain.TryStage(VolumeWorkClass.Movement, selection, terrainRevision, terrainRevision + 1,
            10_000_000, unit, source, out var work) == VolumeAdmission.Accepted, "Terrain admission");
        using (work!)
        {
            Check(work!.Execute(), "Terrain execution"); generation = work.Generation;
            Empty(++tick, BarrierKind.BeginTick);
            var cut = Seal(tick, BarrierKind.CommitResults);
            var prepared = Terrain.TryPreparePublication(work.Generation, cut, []) ?? throw new InvalidOperationException("Terrain preparation");
            var result = World.Publication.Finalization.TryFinalize(prepared);
            Check(result.Status == BarrierStatus.Committed, "Terrain commit");
            Observer(result.Stamp!.Value); terrainRevision++;
        }
        frame = Terrain.TryRegisterFrame(generation, Terrain.View, ++frameSequence) ?? throw new InvalidOperationException("Terrain frame");
        Check(Terrain.AcknowledgeFrame(frame), "Frame acknowledgement");
        Drain(); Begin();
    }

    public void RevokeCoverage() => Terrain.ChangeView(Terrain.View.Frame, Terrain.View.RendererEpoch);

    public void RestoreCoverage()
    {
        Check(Terrain.ConfirmMask(Terrain.View), "Restored mask");
        ReplaceTerrain(source.Top);
    }

    private void Begin()
    {
        Empty(++tick, BarrierKind.BeginTick);
        _ = Terrain.BeginTick(World.Publication.Committed.Read().Stamp);
        Drain();
    }

    private void Commit(AggregateBodyState[]? next)
    {
        var cut = Seal(tick, BarrierKind.CommitResults);
        var old = World.Publication.Committed.Read().Root;
        IWorldStateRoot root = next is null ? old : ((VolumeWorldRoot)old).WithState(new ActorRoot(old.World, next));
        var permit = next is null ? null : World.Publication.RootChanges.TryReserve(cut, root);
        Check(next is null || permit is not null, "Actor root permit");
        var prep = World.Publication.Preparation.TryPrepare(new BarrierPublicationDraft(cut, root,
            World.State.Read().PendingFaultGeneration, [], permit));
        Check(prep.Publication is not null, "Actor preparation");
        var result = World.Publication.Finalization.TryFinalize(prep.Publication!);
        Check(result.Status == (next is null ? BarrierStatus.Unchanged : BarrierStatus.Committed), "Actor publication");
        if (next is not null) States = next;
        Observer(result.Stamp!.Value); Drain();
    }

    private CandidateSet Seal(ulong at, BarrierKind kind)
    {
        var request = new BarrierRequest(World.Publication.Committed.Read().Stamp, at, kind);
        Check(World.Publication.Borrow.CloseAndDrainAsync(request, World.CreateBorrowedDrainDeadline()).AsTask().GetAwaiter().GetResult() == BorrowDrainStatus.Drained, "Borrow drain");
        var result = World.Publication.Candidates.SealCandidates(request);
        return result.Candidates ?? throw new InvalidOperationException("Seal failed.");
    }

    private void Empty(ulong at, BarrierKind kind)
    {
        var cut = Seal(at, kind);
        var prepared = World.Publication.Preparation.TryPrepare(new BarrierPublicationDraft(cut,
            World.Publication.Committed.Read().Root, World.State.Read().PendingFaultGeneration, []));
        Check(prepared.Publication is not null, "Empty preparation");
        var result = World.Publication.Finalization.TryFinalize(prepared.Publication!);
        Check(result.Status == BarrierStatus.Unchanged, "Empty publication");
    }

    private void Observer(BarrierStamp stamp) => Check(World.Publication.Observer.TryPublish(new(stamp,
        World.State.Read().PendingFaultGeneration, new ObserverRoot(stamp.World))) == ObserverPublication.Published, "Observer");
    private void Drain() { while (Terrain.TryReadEvent(out _)) { } }
    internal static void Check(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
    public void Dispose()
    {
        frame?.Dispose(); Adapter.Dispose(); Terrain.Stop();
        var deadline = runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        clock.Advance(TimeSpan.FromSeconds(2)); _ = deadline.IsExpired(clock); runtime.SettleStop();
    }

    private readonly record struct Source(long Top, int HalfWidth = 8) : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor => SolverPrototypeHost.Descriptor;
        public long SampleDensity(LatticeCoordinate p) => Math.Max(Math.Max(Math.Abs(p.X) - HalfWidth, Math.Abs(p.Y) - HalfWidth), Math.Max(14 - p.Z, p.Z - Top));
        public ushort SampleMaterial(LatticeCoordinate p) => 1;
    }
    private struct StepScratch(SolverPrototypeHost host, int count, PlanetVector gravity, SolverBallSocket[] joints, bool paused, bool hasWrenches)
    {
        internal SolverPrototypeHost Host = host; internal int Count = count; internal PlanetVector Gravity = gravity;
        internal SolverBallSocket[] Joints = joints; internal bool Paused = paused; internal bool HasWrenches = hasWrenches; internal SolverProposal Proposal;
    }
    private sealed record ActorRoot(WorldId World, AggregateBodyState[] States) : IWorldStateRoot;
    private sealed record ObserverRoot(WorldId World) : IWorldObserverState;
    private sealed class Clock : TimeProvider
    {
        private long time = TimeSpan.TicksPerSecond;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => time;
        internal void Advance(TimeSpan span) => time += span.Ticks;
    }
    private sealed class ContinuePolicy : IBarrierSupervisorPolicy
    {
        public ValueTask<SupervisorAction> DecideAsync(BarrierReviewRequest request, IFaultEvidenceReader evidence,
            CancellationToken cancellationToken) => ValueTask.FromResult(SupervisorAction.ContinueAtSafeBarrier);
    }
    private sealed record Scope(ImmutableArray<ResourceKey> ReadScopes, ImmutableArray<ResourceKey> CommandScopes) : IAdmittedJobScope;
    private sealed class ScopePolicy : IJobScopePolicy
    {
        public JobScopeAdmission ValidateAdmission(JobSubmission submission, in CommittedWorldView world) =>
            new(JobScopeStatus.Authorized, new Scope(submission.ReadScopes, submission.CommandScopes));
        public bool CanDispatch(IAdmittedJobScope scope, in CommittedWorldView world) => true;
        public JobScopeOverlap EvaluateOverlap(IAdmittedJobScope a, IAdmittedJobScope b, in CommittedWorldView world) => JobScopeOverlap.Independent;
    }
}
