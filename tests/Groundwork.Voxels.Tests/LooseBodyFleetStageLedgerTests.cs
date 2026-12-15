#if WP18_COLLISION_WORK_DIAGNOSTIC
using Groundwork.Core;

namespace Groundwork.Voxels.Tests;

public sealed partial class LooseBodyFleetTests
{
    [TestMethod]
    public void StageLedgerBalancesNestedEarlyReturnAndExceptionWithoutLosingRawResidual()
    {
        var counters = new VolumeCollisionWorkCounters();
        counters.Reset(129);
        Assert.AreEqual(1025, counters.Values.Stages.SelectedSlot);
        void ReturnEarly()
        {
            using var outer = counters.Enter(VolumeCollisionStage.Advance);
            using var inner = counters.Enter(VolumeCollisionStage.FleetSetup);
        }
        ReturnEarly();
        try
        {
            using var outer = counters.Enter(VolumeCollisionStage.Advance);
            using var inner = counters.Enter(VolumeCollisionStage.SampleGeometry);
            throw new InvalidOperationException("intentional diagnostic negative control");
        }
        catch (InvalidOperationException) { }
        var stages = counters.Values.Stages;
        Assert.IsTrue(stages.Balanced);
        Assert.AreEqual(2L, stages.RootScopes);
        Assert.AreEqual(4L, stages.StageEntries);
        Assert.AreEqual(1L, stages.SampleGeometryEntries);
        Assert.AreEqual(stages.RootQpc, stages.PartitionQpc);
        counters.StageTimingEnabled = false;
        using (counters.Enter(VolumeCollisionStage.Advance)) { }
        Assert.AreEqual(2L, counters.Values.Stages.RootScopes);
        counters.StageTimingEnabled = true;
        var first = counters.Enter(VolumeCollisionStage.Advance);
        var second = counters.Enter(VolumeCollisionStage.FleetSetup);
        first.Dispose(); // A mismatched/copy-disposed scope must not silently pass.
        second.Dispose(); first.Dispose();
        Assert.IsFalse(counters.Values.Stages.Balanced);
        Assert.AreEqual(1L, counters.Values.Stages.BalanceErrors);
    }

    [TestMethod]
    public void StageLedgerValueScopesAllocateZeroOnDedicatedOwnerWithPositiveControl()
    {
        var counters = new VolumeCollisionWorkCounters();
        var bytes = new long[2];
        var escaped = new object?[1];
        Exception? failure = null;
        var owner = new Thread(() =>
        {
            try
            {
                void Step(int ordinal)
                {
                    counters.Reset(ordinal);
                    using var outer = counters.Enter(VolumeCollisionStage.Advance);
                    counters.ActualBody(new(1024 + (ordinal & 127), 1));
                    counters.Iteration(0); counters.Iteration(1);
                    counters.Skip(VolumeCollisionWorkSkip.WholeMeshGap,3,2);
                    counters.Skip(VolumeCollisionWorkSkip.IntraMeshGap,4,1);
                    using var sample = counters.EnterSampled(VolumeCollisionStage.SampleGeometry);
                }
                for (int i = 0; i < 1024; i++) Step(i);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1024; i++) Step(i);
                bytes[0] = GC.GetAllocatedBytesForCurrentThread() - before;
                before = GC.GetAllocatedBytesForCurrentThread();
                escaped[0] = new byte[128];
                bytes[1] = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            catch (Exception error) { failure = error; }
        });
        owner.Start(); Assert.IsTrue(owner.Join(TimeSpan.FromSeconds(10)));
        Assert.IsNull(failure);
        Assert.AreEqual(0L, bytes[0]); Assert.IsGreaterThan(0L, bytes[1]);
        Assert.IsTrue(counters.Values.Stages.Balanced);
        Assert.AreEqual(1151, counters.Values.Stages.SelectedSlot);
        Assert.AreEqual(1L, counters.Values.Stages.SampleBodyCalls);
        GC.KeepAlive(escaped);
    }

    [TestMethod]
    [DataRow(20d, 0d, 2000000, 64)]
    [DataRow(16.25d, 0d, 2000000, 64)]
    [DataRow(20d, 100000d, 2000000, 64)]
    [DataRow(16.25d, 0d, 1, 1)]
    [DataRow(20d, 0d, 0, 64)]
    public async Task StageLedgerPreservesActualSphereResultIncludingRefusals(double z, double x, int tests, int iterations)
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var work = new VolumeCollisionWorkCounters(); work.Reset(0);
        var state = (Body: Body(x: x, z: z), Limits: new VolumeQueryLimits(tests, iterations), Work: work,
            Ordinary: default(LooseSphereStep), Observed: default(LooseSphereStep));
        Assert.AreEqual(VolumePhysicsReadStatus.Completed,
            run.Coordinator.ReadPhysicsTick(run.World.Publication.Committed.Read().Stamp, ref state,
                static (scoped VolumePhysicsRead read, ref (LooseSphereState Body, VolumeQueryLimits Limits,
                    VolumeCollisionWorkCounters Work, LooseSphereStep Ordinary, LooseSphereStep Observed) input) =>
                {
                    input.Ordinary = LooseSpherePhysics.Step(read, input.Body, Settings, input.Limits);
                    using var outer = input.Work.Enter(VolumeCollisionStage.Advance);
                    input.Work.ActualBody(new(1024, 1));
                    input.Observed = LooseSpherePhysics.Step(read, input.Body, Settings, input.Limits, null, work: input.Work);
                }));
        Assert.AreEqual(state.Ordinary, state.Observed);
        Assert.IsTrue(work.Values.Stages.Balanced);
        Assert.AreEqual(1L, work.Values.Stages.RootScopes);
        Assert.AreEqual(work.Values.SphereSweepCalls, work.Values.SweepEntries);
        if (x != 0) Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable, state.Observed.Status);
        if (tests == 0) Assert.AreEqual(VolumeQueryStatus.Invalid, state.Observed.Status);
        if (tests == 1) Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, state.Observed.Status);
        // A non-selected body must retain aggregate query time but acquire no candidate timestamps.
        work.Reset(1);
        Assert.AreEqual(VolumePhysicsReadStatus.Completed,
            run.Coordinator.ReadPhysicsTick(run.World.Publication.Committed.Read().Stamp, ref state,
                static (scoped VolumePhysicsRead read, ref (LooseSphereState Body, VolumeQueryLimits Limits,
                    VolumeCollisionWorkCounters Work, LooseSphereStep Ordinary, LooseSphereStep Observed) input) =>
                {
                    using var outer = input.Work.Enter(VolumeCollisionStage.Advance);
                    input.Work.ActualBody(new(1024, 1));
                    input.Observed = LooseSpherePhysics.Step(read, input.Body, Settings, input.Limits, null, work: input.Work);
                }));
        Assert.AreEqual(state.Ordinary, state.Observed);
        Assert.IsTrue(work.Values.Stages.Balanced);
        Assert.AreEqual(0L, work.Values.Stages.SampleBodyCalls);
        Assert.AreEqual(0L, work.Values.Stages.SampleGeometryEntries);
    }
}
#endif
