namespace Groundwork.Voxels.Tests;

public sealed partial class LooseBodyFleetTests
{
    private static readonly LooseSphereSettings Rough = new(.25, .8, .2);

    private static LooseBodySnapshot[] Read(LooseBodyFleet fleet)
    {
        var bodies = new LooseBodySnapshot[fleet.Statistics.Bodies];
        Assert.IsTrue(fleet.CopySnapshot(fleet.Publication, bodies, out _));
        return bodies;
    }

    // Deepest overlap of any pair, as a share of the summed radii.
    private static double Overlap(LooseBodySnapshot[] bodies)
    {
        double deepest = 0;
        for (int i = 0; i < bodies.Length; i++)
            for (int j = 0; j < i; j++)
            {
                double radii = bodies[i].Settings.Radius + bodies[j].Settings.Radius;
                var offset = new CollisionVector(bodies[i].State.Position) - new CollisionVector(bodies[j].State.Position);
                deepest = Math.Max(deepest, 1 - offset.Length / radii);
            }
        return deepest;
    }

    private static void QueueHeap(LooseBodyFleet fleet, int count)
    {
        // Rocks fall in layers of nine. Gravity points at the origin, so the level ground collects them at x = y = 0.
        for (int i = 0; i < count; i++)
        {
            var body = Body(false, (i % 3 - 1) * .55 + i * .003, 16.6 + i / 9 * .6);
            Assert.IsTrue(fleet.TryQueueAdd(body with { Position = body.Position with { Y = (i / 3 % 3 - 1) * .55 - i * .002 } }, Rough, out _));
        }
    }

    private static async Task<int> Rest(Run run, LooseBodyFleet fleet, int expected)
    {
        for (int tick = 1; tick <= 1800; tick++)
        {
            await run.Commit(fleet, run.Plan(fleet));
            if (fleet.Statistics.Sleeping == expected && fleet.Statistics.WakeDebt == 0) return tick;
            await run.Begin();
        }
        Assert.Fail($"Only {fleet.Statistics.Sleeping} of {expected} bodies came to rest, {fleet.Statistics.WakeDebt} wait for a recheck.");
        return 0;
    }

    [TestMethod]
    public void BodyContactsAreOptionalAndSerial()
    {
        Assert.IsFalse(new LooseBodyFleet().BodyContacts);
        Assert.IsFalse(LooseBodyFleet.CreateWithOriginalContact().BodyContacts);
        var fleet = LooseBodyFleet.CreateWithBodyContacts();
        Assert.IsTrue(fleet.BodyContacts); Assert.IsTrue(fleet.ProjectedContact);
        using var run = new Run();
        Assert.ThrowsExactly<InvalidOperationException>(() => fleet.CreateBatchAdapter(run.Coordinator));
        Assert.IsLessThanOrEqualTo(270L * 1024, LooseBodyFleet.BodyContactStorageBytes);
    }

    [TestMethod]
    public async Task BodiesThatNeverMeetMoveExactlyAsWithoutBodyContacts()
    {
        using var run = new Run(); using var plainRun = new Run(); await run.Publish(); await plainRun.Publish();
        using var frame = await run.Open(); using var plainFrame = await plainRun.Open();
        var fleet = LooseBodyFleet.CreateWithBodyContacts(); var plain = new LooseBodyFleet();
        for (int i = 0; i < 6; i++)
        {
            var body = Body(false, i * 1.5 - 4, 17 + i * .1);
            Assert.IsTrue(fleet.TryQueueAdd(body, Settings, out _)); Assert.IsTrue(plain.TryQueueAdd(body, Settings, out _));
        }
        for (int tick = 0; tick < 40; tick++)
        {
            if (tick > 0) { await run.Begin(); await plainRun.Begin(); }
            await run.Commit(fleet, run.Plan(fleet)); await plainRun.Commit(plain, plainRun.Plan(plain));
            CollectionAssert.AreEqual(Read(plain), Read(fleet)); Assert.AreEqual(plain.Statistics, fleet.Statistics);
        }
    }

