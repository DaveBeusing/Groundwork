using System.Reflection;

namespace Groundwork.Core.Tests;

[TestClass]
public sealed class CommittedCutLifetimeTests
{
    [TestMethod]
    public async Task BoundCutSurvivesStopAndCustodyUntilAuthorizedRelease()
    {
        using var fixture = new CoreRuntimeFixture();
        var world = fixture.OpenWorld();
        await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(world, 1, BarrierKind.BeginTick);
        var cut = world.Publication.TryReserveCommitResultsCut(1);
        Assert.IsNotNull(cut);
        Assert.IsNull(cut.Read());
        var stamp = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(world, 1, BarrierKind.CommitResults);
        var publication = cut.Read();
        Assert.IsNotNull(publication);
        Assert.AreEqual(stamp, publication.Value.Stamp);
        Assert.AreSame(world.Publication.Committed.Read().Root, publication.Value.Root);

        using var owner = world.Ownership.TryTrack(new object());
        Assert.IsNotNull(owner);
        var deadline = fixture.Runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        Assert.AreEqual(publication, cut.Read());
        Assert.AreEqual(ShutdownSettlement.Pending, fixture.Runtime.SettleStop());
        Assert.AreEqual(publication, cut.Read());
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.IsTrue(deadline.IsExpired(fixture.Clock));
        Assert.AreEqual(ShutdownSettlement.Custody, fixture.Runtime.SettleStop());
        Assert.AreEqual(publication, cut.Read());
        Assert.AreEqual(publication, RetainedPublication(cut));
        Assert.IsNull(fixture.Budget.TryReserveRuntime(CoreRuntimeFixture.Quota));

        owner.Dispose();
        Assert.AreEqual(ShutdownSettlement.Released, fixture.Runtime.SettleStop());
        Assert.IsNull(cut.Read());
        Assert.IsNull(RetainedPublication(cut));
        Assert.IsTrue(IsDetached(cut));
        cut.Release();
        cut.Release();
        Assert.IsNull(cut.Read());
        using var next = fixture.Budget.TryReserveRuntime(CoreRuntimeFixture.Quota);
        Assert.IsNotNull(next);
    }

    [TestMethod]
    public async Task ExplicitReleaseIsIdempotentAndCannotDetachReplacementCut()
    {
        using var fixture = new CoreRuntimeFixture();
        var world = fixture.OpenWorld();
        await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(world, 1, BarrierKind.BeginTick);
        var first = world.Publication.TryReserveCommitResultsCut(1);
        Assert.IsNotNull(first);
        var firstCommitStamp = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(world, 1, BarrierKind.CommitResults);
        Assert.IsNotNull(first.Read());
        first.Release();
        first.Release();
        Assert.IsNull(first.Read());
        Assert.IsNull(RetainedPublication(first));

        CoreRuntimeFixture.PublishObserver(world, firstCommitStamp, 1);
        await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(world, 2, BarrierKind.BeginTick);
        var replacement = world.Publication.TryReserveCommitResultsCut(2);
        Assert.IsNotNull(replacement);
        first.Release();
        var stamp = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(world, 2, BarrierKind.CommitResults);
        Assert.AreEqual(stamp, replacement.Read()?.Stamp);
        first.Release();
        Assert.AreEqual(stamp, replacement.Read()?.Stamp);
        replacement.Release();
        Assert.IsNull(replacement.Read());
        Assert.IsNull(RetainedPublication(replacement));
    }

    [TestMethod]
    public async Task UnboundCutIsDetachedByAuthorizedRelease()
    {
        using var fixture = new CoreRuntimeFixture();
        var world = fixture.OpenWorld();
        await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(world, 1, BarrierKind.BeginTick);
        var cut = world.Publication.TryReserveCommitResultsCut(1);
        Assert.IsNotNull(cut);
        fixture.Runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        Assert.AreEqual(ShutdownSettlement.Released, fixture.Runtime.SettleStop());
        Assert.IsNull(cut.Read());
        Assert.IsNull(RetainedPublication(cut));
        Assert.IsTrue(IsDetached(cut));
        cut.Release();
        cut.Release();
        Assert.IsNull(cut.Read());
    }

    private static bool IsDetached(CommittedCut cut)
    {
        var owner = typeof(CommittedCut).GetField("_owner", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(cut)!;
        return owner.GetType().GetField("_committedCut", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(owner) is null;
    }
    // Verify that a retained handle no longer roots the publication; Read alone only
    // proves detachment from the authority, not clearing of the handle's backing field.
    private static CommittedWorldView? RetainedPublication(CommittedCut cut) =>
        (CommittedWorldView?)typeof(CommittedCut)
            .GetProperty("Publication", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(cut);
}
