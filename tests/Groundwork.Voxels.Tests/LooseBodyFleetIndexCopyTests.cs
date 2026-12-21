using System.Reflection;
using Groundwork.Core;

namespace Groundwork.Voxels.Tests;

public sealed partial class LooseBodyFleetTests
{
    [TestMethod]
    public async Task UnchangedIndexThenRejectedAndCanceledProposalsRetainLaterChangedFootprints()
    {
        using var run = new Run(); await run.Publish();
        var fleet = new LooseBodyFleet();
        using (await run.Open())
        {
            Assert.IsTrue(fleet.TryQueueAdd(Body(true, 0, 16.25), Settings, out var original));
            await run.Settle(fleet, 1);
            ulong initialBuilds = BuildCount(fleet);
            await run.Begin(); await run.Commit(fleet, run.Plan(fleet));
            Assert.AreEqual(initialBuilds, BuildCount(fleet));
            var snapshot = new LooseBodySnapshot[1];
            Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, snapshot, out _));
            var initial = snapshot[0];

            await run.Begin();
            var unchanged = run.Plan(fleet);
            var publication = fleet.Publication;
            Assert.IsFalse(fleet.TryAdopt(unchanged, run.Coordinator, new(BarrierStatus.Committed, publication.Stamp)));
            Assert.AreEqual(publication, fleet.Publication);
            Assert.IsTrue(fleet.Cancel(unchanged));
            Assert.IsTrue(fleet.CopySnapshot(publication, snapshot, out _));
            Assert.AreEqual(initial, snapshot[0]);

            Assert.IsTrue(fleet.TryQueueRemove(original));
            var canceledRemoval = run.Plan(fleet); Assert.IsTrue(fleet.Cancel(canceledRemoval));
            Assert.AreEqual(initialBuilds, BuildCount(fleet));
            await run.Commit(fleet, run.Plan(fleet));
            Assert.AreEqual(initialBuilds + 1, BuildCount(fleet));
            Assert.AreEqual(0, fleet.Statistics.Bodies);

            await run.Begin();
            var restored = new LooseBodySnapshot(new(original.Slot, original.Generation + 1),
                Body(true, 0, 16.5), Settings with { Radius = .5 }, 1, false, VolumeQueryStatus.Clear);
            Assert.IsTrue(fleet.TryQueueRestore([restored]));
            await run.Settle(fleet, 1);
            Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, snapshot, out _));
            Assert.AreEqual(restored.Id, snapshot[0].Id);
            Assert.AreEqual(restored.Settings, snapshot[0].Settings);
            Assert.AreEqual(0d, snapshot[0].State.Position.X);
            Assert.AreEqual(16.5d, snapshot[0].State.Position.Z);
            Assert.IsTrue(snapshot[0].State.Sleeping);
            ulong restoredBuilds = BuildCount(fleet);
            Assert.IsGreaterThan(initialBuilds + 1, restoredBuilds);
            await run.Begin(); await run.Commit(fleet, run.Plan(fleet));
            Assert.AreEqual(restoredBuilds, BuildCount(fleet));
        }
        await run.ReplaceTerrain(1, 2);
        using (await run.Open())
        {
            await run.Commit(fleet, run.Plan(fleet));
            var snapshot = new LooseBodySnapshot[1];
            Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, snapshot, out _));
            Assert.IsTrue(snapshot[0].WakePending);
            Assert.AreEqual(2UL, snapshot[0].RequiredTerrainRevision);
            Assert.AreEqual(1, fleet.Statistics.WakeDebt);
        }
    }

    [TestMethod]
    public async Task SaturatedBuildCounterCannotSkipChangedIndexCommit()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet();
        Assert.IsTrue(fleet.TryQueueAdd(Body(true, 0, 16.25), Settings, out var id));
        await run.Settle(fleet, 1);
        IndexBuilds.SetValue(fleet, ulong.MaxValue); // Force the diagnostic counter's supported saturation boundary.
        await run.Begin(); await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(ulong.MaxValue, BuildCount(fleet));
        await run.Begin(); Assert.IsTrue(fleet.TryQueueRemove(id));
        await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(ulong.MaxValue, BuildCount(fleet));
        Assert.AreEqual(0, fleet.Statistics.Bodies);
        Assert.AreEqual(0, IndexField("_footprintCount").GetValue(fleet));
        await run.Begin();
        Assert.IsTrue(fleet.TryQueueAdd(Body(true, 0, 16.25), Settings, out var replacement));
        Assert.AreEqual(id.Slot, replacement.Slot);
        Assert.IsGreaterThan(id.Generation, replacement.Generation);
        await run.Settle(fleet, 1);
        Assert.AreEqual(ulong.MaxValue, BuildCount(fleet));
        Assert.AreEqual(1, IndexField("_footprintCount").GetValue(fleet));
    }

    [TestMethod]
    public async Task StaleIndexCellSizeRebuildRemainsProvisionalUntilSuccessfulAdoption()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet();
        Assert.IsTrue(fleet.TryQueueAdd(Body(true, 0, 16.25), Settings, out _));
        await run.Settle(fleet, 1);
        ulong before = BuildCount(fleet);
        // The planet descriptor is immutable. Inject only stale cached-index metadata, not terrain or a fake read.
        IndexField("_indexCellSize").SetValue(fleet, 2d);
        await run.Begin();
        var canceled = run.Plan(fleet); Assert.IsTrue(fleet.Cancel(canceled));
        Assert.AreEqual(before, BuildCount(fleet));
        Assert.AreEqual(2d, IndexField("_indexCellSize").GetValue(fleet));
        await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(before + 1, BuildCount(fleet));
        Assert.AreEqual(1d, IndexField("_indexCellSize").GetValue(fleet));
        Assert.AreEqual(1, fleet.Statistics.Sleeping);
        await run.Begin(); await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(before + 1, BuildCount(fleet));
    }

    private static FieldInfo IndexField(string name) => typeof(LooseBodyFleet).GetField(name,
        BindingFlags.Instance | BindingFlags.NonPublic)!;
}
