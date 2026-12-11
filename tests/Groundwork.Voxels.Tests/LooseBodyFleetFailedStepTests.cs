using Groundwork.Core;
using Groundwork.Core.Tests;
namespace Groundwork.Voxels.Tests;

public sealed partial class LooseBodyFleetTests
{
    private static LooseBodyFleetProposal PlanLimited(Run run, LooseBodyFleet fleet, VolumeQueryLimits limits)
    {
        var scratch = (Fleet: fleet, Limits: limits, Proposal: default(LooseBodyFleetProposal));
        var result = run.Coordinator.ReadPhysicsTick(run.World.Publication.Committed.Read().Stamp, ref scratch,
            static (scoped VolumePhysicsRead read, ref (LooseBodyFleet Fleet, VolumeQueryLimits Limits, LooseBodyFleetProposal Proposal) state) =>
            { if (!state.Fleet.Prepare(read, out state.Proposal, state.Limits)) throw new InvalidOperationException(); });
        Assert.AreEqual(VolumePhysicsReadStatus.Completed, result);
        return scratch.Proposal;
    }

    [TestMethod]
    public void FailedStepKeyComparesAllInputBitsSettingsLimitsAndOwnerGenerationNonce()
    {
        var nonce = Guid.NewGuid();
        var key = new LooseBodyFailedStepKey(nonce, new(1, 2), Body(), Settings, VolumeQueryLimits.Default);
        Assert.IsTrue(key.Matches(key));
        Assert.IsFalse(key.Matches(key with { CollisionIdentity = Guid.NewGuid() }));
        Assert.IsFalse(key.Matches(key with { Body = new(1, 3) }));
        Assert.IsFalse(key.Matches(key with { Limits = new(1, 1) }));
        Assert.IsFalse(key.Matches(key with { Settings = Settings with { Radius = .3 } }));
        Assert.IsFalse(key.Matches(key with { Settings = Settings with { Friction = .3 } }));
        Assert.IsFalse(key.Matches(key with { Settings = Settings with { Restitution = .3 } }));
        var s = key.State;
        LooseSphereState[] different = [
            s with { Position = new(-0d, 0, 20) }, s with { Position = new(0, 1, 20) }, s with { Position = new(0, 0, 21) },
            s with { Velocity = new(1, 0, 0) }, s with { Velocity = new(0, 1, 0) }, s with { Velocity = new(0, 0, 1) },
            s with { AngularVelocity = new(1, 0, 0) }, s with { AngularVelocity = new(0, 1, 0) }, s with { AngularVelocity = new(0, 0, 1) },
            s with { Orientation = new(1, 0, 0, 1) }, s with { Orientation = new(0, 1, 0, 1) },
            s with { Orientation = new(0, 0, 1, 1) }, s with { Orientation = new(0, 0, 0, -1) }, s with { RestTicks = 1 }
        ];
        foreach (var state in different) Assert.IsFalse(key.Matches(key with { State = state }));
        Assert.IsLessThanOrEqualTo(8L * 1024 * 1024, LooseBodyFleet.FixedStorageBytes);
    }

    [TestMethod]
    public async Task CachedHoldsMatchUncachedOracleIncludingWakeInputAndLogicalWork()
    {
        using var run = new Run(); using var oracleRun = new Run();
        await run.Publish(); await oracleRun.Publish(); using var frame = await run.Open(); using var oracleFrame = await oracleRun.Open();
        var cached = new LooseBodyFleet(); var oracle = new LooseBodyFleet(false);
        // Covered overlap, unavailable active and unavailable wake use distinct inputs and failure reasons.
        foreach (var body in new[] { Body(false, 0, 15.5), Body(false, 100000), Body(true, 100000), Body() })
        { Assert.IsTrue(cached.TryQueueAdd(body, Settings, out _)); Assert.IsTrue(oracle.TryQueueAdd(body, Settings, out _)); }
        var actual = new LooseBodySnapshot[4]; var expected = new LooseBodySnapshot[4];
        for (int tick = 0; tick < 3; tick++)
        {
            if (tick != 0) { await run.Begin(); await oracleRun.Begin(); }
            await run.Commit(cached, run.Plan(cached)); await oracleRun.Commit(oracle, oracleRun.Plan(oracle));
            Assert.IsTrue(cached.CopySnapshot(cached.Publication, actual, out _));
            Assert.IsTrue(oracle.CopySnapshot(oracle.Publication, expected, out _));
            CollectionAssert.AreEqual(expected, actual);
            Assert.AreEqual(oracle.Statistics, cached.Statistics with { CachedHolds = 0, ExecutedSweeps = oracle.Statistics.ExecutedSweeps });
            if (tick == 0) Assert.AreEqual(0, cached.Statistics.CachedHolds);
            else { Assert.AreEqual(3, cached.Statistics.CachedHolds); Assert.IsLessThan(cached.Statistics.Sweeps, cached.Statistics.ExecutedSweeps); }
        }
        // The sleeping body's actual kernel input has RestTicks0 while its complete held state stays RestTicks30.
        Assert.AreEqual(30, actual[2].State.RestTicks); Assert.IsTrue(actual[2].WakePending);
    }