    [TestMethod]
    public async Task HeapSettlesSleepsAndReplaysExactly()
    {
        using var run = new Run(); using var twinRun = new Run(); await run.Publish(); await twinRun.Publish();
        using var frame = await run.Open(); using var twinFrame = await twinRun.Open();
        var fleet = LooseBodyFleet.CreateWithBodyContacts(); var twin = LooseBodyFleet.CreateWithBodyContacts();
        QueueHeap(fleet, 36); QueueHeap(twin, 36);
        double deepest = 0; int ticks = 0;
        do
        {
            if (ticks > 0) { await run.Begin(); await twinRun.Begin(); }
            await run.Commit(fleet, run.Plan(fleet)); await twinRun.Commit(twin, twinRun.Plan(twin));
            var bodies = Read(fleet);
            CollectionAssert.AreEqual(Read(twin), bodies); Assert.AreEqual(twin.Statistics, fleet.Statistics);
            Assert.AreEqual(0, fleet.Statistics.HeldBodies); Assert.AreEqual(0, fleet.Statistics.DroppedBodyContacts);
            Assert.IsLessThanOrEqualTo(2 * 36, fleet.Statistics.Sweeps);
            deepest = Math.Max(deepest, Overlap(bodies));
        } while (++ticks < 1800 && fleet.Statistics.Sleeping < 36);
        var rest = Read(fleet);
        Assert.AreEqual(36, fleet.Statistics.Sleeping);
        Assert.IsLessThan(.1, deepest); Assert.IsLessThan(.02, Overlap(rest));
        // A heap, not a single layer: some rocks rest on others.
        Assert.IsGreaterThan(5, rest.Count(b => b.State.Position.Z > 16.4));
        await run.Begin(); await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(0, fleet.Statistics.Sweeps); Assert.AreEqual(0, fleet.Statistics.BodyContacts);
    }

