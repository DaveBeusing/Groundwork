namespace Groundwork.Voxels.Tests;

public sealed partial class LooseBodyFleetTests
{
    // Another level of detail moves the ground by millimeters. Heights are thousandths of a meter above z = 16.
    [TestMethod]
    [DataRow(1, false)]
    [DataRow(5, false)]
    [DataRow(5, true)]
    [DataRow(100, false)]
    [DataRow(100, true)]
    public async Task SlightlyRaisedTerrainSetsRestingAndActiveBodiesDownAgain(int millimeters, bool projected)
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = projected ? LooseBodyFleet.CreateWithProjectedContact() : LooseBodyFleet.CreateWithOriginalContact();
        // Gravity points at the origin, so only x = 0 is level. Bodies do not collide with each other.
        for (int i = 0; i < 8; i++) Assert.IsTrue(fleet.TryQueueAdd(Body(true, 0, 16.25), Settings, out _));
        await run.Settle(fleet, 8);
        await run.ReplaceTerrain(millimeters, 2, 1000);
        using var next = await run.Open();
        // An active body starts on the old ground too, so it meets the raised terrain without a wake.
        Assert.IsTrue(fleet.TryQueueAdd(Body(false, 0, 16.25), Settings, out _));
        await run.Commit(fleet, run.Plan(fleet));
        var bodies = new LooseBodySnapshot[9];
        Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, bodies, out _));
        Assert.AreEqual(0, fleet.Statistics.HeldBodies);
        Assert.AreEqual(9, fleet.Statistics.Active);
        Assert.IsLessThanOrEqualTo(18, fleet.Statistics.Sweeps);
        double ground = 16.25 + millimeters / 1000d;
        foreach (var body in bodies)
        {
            Assert.AreEqual(ground, body.State.Position.Z, 2e-4);
            Assert.IsLessThanOrEqualTo(1e-12, Math.Abs(body.State.Velocity.Z));
        }
        await run.Begin(); await run.Settle(fleet, 9);
        Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, bodies, out _));
        foreach (var body in bodies) Assert.AreEqual(ground, body.State.Position.Z, 2e-4);
    }

    [TestMethod]
    public async Task DeeplyRaisedTerrainStillHoldsTheWholeState()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = new LooseBodyFleet(); Assert.IsTrue(fleet.TryQueueAdd(Body(true, 0, 16.25), Settings, out _));
        await run.Settle(fleet, 1);
        var before = new LooseBodySnapshot[1]; Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, before, out _));
        // The center stays outside, but half a radius does not clear the ground: the second sweep refuses the lift.
        await run.ReplaceTerrain(200, 2, 1000); using var next = await run.Open();
        await run.Commit(fleet, run.Plan(fleet));
        var after = new LooseBodySnapshot[1]; Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, after, out _));
        Assert.AreEqual(before[0].State, after[0].State);
        Assert.AreEqual(VolumeQueryStatus.InitialOverlap, after[0].LastStatus);
        Assert.AreEqual(1, fleet.Statistics.HeldBodies); Assert.AreEqual(2, fleet.Statistics.Sweeps);
        // A failed recovery is remembered like any other failed step.
        await run.Begin(); await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(1, fleet.Statistics.CachedHolds); Assert.AreEqual(0, fleet.Statistics.ExecutedSweeps);
        Assert.AreEqual(2, fleet.Statistics.Sweeps);
    }
}