    [TestMethod]
    public async Task CanceledAndFailedAdoptionDoNotPromoteColdMemosAndWarmHoldsAllocateNothing()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet(); Assert.IsTrue(fleet.TryQueueAdd(Body(false, 100000), Settings, out _));
        var canceled = run.Plan(fleet); Assert.IsTrue(fleet.Cancel(canceled));
        var rejected = run.Plan(fleet);
        Assert.IsFalse(fleet.TryAdopt(rejected, run.Coordinator, new(BarrierStatus.Committed, rejected.Stamp)));
        Assert.IsTrue(fleet.Cancel(rejected));
        await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(0, fleet.Statistics.CachedHolds); Assert.IsGreaterThan(0, fleet.Statistics.ExecutedSweeps);
        await run.Begin();
        var warm = run.Plan(fleet); Assert.IsTrue(fleet.Cancel(warm));
        _ = GC.GetAllocatedBytesForCurrentThread(); long before = GC.GetAllocatedBytesForCurrentThread();
        var proposed = run.Plan(fleet);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0L, allocated);
        await run.Commit(fleet, proposed);
        Assert.AreEqual(1, fleet.Statistics.CachedHolds); Assert.AreEqual(0, fleet.Statistics.ExecutedSweeps);
        Assert.IsGreaterThan(0, fleet.Statistics.Sweeps);
    }

    [TestMethod]
    public async Task LimitsNewGenerationAndDifferentCoordinatorInvalidateCommittedFailureCache()
    {
        using var run = new Run(); await run.Publish();
        var fleet = new LooseBodyFleet();
        using (await run.Open())
        {
            Assert.IsTrue(fleet.TryQueueAdd(Body(false, 100000), Settings, out _));
            await run.Commit(fleet, run.Plan(fleet)); await run.Begin();
            await run.Commit(fleet, PlanLimited(run, fleet, new(2, 2)));
            Assert.AreEqual(0, fleet.Statistics.CachedHolds);
            await run.Begin(); await run.Commit(fleet, PlanLimited(run, fleet, new(2, 2)));
            Assert.AreEqual(1, fleet.Statistics.CachedHolds);
        }
        await run.ReplaceTerrain(0, 1);
        using (await run.Open())
        {
            await run.Commit(fleet, PlanLimited(run, fleet, new(2, 2)));
            Assert.AreEqual(0, fleet.Statistics.CachedHolds);
        }
        using var other = new Run(); await other.Publish(); using var otherFrame = await other.Open();
        while (other.Tick <= fleet.Publication.Stamp.Tick)
        {
            var outcome = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(other.World, other.Tick, BarrierKind.CommitResults);
            CoreRuntimeFixture.PublishObserver(other.World, outcome, (int)other.Tick);
            await other.Begin();
        }
        await other.Commit(fleet, PlanLimited(other, fleet, new(2, 2)));
        Assert.AreEqual(0, fleet.Statistics.CachedHolds); Assert.IsGreaterThan(0, fleet.Statistics.ExecutedSweeps);
    }

    [TestMethod]
    public async Task BudgetExceededRemainsHeldAndCachedWithIdenticalLogicalCharge()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet(); Assert.IsTrue(fleet.TryQueueAdd(Body(false, 0, 16.25), Settings, out _));
        await run.Commit(fleet, PlanLimited(run, fleet, new(1, 1)));
        var snapshot = new LooseBodySnapshot[1]; Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, snapshot, out _));
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, snapshot[0].LastStatus);
        var previous = snapshot[0]; int logical = fleet.Statistics.Sweeps;
        await run.Begin(); await run.Commit(fleet, PlanLimited(run, fleet, new(1, 1)));
        Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, snapshot, out _)); Assert.AreEqual(previous, snapshot[0]);
        Assert.AreEqual(logical, fleet.Statistics.Sweeps); Assert.AreEqual(0, fleet.Statistics.ExecutedSweeps);
        Assert.AreEqual(1, fleet.Statistics.CachedHolds); Assert.AreEqual(1, fleet.Statistics.HeldBodies);
    }

    [TestMethod]
    public async Task RejectedBorrowedReadLeavesCommittedFailureCacheCold()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet(); Assert.IsTrue(fleet.TryQueueAdd(Body(false, 100000), Settings, out _));
        var scratch = (Fleet: fleet, Coordinator: run.Coordinator, Proposal: default(LooseBodyFleetProposal));
        var readStatus = run.Coordinator.ReadPhysicsTick(run.World.Publication.Committed.Read().Stamp, ref scratch,
            static (scoped VolumePhysicsRead read, ref (LooseBodyFleet Fleet, VolumeStreamingCoordinator Coordinator, LooseBodyFleetProposal Proposal) data) =>
            { Assert.IsTrue(data.Fleet.Prepare(read, out data.Proposal)); data.Coordinator.Stop(); });
        Assert.AreEqual(VolumePhysicsReadStatus.Stopped, readStatus);
        Assert.AreEqual(0, fleet.Statistics.Bodies);
        var cache = (Array)typeof(LooseBodyFleet).GetField("_failedSteps", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(fleet)!;
        foreach (var value in cache)
            Assert.AreEqual(VolumeQueryStatus.Clear, value!.GetType().GetField("Status")!.GetValue(value));
        Assert.IsTrue(fleet.Cancel(scratch.Proposal));
    }
}