    [TestMethod]
    public async Task RemovingACarrierWakesTheBodyAbove()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = LooseBodyFleet.CreateWithBodyContacts();
        Assert.IsTrue(fleet.TryQueueAdd(Body(false, 0, 16.25), Rough, out var carrier));
        Assert.IsTrue(fleet.TryQueueAdd(Body(false, 0, 16.75), Rough, out var above));
        await run.Settle(fleet, 2);
        Assert.AreEqual(16.75, Read(fleet)[1].State.Position.Z, .01);
        await run.Begin();
        Assert.IsTrue(fleet.TryQueueRemove(carrier));
        await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(1, fleet.Statistics.Active);
        await run.Begin(); await run.Settle(fleet, 1);
        Assert.AreEqual(above, Read(fleet)[0].Id); Assert.AreEqual(16.25, Read(fleet)[0].State.Position.Z, .01);
    }

    [TestMethod]
    [DataRow(.2, false)]
    [DataRow(4, true)]
    public async Task OnlyARealImpactWakesASleeper(double speed, bool wakes)
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = LooseBodyFleet.CreateWithBodyContacts();
        Assert.IsTrue(fleet.TryQueueAdd(Body(false, 0, 16.25), Rough, out _));
        await run.Settle(fleet, 1); await run.Begin();
        var before = Read(fleet)[0];
        Assert.IsTrue(fleet.TryQueueAdd(Body(false, 0, 16.7501) with { Velocity = new(0, 0, wakes ? -speed : 0) }, Rough, out _));
        bool woke = false;
        for (int tick = 0; tick < 40; tick++)
        {
            if (tick > 0) await run.Begin();
            await run.Commit(fleet, run.Plan(fleet));
            woke |= !Read(fleet)[0].State.Sleeping;
            Assert.IsLessThan(.05, Overlap(Read(fleet)));
        }
        Assert.AreEqual(wakes, woke);
        if (!wakes) Assert.AreEqual(before.State, Read(fleet)[0].State);
    }

    [TestMethod]
    public async Task FastBodyPushesTheNextOneAndDoesNotPassThroughIt()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = LooseBodyFleet.CreateWithBodyContacts();
        var smooth = new LooseSphereSettings(.25, 0, 1);
        Assert.IsTrue(fleet.TryQueueAdd(Body(false, -4, 20) with { Velocity = new(100, 0, 0) }, smooth, out _));
        for (int i = 0; i < 3; i++) Assert.IsTrue(fleet.TryQueueAdd(Body(false, i * .6, 20), smooth, out _));
        for (int tick = 0; tick < 12; tick++)
        {
            if (tick > 0) await run.Begin();
            await run.Commit(fleet, run.Plan(fleet));
            var bodies = Read(fleet);
            for (int i = 1; i < bodies.Length; i++) Assert.IsLessThan(bodies[i].State.Position.X, bodies[i - 1].State.Position.X);
        }
        Assert.IsGreaterThan(90, Read(fleet)[3].State.Velocity.X);
    }

    [TestMethod]
    public async Task HeapWakesWhenItsGroundIsLowered()
    {
        using var run = new Run(); await run.Publish();
        var fleet = LooseBodyFleet.CreateWithBodyContacts();
        QueueHeap(fleet, 18);
        using (await run.Open()) for (int tick = 0; tick < 1800 && fleet.Statistics.Sleeping < 18; tick++)
            { if (tick > 0) await run.Begin(); await run.Commit(fleet, run.Plan(fleet)); }
        Assert.AreEqual(18, fleet.Statistics.Sleeping);
        await run.ReplaceTerrain(-1, 2);
        using var frame = await run.Open();
        for (int tick = 0; tick < 1800; tick++)
        {
            if (tick > 0) await run.Begin();
            await run.Commit(fleet, run.Plan(fleet));
            Assert.IsLessThan(.1, Overlap(Read(fleet)));
            if (tick > 60 && fleet.Statistics.Sleeping == 18) break;
        }
        Assert.AreEqual(18, fleet.Statistics.Sleeping);
        Assert.AreEqual(15.25, Read(fleet).Min(b => b.State.Position.Z), .01);
    }

    [TestMethod]
    public async Task SavedHeapSettlesAgainInPlace()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var fleet = LooseBodyFleet.CreateWithBodyContacts();
        QueueHeap(fleet, 36);
        await Rest(run, fleet, 36);
        var saved = Read(fleet);
        var restored = LooseBodyFleet.CreateWithBodyContacts();
        Assert.IsTrue(restored.TryQueueRestore(saved));
        await run.Begin(); await Rest(run, restored, 36);
        var again = Read(restored);
        for (int i = 0; i < saved.Length; i++)
        {
            var moved = new CollisionVector(again[i].State.Position) - new CollisionVector(saved[i].State.Position);
            // Rocks on the ground can roll on towards the level center, as in the default fleet. Carried ones stay.
            Assert.IsLessThan(saved[i].State.Position.Z > 16.3 ? .01 : .25, moved.Length, $"rock {i}");
        }
        Assert.IsLessThan(.02, Overlap(again));
    }

    [TestMethod]
    public async Task OverlappingRocksOfAnOlderSaveMoveApart()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        // The default fleet lets rocks rest inside each other.
        var plain = new LooseBodyFleet();
        for (int i = 0; i < 5; i++) Assert.IsTrue(plain.TryQueueAdd(Body(true, i * .02, 16.25), Rough, out _));
        await run.Settle(plain, 5);
        Assert.IsGreaterThan(.9, Overlap(Read(plain)));
        var fleet = LooseBodyFleet.CreateWithBodyContacts();
        Assert.IsTrue(fleet.TryQueueRestore(Read(plain)));
        await run.Begin(); await run.Settle(fleet, 5);
        Assert.IsLessThan(.02, Overlap(Read(fleet)));
        foreach (var body in Read(fleet)) Assert.IsGreaterThan(16.249, body.State.Position.Z);
    }

    [TestMethod]
    public async Task CancelledContactStepsChangeNothingAndWarmedStepsAllocateNothing()
    {
        using var run = new Run(); using var twinRun = new Run(); await run.Publish(); await twinRun.Publish();
        using var frame = await run.Open(); using var twinFrame = await twinRun.Open();
        var fleet = LooseBodyFleet.CreateWithBodyContacts(); var twin = LooseBodyFleet.CreateWithBodyContacts();
        QueueHeap(fleet, 36); QueueHeap(twin, 36);
        for (int tick = 0; tick < 120; tick++)
        {
            if (tick > 0) { await run.Begin(); await twinRun.Begin(); }
            Assert.IsTrue(fleet.Cancel(run.Plan(fleet)));
            _ = GC.GetAllocatedBytesForCurrentThread(); long before = GC.GetAllocatedBytesForCurrentThread();
            var proposal = run.Plan(fleet);
            if (tick > 60) Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);
            await run.Commit(fleet, proposal); await twinRun.Commit(twin, twinRun.Plan(twin));
            CollectionAssert.AreEqual(Read(twin), Read(fleet));
        }
        Assert.IsGreaterThan(20, fleet.Statistics.BodyContacts);
    }
}
