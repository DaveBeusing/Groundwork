namespace Groundwork.Voxels.Tests;

public sealed partial class LooseBodyFleetTests
{
    [TestMethod]
    public void ProjectedContactIsTheDefaultSerialAndRequiresCoherentCache()
    {
        Assert.IsTrue(new LooseBodyFleet().ProjectedContact);
        Assert.IsFalse(LooseBodyFleet.CreateWithOriginalContact().ProjectedContact);
        Assert.IsFalse(new LooseBodyFleet(true, false, true).ProjectedContact);
        var fleet = LooseBodyFleet.CreateWithProjectedContact();
        Assert.IsTrue(fleet.ProjectedContact);
        using var run = new Run();
        Assert.ThrowsExactly<InvalidOperationException>(() => fleet.CreateBatchAdapter(run.Coordinator));
    }

    [TestMethod]
    public async Task ProjectedContactIsDeterministicNeverHoldsAndRestsWhereOriginalContactRests()
    {
        using var run = new Run(); using var twinRun = new Run(); using var originalRun = new Run();
        await run.Publish(); await twinRun.Publish(); await originalRun.Publish();
        var projected = LooseBodyFleet.CreateWithProjectedContact(); var twin = new LooseBodyFleet(true, true, true);
        var original = LooseBodyFleet.CreateWithOriginalContact();
        var bodies = new[] { Body(false, 0, 16.3), Body(false, 1, 18), Body(false, 2, 20), Body(false, 3, 17.1) };
        foreach (var body in bodies)
        {
            Assert.IsTrue(projected.TryQueueAdd(body, Settings, out _)); Assert.IsTrue(twin.TryQueueAdd(body, Settings, out _));
            Assert.IsTrue(original.TryQueueAdd(body, Settings, out _));
        }
        var a = new LooseBodySnapshot[bodies.Length]; var b = new LooseBodySnapshot[bodies.Length]; var o = new LooseBodySnapshot[bodies.Length];
        for (int epoch = 0; epoch < 3; epoch++)
        {
            using (await run.Open()) using (await twinRun.Open()) using (await originalRun.Open())
                for (int tick = 0; tick < 48; tick++)
                {
                    if (tick > 0) { await run.Begin(); await twinRun.Begin(); await originalRun.Begin(); }
                    await run.Commit(projected, run.Plan(projected)); await twinRun.Commit(twin, twinRun.Plan(twin));
                    await originalRun.Commit(original, originalRun.Plan(original));
                    Assert.IsTrue(projected.CopySnapshot(projected.Publication, a, out _));
                    Assert.IsTrue(twin.CopySnapshot(twin.Publication, b, out _));
                    CollectionAssert.AreEqual(b, a); Assert.AreEqual(twin.Statistics, projected.Statistics);
                    // Terrain replacement may move the surface into resting bodies (InitialOverlap);
                    // that hold is shared with the original contact. Budget holds must vanish.
                    Assert.AreEqual(a.Count(s => s.LastStatus is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)), projected.Statistics.HeldBodies);
                    Assert.AreEqual(original.Statistics.HeldBodies, projected.Statistics.HeldBodies);
                    Assert.IsLessThanOrEqualTo(2 * bodies.Length, projected.Statistics.ExecutedSweeps);
                    foreach (var s in a) Assert.AreNotEqual(VolumeQueryStatus.BudgetExceeded, s.LastStatus);
                }
            Assert.IsTrue(original.CopySnapshot(original.Publication, o, out _));
            for (int i = 0; i < bodies.Length; i++)
            {
                var p = a[i].State.Position; var q = o[i].State.Position;
                double gap = Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y) + (p.Z - q.Z) * (p.Z - q.Z));
                Assert.IsLessThanOrEqualTo(.01, gap, $"epoch {epoch} body {i}: projected {p} original {q}");
            }
            if (epoch == 0) { await run.ReplaceTerrain(0, 1); await twinRun.ReplaceTerrain(0, 1); await originalRun.ReplaceTerrain(0, 1); }
            if (epoch == 1) { await run.ReplaceTerrain(1, 2); await twinRun.ReplaceTerrain(1, 2); await originalRun.ReplaceTerrain(1, 2); }
        }
    }
}
