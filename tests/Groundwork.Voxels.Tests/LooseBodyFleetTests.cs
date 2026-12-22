using System.Numerics;
using Groundwork.Core;
using Groundwork.Core.Tests;
namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed partial class LooseBodyFleetTests
{
    private static readonly PlanetDescriptor Descriptor = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
        new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
    private static LooseSphereState Body(bool asleep = false, double x = 0, double z = 20) =>
        new(new(x, 0, z), Quaternion.Identity, default, default, asleep ? 30 : 0);
    private static readonly LooseSphereSettings Settings = new(.25, .4, .2);
    private static readonly System.Reflection.FieldInfo IndexBuilds = typeof(LooseBodyFleet).GetField("_indexBuildCount",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
    private static ulong BuildCount(LooseBodyFleet fleet) => (ulong)IndexBuilds.GetValue(fleet)!;
    private sealed record Root(WorldId World, LooseBodyFleetProposal FleetProposal) : ILooseBodyFleetWorldState;

    [TestMethod]
    public void CapacityUnsafeInputsAndCheckpointValidationAreAtomic()
    {
        var fleet = new LooseBodyFleet();
        Assert.IsFalse(fleet.TryQueueAdd(Body() with { Position = new(double.NaN, 0, 20) }, Settings, out _));
        Assert.IsFalse(fleet.TryQueueAdd(Body(), Settings with { Radius = double.PositiveInfinity }, out _));
        Assert.IsFalse(fleet.TryQueueAdd(Body() with { Orientation = default }, Settings, out _));
        for (int i = 0; i < 128; i++) Assert.IsTrue(fleet.TryQueueAdd(Body(), Settings, out _));
        Assert.IsFalse(fleet.TryQueueAdd(Body(), Settings, out _));
        for (int i = 0; i < 1024; i++) Assert.IsTrue(fleet.TryQueueAdd(Body(true), Settings, out _));
        Assert.IsFalse(fleet.TryQueueAdd(Body(true), Settings, out _));
        Assert.AreEqual(0, fleet.Statistics.Bodies);
        var restored = new LooseBodyFleet();
        var e = new LooseBodySnapshot(new(4, 8), Body(true), Settings, 2, true, VolumeQueryStatus.Clear);
        Assert.IsFalse(restored.TryQueueRestore([e, e]));
        Assert.IsTrue(restored.TryQueueRestore([e]));
        Assert.IsFalse(restored.TryQueueRestore([e]));
        Assert.IsFalse(fleet.Prepare(default, out _));
    }

    [TestMethod]
    public async Task WholeFleetAdoptionRejectsFabricatedOutcomeAndOldTickets()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet();
        Assert.IsTrue(fleet.TryQueueAdd(Body(), Settings, out var firstId));
        Assert.IsTrue(fleet.TryQueueAdd(Body(true, 1), Settings, out _));
        var first = run.Plan(fleet);
        var second = run.Plan(fleet);
        Assert.IsFalse(fleet.Cancel(first));
        Assert.IsFalse(fleet.TryAdopt(second, run.Coordinator, new(BarrierStatus.Committed, second.Stamp)));
        Assert.AreEqual(0, fleet.Statistics.Bodies);
        Assert.IsFalse(fleet.TryQueueRemove(firstId));
        await run.Commit(fleet, second);
        Assert.AreEqual(2, fleet.Statistics.Bodies);
        Assert.AreEqual(2, fleet.Statistics.Active);
        Assert.AreEqual(0, fleet.Statistics.Sleeping);
        Assert.IsFalse(fleet.TryAdopt(second, run.Coordinator, new(BarrierStatus.Committed, fleet.Publication.Stamp)));
        var token = fleet.Publication;
        var output = new LooseBodySnapshot[2];
        Assert.IsTrue(fleet.CopySnapshot(token, output, out int count)); Assert.AreEqual(2, count);
        var untouched = new LooseBodySnapshot[1];
        Assert.IsFalse(fleet.CopySnapshot(token, untouched, out count)); Assert.AreEqual(0, count);
        Assert.AreEqual(default, untouched[0]);
        await run.Begin();
        Assert.IsTrue(fleet.TryQueueRemove(firstId));
        await run.Commit(fleet, run.Plan(fleet));
        Assert.IsFalse(fleet.CopySnapshot(token, output, out _));
        Assert.IsFalse(fleet.TryQueueRemove(firstId));
        Assert.IsTrue(fleet.TryQueueAdd(Body(), Settings, out var replacement));
        Assert.AreEqual(firstId.Slot, replacement.Slot);
        Assert.IsGreaterThan(firstId.Generation, replacement.Generation);
    }

    [TestMethod]
    public async Task CoverageFailureHoldsWholeStateAndCanceledTickDoesNotConsumeLifecycle()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet();
        var original = Body(false, 100000);
        Assert.IsTrue(fleet.TryQueueAdd(original, Settings, out var id));
        var canceled = run.Plan(fleet); Assert.IsTrue(fleet.Cancel(canceled));
        Assert.IsFalse(fleet.Cancel(canceled)); Assert.AreEqual(0, fleet.Statistics.Bodies);
        await run.Commit(fleet, run.Plan(fleet));
        var output = new LooseBodySnapshot[1]; Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, output, out _));
        Assert.AreEqual(id, output[0].Id); Assert.AreEqual(original, output[0].State);
        Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable, output[0].LastStatus);
        Assert.AreEqual(1, fleet.Statistics.HeldBodies);
        Assert.IsLessThanOrEqualTo(2, fleet.Statistics.Sweeps);
    }

    [TestMethod]
    public async Task UnaffectedSleepingFleetQueriesNothingAndWarmedPrepareAllocatesNothing()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet();
        for (int i = 0; i < 1024; i++) Assert.IsTrue(fleet.TryQueueAdd(Body(true, 0, 16.25), Settings, out _));
        await run.Settle(fleet, 1024); await run.Begin();
        var first = run.Plan(fleet); Assert.IsTrue(fleet.Cancel(first));
        _ = GC.GetAllocatedBytesForCurrentThread(); long before = GC.GetAllocatedBytesForCurrentThread();
        var proposed = run.Plan(fleet);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0L, allocated);
        await run.Commit(fleet, proposed);
        Assert.AreEqual(0, fleet.Statistics.Sweeps); Assert.AreEqual(0, fleet.Statistics.WakeDebt);
    }

    [TestMethod]
    public async Task BlockedEarlierSleepersDoNotStarveEligibleWakeIdsAndCancelRetainsDebt()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet();
        var bodies = new LooseBodySnapshot[160];
        for (int i = 0; i < bodies.Length; i++) bodies[i] = new(new(i, 1), Body(true, i < 32 ? 100000 : 0), Settings, 1, true, VolumeQueryStatus.Clear);
        Assert.IsTrue(fleet.TryQueueRestore(bodies));
        var p = run.Plan(fleet); Assert.IsTrue(fleet.Cancel(p));
        await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(32, fleet.Statistics.WakeRechecks);
        Assert.AreEqual(32, fleet.Statistics.Active); Assert.AreEqual(128, fleet.Statistics.WakeDebt);
        for (int tick = 0; tick < 3; tick++) { await run.Begin(); await run.Commit(fleet, run.Plan(fleet)); }
        Assert.AreEqual(128, fleet.Statistics.Active); Assert.AreEqual(32, fleet.Statistics.WakeDebt);
        await run.Begin(); await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(128, fleet.Statistics.Active); Assert.AreEqual(0, fleet.Statistics.WakeRechecks);
    }
    [TestMethod]
    public async Task CanonicalChangedMeshBoundsQueueOnlyRelevantSleepersAndRepeatedEditsCoalesce()
    {
        using var run = new Run(); await run.Publish();
        var fleet = new LooseBodyFleet();
        using (await run.Open())
        {
            for (int i = 0; i < 100; i++) Assert.IsTrue(fleet.TryQueueAdd(Body(true, 0, 16.25), Settings, out _));
            await run.Settle(fleet, 100); await run.Begin();
            for (int i = 0; i < 128; i++) Assert.IsTrue(fleet.TryQueueAdd(Body(false, 100000), Settings, out _));
            await run.Commit(fleet, run.Plan(fleet));
        }
        await run.ReplaceTerrain(1, 2);
        using (await run.Open())
        {
            var oldToken = fleet.Publication;
            var rejected = run.Plan(fleet); Assert.IsTrue(fleet.Cancel(rejected));
            Assert.AreEqual(0, fleet.Statistics.WakeDebt);
            Assert.AreEqual(oldToken, fleet.Publication);
            await run.Commit(fleet, run.Plan(fleet));
            Assert.AreEqual(100, fleet.Statistics.WakeDebt);
        }
        await run.ReplaceTerrain(2, 3);
        using (await run.Open())
        {
            await run.Commit(fleet, run.Plan(fleet));
            Assert.AreEqual(100, fleet.Statistics.WakeDebt);
            var output = new LooseBodySnapshot[228];
            Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, output, out int count));
            Assert.AreEqual(228, count);
            Assert.AreEqual(3UL, output[0].RequiredTerrainRevision);
            Assert.IsFalse(output[^1].WakePending);
        }
    }

    [TestMethod]
    public async Task GeometryIdenticalRebaseDoesNotWakeSleepersOrMoveCanonicalPose()
    {
        using var run = new Run(); await run.Publish();
        var fleet = new LooseBodyFleet();
        using (await run.Open())
        {
            Assert.IsTrue(fleet.TryQueueAdd(Body(true, 0, 16.25), Settings, out _));
            await run.Settle(fleet, 1);
        }
        var before = fleet.Publication;
        var buildsBeforeRebase = BuildCount(fleet);
        Assert.IsTrue(run.Coordinator.View.Frame.TryRebase(new(1000, 0, 0), out var frame));
        run.Coordinator.ChangeView(frame, run.Coordinator.View.RendererEpoch);
        Assert.IsTrue(run.Coordinator.ConfirmMask(run.Coordinator.View));
        await run.ReplaceTerrain(0, 1);
        using (await run.Open())
        {
            await run.Commit(fleet, run.Plan(fleet));
            Assert.AreEqual(0, fleet.Statistics.WakeDebt); Assert.AreEqual(0, fleet.Statistics.Sweeps);
            Assert.AreEqual(buildsBeforeRebase, BuildCount(fleet));
            var output = new LooseBodySnapshot[1]; Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, output, out _));
            Assert.AreEqual(Body(true, 0, 16.25), output[0].State);
            Assert.IsFalse(fleet.CopySnapshot(before, output, out _));
        }
    }
    [TestMethod]
    public async Task RestoredSleepersRevalidateChangedTerrainAndPreserveLastValidOnRejection()
    {
        using var run = new Run(); await run.Publish(); await run.ReplaceTerrain(2, 2);
        using var frame = await run.Open();
        var fleet = new LooseBodyFleet();
        var saved = new LooseBodySnapshot(new(3, 5), Body(true, 0, 16.25), Settings, 1, false, VolumeQueryStatus.Clear);
        Assert.IsFalse(fleet.TryQueueRestore([saved with { LastStatus = (VolumeQueryStatus)99 }]));
        Assert.IsTrue(fleet.TryQueueRestore([saved]));
        var rejected = run.Plan(fleet); Assert.IsTrue(fleet.Cancel(rejected));
        Assert.AreEqual(0, fleet.Statistics.Bodies);
        await run.Commit(fleet, run.Plan(fleet));
        var output = new LooseBodySnapshot[1]; Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, output, out _));
        Assert.AreEqual(saved.State, output[0].State);
        Assert.IsTrue(output[0].WakePending); Assert.AreEqual(2UL, output[0].RequiredTerrainRevision);
        Assert.AreEqual(VolumeQueryStatus.InitialOverlap, output[0].LastStatus);
        Assert.AreEqual(1UL, BuildCount(fleet));
    }

    [TestMethod]
    public async Task UncoveredWakeDebtHasHardWorkCeilingAndEventuallyServicesLaterCoveredIds()
    {
        Assert.IsLessThanOrEqualTo(8L * 1024 * 1024, LooseBodyFleet.FixedStorageBytes);
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet();
        var bodies = new LooseBodySnapshot[1024];
        for (int i = 0; i < bodies.Length; i++) bodies[i] = new(new(i, 1), Body(true, i < 1000 ? 100000 : 0), Settings, 1, true, VolumeQueryStatus.Clear);
        Assert.IsTrue(fleet.TryQueueRestore(bodies));
        for (int tick = 0; tick < 8; tick++)
        {
            if (tick != 0) await run.Begin();
            await run.Commit(fleet, run.Plan(fleet));
            Assert.IsLessThanOrEqualTo(2 * (128 + 128), fleet.Statistics.Sweeps);
            Assert.IsLessThanOrEqualTo(32, fleet.Statistics.WakeRechecks);
        }
        Assert.AreEqual(24, fleet.Statistics.Active); Assert.AreEqual(1000, fleet.Statistics.WakeDebt);
    }
    [TestMethod]
    public async Task RequestedSleepingAddCannotCertifyUnsupportedOrUncoveredSleepAndCancelIsAtomic()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet();
        var uncovered = Body(true, 100000);
        var unsupported = Body(true);
        Assert.IsTrue(fleet.TryQueueAdd(uncovered, Settings, out _));
        Assert.IsTrue(fleet.TryQueueAdd(unsupported, Settings, out _));
        var canceled = run.Plan(fleet);
        Assert.AreEqual(0UL, BuildCount(fleet));
        Assert.IsTrue(fleet.Cancel(canceled));
        Assert.AreEqual(0, fleet.Statistics.Bodies);
        await run.Commit(fleet, run.Plan(fleet));
        var output = new LooseBodySnapshot[2];
        Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, output, out _));
        Assert.AreEqual(uncovered, output[0].State);
        Assert.IsTrue(output[0].WakePending);
        Assert.AreEqual(1UL, output[0].RequiredTerrainRevision);
        Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable, output[0].LastStatus);
        Assert.IsFalse(output[1].State.Sleeping);
        Assert.IsFalse(output[1].WakePending);
        Assert.IsLessThan(unsupported.Position.Z, output[1].State.Position.Z);
        Assert.AreEqual(1, fleet.Statistics.WakeDebt);
        Assert.AreEqual(1, fleet.Statistics.Active);
    }

    [TestMethod]
    public async Task IndexBuildsOnlyForCommittedFootprintChangesAcrossWakeSleepRemoveAndRestore()
    {
        using var run = new Run(); await run.Publish();
        var fleet = new LooseBodyFleet();
        LooseBodyId id;
        using (await run.Open())
        {
            Assert.IsTrue(fleet.TryQueueAdd(Body(true, 0, 16.25), Settings, out id));
            await run.Settle(fleet, 1);
            ulong settledBuilds = BuildCount(fleet);
            Assert.AreEqual(2UL, settledBuilds); // Initial empty index, then the actual sleep transition.
            await run.Begin(); await run.Commit(fleet, run.Plan(fleet));
            Assert.AreEqual(settledBuilds, BuildCount(fleet));
        }
        await run.ReplaceTerrain(-1, 2);
        using (await run.Open())
        {
            ulong beforeWake = BuildCount(fleet);
            var rejectedWake = run.Plan(fleet);
            Assert.AreEqual(beforeWake, BuildCount(fleet));
            Assert.IsTrue(fleet.Cancel(rejectedWake));
            await run.Commit(fleet, run.Plan(fleet));
            Assert.AreEqual(beforeWake + 1, BuildCount(fleet));
            Assert.AreEqual(1, fleet.Statistics.Active);
            await run.Begin(); await run.Settle(fleet, 1);
            Assert.AreEqual(beforeWake + 2, BuildCount(fleet));
            await run.Begin();
            Assert.IsTrue(fleet.TryQueueRemove(id));
            ulong beforeRemove = BuildCount(fleet);
            var rejectedRemove = run.Plan(fleet); Assert.IsTrue(fleet.Cancel(rejectedRemove));
            Assert.AreEqual(beforeRemove, BuildCount(fleet));
            await run.Commit(fleet, run.Plan(fleet));
            Assert.AreEqual(beforeRemove + 1, BuildCount(fleet));
            Assert.AreEqual(0, fleet.Statistics.Bodies);
            await run.Begin();
            var restore = new LooseBodySnapshot(new(4, 8), Body(true, 0, 15.25), Settings, 1, false, VolumeQueryStatus.Clear);
            Assert.IsTrue(fleet.TryQueueRestore([restore]));
            await run.Settle(fleet, 1);
            Assert.AreEqual(beforeRemove + 2, BuildCount(fleet));
        }
    }

    private sealed class Source(int offset = 0, int scale = 1) : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor => LooseBodyFleetTests.Descriptor;
        public long SampleDensity(LatticeCoordinate p) => (p.Z - 16L) * scale - offset;
        public ushort SampleMaterial(LatticeCoordinate p) => 1;
    }

    private sealed class ValueContinuePolicy : IBarrierSupervisorPolicy
    {
        public ValueTask<SupervisorAction> DecideAsync(BarrierReviewRequest request, IFaultEvidenceReader evidence, CancellationToken cancellationToken) => ValueTask.FromResult(SupervisorAction.ContinueAtSafeBarrier);
    }
    private sealed record ValueScope(System.Collections.Immutable.ImmutableArray<ResourceKey> ReadScopes,
        System.Collections.Immutable.ImmutableArray<ResourceKey> CommandScopes) : IAdmittedJobScope;
    private sealed class ValueScopePolicy : IJobScopePolicy
    {
        public JobScopeAdmission ValidateAdmission(JobSubmission submission, in CommittedWorldView world) =>
            new(JobScopeStatus.Authorized, new ValueScope(submission.ReadScopes, submission.CommandScopes));
        public bool CanDispatch(IAdmittedJobScope scope, in CommittedWorldView world) => true;
        public JobScopeOverlap EvaluateOverlap(IAdmittedJobScope first, IAdmittedJobScope second, in CommittedWorldView world) => JobScopeOverlap.Independent;
    }

    private sealed class Run : IDisposable
    {
        private readonly CoreRuntimeFixture fixture;
        private readonly bool values;
        private readonly Source source = new();
        private readonly VolumeStreamingSelection selection;
        private readonly VolumeResources unit;
        private ulong generation, frameNumber;
        public WorldSafetyPorts World { get; }
        public VolumeStreamingCoordinator Coordinator { get; }
        public ulong Tick { get; private set; }

        public Run(LooseBodyFleet? valueFleet = null)
        {
            values = valueFleet is not null;
            if (values)
            {
                var quota = CoreRuntimeFixture.Quota;
                var shape = new PublicationQuota(1, LooseBodyFleet.PublicationPayloadBytes, quota.Jobs.ReceiptRecords, 0);
                quota = quota with { Publication = shape with { BackingBytes = PublicationStorageLayout.RequiredBackingBytes(shape, quota.Jobs) } };
                fixture = new CoreRuntimeFixture(runtimeQuota: quota);
                Assert.IsTrue(fixture.Runtime.TryAllocateWorldId(out var id));
                World = fixture.Runtime.OpenWorld(id, quota with { OutstandingOperations = 8,
                    Diagnostics = quota.Diagnostics with { EmergencyRecords = 9, EmergencyBytes = 28672 } },
                    new ValueContinuePolicy(), new Root(id, default), new ValueScopePolicy());
            }
            else { fixture = new CoreRuntimeFixture(); World = fixture.OpenWorld(); }
            selection = VolumeStreamingSelection.Select(source.Descriptor, default, new(1, 0, 0));
            unit = new(VolumeStreamingCoordinator.RequiredCpuBytes(selection, 10_000_000), 100, 20, 100, 1, 1, 1, 64, 1);
            var baseline = unit.Retained + unit.Retained;
            baseline = baseline with { LeaseSlots = baseline.LeaseSlots + 16 };
            var limits = new VolumeStreamingLimits(baseline + unit + unit + unit + unit, baseline, unit, unit, unit, unit, 16, 16, 1024);
            Coordinator = new(World, source.Descriptor, limits);
            if (values) Assert.IsTrue(valueFleet!.TryBindPublicationValues(Coordinator));
            Assert.IsTrue(Coordinator.ConfirmMask(Coordinator.View));
        }

        public async Task Publish()
        {
            Assert.AreEqual(VolumeAdmission.Accepted, Coordinator.TryStage(VolumeWorkClass.Movement, selection,
                0, 1, 10_000_000, unit, source, out var work));
            Assert.IsNotNull(work);
            using (work)
            {
                Assert.IsTrue(work.Execute()); generation = work.Generation;
                await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, ++Tick, BarrierKind.BeginTick);
                var candidates = await CoreRuntimeFixture.SealAsync(World, Tick, BarrierKind.CommitResults);
                var prepared = Coordinator.TryPreparePublication(work.Generation, candidates, []); Assert.IsNotNull(prepared);
                var result = World.Publication.Finalization.TryFinalize(prepared); Assert.AreEqual(BarrierStatus.Committed, result.Status);
                CoreRuntimeFixture.PublishObserver(World, result.Stamp!.Value, (int)Tick);
            }
        }

        public async Task<VolumeFrameRegistration> Open()
        {
            var frame = Coordinator.TryRegisterFrame(generation, Coordinator.View, ++frameNumber); Assert.IsNotNull(frame);
            Assert.IsTrue(Coordinator.AcknowledgeFrame(frame));
            await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, ++Tick, BarrierKind.BeginTick);
            Assert.IsTrue(Coordinator.BeginTick(World.Publication.Committed.Read().Stamp));
            return frame;
        }

        public async Task ReplaceTerrain(int offset, ulong revision, int scale = 1)
        {
            Coordinator.ChangeView(Coordinator.View.Frame, Coordinator.View.RendererEpoch);
            Assert.IsTrue(Coordinator.ConfirmMask(Coordinator.View));
            var current = ((VolumeWorldRoot)World.Publication.Committed.Read().Root).Terrain.TerrainRevision;
            Assert.AreEqual(VolumeAdmission.Accepted, Coordinator.TryStage(VolumeWorkClass.Movement, selection,
                current, revision, 10_000_000, unit, new Source(offset, scale), out var work));
            Assert.IsNotNull(work);
            using (work)
            {
                Assert.IsTrue(work.Execute()); generation = work.Generation;
                await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, ++Tick, BarrierKind.BeginTick);
                var candidates = await CoreRuntimeFixture.SealAsync(World, Tick, BarrierKind.CommitResults);
                var prepared = Coordinator.TryPreparePublication(work.Generation, candidates, []); Assert.IsNotNull(prepared);
                var result = World.Publication.Finalization.TryFinalize(prepared); Assert.AreEqual(BarrierStatus.Committed, result.Status);
                CoreRuntimeFixture.PublishObserver(World, result.Stamp!.Value, (int)Tick);
            }
        }
        public LooseBodyFleetProposal Plan(LooseBodyFleet fleet)
        {
            var scratch = (Fleet: fleet, Proposal: default(LooseBodyFleetProposal));
            var result = Coordinator.ReadPhysicsTick(World.Publication.Committed.Read().Stamp, ref scratch,
                static (scoped VolumePhysicsRead read, ref (LooseBodyFleet Fleet, LooseBodyFleetProposal Proposal) state) =>
                { if (!state.Fleet.Prepare(read, out state.Proposal)) throw new InvalidOperationException(); });
            Assert.AreEqual(VolumePhysicsReadStatus.Completed, result);
            return scratch.Proposal;
        }
        public async Task Commit(LooseBodyFleet fleet, LooseBodyFleetProposal proposal)
        {
            if (values)
            {
                var valueOutcome = await FinalizeValues(fleet, proposal);
                Assert.AreEqual(BarrierStatus.Committed, valueOutcome.Status);
                Assert.IsTrue(fleet.TryAdopt(proposal, Coordinator, valueOutcome));
                CoreRuntimeFixture.PublishObserver(World, valueOutcome.Stamp!.Value, (int)Tick);
                return;
            }
            var current = (VolumeWorldRoot)World.Publication.Committed.Read().Root;
            var root = current.WithState(new Root(current.World, proposal));
            var candidates = await CoreRuntimeFixture.SealAsync(World, Tick, BarrierKind.CommitResults);
            var permit = World.Publication.RootChanges.TryReserve(candidates, root); Assert.IsNotNull(permit);
            var prepared = World.Publication.Preparation.TryPrepare(new(candidates, root,
                World.State.Read().PendingFaultGeneration, [], permit)).Publication;
            Assert.IsNotNull(prepared);
            var outcome = World.Publication.Finalization.TryFinalize(prepared);
            Assert.AreEqual(BarrierStatus.Committed, outcome.Status);
            Assert.IsTrue(fleet.TryAdopt(proposal, Coordinator, outcome));
            CoreRuntimeFixture.PublishObserver(World, outcome.Stamp!.Value, (int)Tick);
        }
        public async Task<BarrierOutcome> FinalizeValues(LooseBodyFleet fleet, LooseBodyFleetProposal proposal)
        {
            var request = new BarrierRequest(World.Publication.Committed.Read().Stamp, Tick, BarrierKind.CommitResults);
            Assert.AreEqual(BorrowDrainStatus.Drained, await World.Publication.Borrow.CloseAndDrainAsync(request, World.CreateBorrowedDrainDeadline()));
            Assert.AreEqual(ValueCandidateSealStatus.Sealed, World.Publication.ValueCandidates!.SealCandidates(request, out var candidates));
            Assert.IsTrue(fleet.TryStagePublication(candidates, proposal));
            Assert.AreEqual(ValuePreparationStatus.Prepared, World.Publication.ValuePreparation!.TryPrepare(candidates,
                World.Publication.Committed.Read().Root, World.State.Read().PendingFaultGeneration, [], default, out var prepared));
            return World.Publication.ValueFinalization!.TryFinalize(prepared);
        }

        public async Task Settle(LooseBodyFleet fleet, int expected)
        {
            for (int tick = 0; tick < 512; tick++)
            {
                await Commit(fleet, Plan(fleet));
                if (fleet.Statistics.Sleeping == expected && fleet.Statistics.Active == 0 && fleet.Statistics.WakeDebt == 0) return;
                await Begin();
            }
            Assert.Fail("Seeded spheres did not actually settle on validated terrain.");
        }
        public async Task Begin()
        {
            await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, ++Tick, BarrierKind.BeginTick);
            // Frame acknowledgement is consumed by Open; repeating BeginTick without a new frame must fail.
            Assert.IsFalse(Coordinator.BeginTick(World.Publication.Committed.Read().Stamp));
            Assert.IsFalse(Coordinator.Statistics.MovementHeld);
        }
        public void Dispose() { Coordinator.Stop(); fixture.Dispose(); }
    }
}











