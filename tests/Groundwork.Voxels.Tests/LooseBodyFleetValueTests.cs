using Groundwork.Core;
using Groundwork.Core.Tests;

namespace Groundwork.Voxels.Tests;

public sealed partial class LooseBodyFleetTests
{
    [TestMethod]
    public async Task ValueCommitKeepsImmutableRootAndPromotesExactlyOnePendingFleet()
    {
        var fleet = new LooseBodyFleet();
        using var run = new Run(fleet); await run.Publish(); using var frame = await run.Open();
        Assert.IsFalse(fleet.TryBindPublicationValues(run.Coordinator));
        Assert.IsFalse(new LooseBodyFleet().TryBindPublicationValues(run.Coordinator)); // registration closed
        Assert.IsTrue(fleet.TryQueueAdd(Body(false, 100000), Settings, out _));
        var root = run.World.Publication.Committed.Read().Root;
        var proposal = run.Plan(fleet);
        ulong revision = proposal.Stamp.Revision;
        var outcome = await run.FinalizeValues(fleet, proposal);
        Assert.AreSame(root, run.World.Publication.Committed.Read().Root);
        Assert.AreEqual(revision + 1, outcome.Stamp!.Value.Revision);
        Assert.IsTrue(fleet.TryAdopt(proposal, run.Coordinator, outcome));
        Assert.IsFalse(fleet.TryAdopt(proposal, run.Coordinator, outcome));
        Assert.AreEqual(1, fleet.Statistics.HeldBodies);
        var retained = fleet.Publication;
        CoreRuntimeFixture.PublishObserver(run.World, outcome.Stamp.Value, 1);
        await run.Begin();
        Assert.IsFalse(fleet.TryAdopt(proposal, run.Coordinator, outcome));
        Assert.AreEqual(retained, fleet.Publication);
        await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(revision + 2, fleet.Publication.Stamp.Revision);
    }

    [TestMethod]
    public async Task ValueBindingRejectsSameFieldForeignCoordinatorAndCanceledPendingProposal()
    {
        var fleet = new LooseBodyFleet(); var other = new LooseBodyFleet();
        using var run = new Run(fleet); using var foreign = new Run(other);
        await run.Publish(); await foreign.Publish();
        using var frame = await run.Open(); using var otherFrame = await foreign.Open();
        Assert.IsTrue(fleet.TryQueueAdd(Body(), Settings, out _));
        var proposal = run.Plan(fleet);
        var otherProposal = foreign.Plan(other);
        var foreignRequest = new BarrierRequest(foreign.World.Publication.Committed.Read().Stamp, foreign.Tick, BarrierKind.CommitResults);
        Assert.AreEqual(BorrowDrainStatus.Drained, await foreign.World.Publication.Borrow.CloseAndDrainAsync(foreignRequest, foreign.World.CreateBorrowedDrainDeadline()));
        Assert.AreEqual(ValueCandidateSealStatus.Sealed, foreign.World.Publication.ValueCandidates!.SealCandidates(foreignRequest, out var foreignCandidates));
        Assert.IsFalse(fleet.TryStagePublication(foreignCandidates, proposal));
        Assert.IsTrue(other.TryStagePublication(foreignCandidates, otherProposal));
        Assert.AreEqual(ValuePreparationStatus.Prepared, foreign.World.Publication.ValuePreparation!.TryPrepare(foreignCandidates,
            foreign.World.Publication.Committed.Read().Root, foreign.World.State.Read().PendingFaultGeneration, [], default, out var foreignPrepared));
        var foreignOutcome = foreign.World.Publication.ValueFinalization!.TryFinalize(foreignPrepared);
        Assert.IsTrue(other.TryAdopt(otherProposal, foreign.Coordinator, foreignOutcome));
        var outcome = await run.FinalizeValues(fleet, proposal);
        Assert.IsFalse(fleet.TryAdopt(proposal, foreign.Coordinator, outcome));
        Assert.AreEqual(0, fleet.Statistics.Bodies);
        Assert.IsTrue(fleet.Cancel(proposal));
        Assert.IsFalse(fleet.TryAdopt(proposal, run.Coordinator, outcome));
        Assert.AreEqual(0, fleet.Statistics.Bodies);
        CoreRuntimeFixture.PublishObserver(run.World, outcome.Stamp!.Value, 1);
        await run.Begin(); await run.Commit(fleet, run.Plan(fleet));
        Assert.AreEqual(1, fleet.Statistics.Bodies);
    }

    [TestMethod]
    public async Task BoundFleetNeverUsesLegacyRootTicketAsParticipantEvidence()
    {
        var fleet = new LooseBodyFleet();
        using var run = new Run(fleet); await run.Publish(); using var frame = await run.Open();
        Assert.IsTrue(fleet.TryQueueAdd(Body(), Settings, out _));
        var proposal = run.Plan(fleet);
        var current = (VolumeWorldRoot)run.World.Publication.Committed.Read().Root;
        var next = current.WithState(new Root(current.World, proposal));
        var candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
        var permit = run.World.Publication.RootChanges.TryReserve(candidates, next); Assert.IsNotNull(permit);
        var prepared = run.World.Publication.Preparation.TryPrepare(new(candidates, next,
            run.World.State.Read().PendingFaultGeneration, [], permit)).Publication; Assert.IsNotNull(prepared);
        var outcome = run.World.Publication.Finalization.TryFinalize(prepared);
        Assert.AreEqual(BarrierStatus.Committed, outcome.Status);
        Assert.IsFalse(fleet.TryAdopt(proposal, run.Coordinator, outcome));
        Assert.AreEqual(0, fleet.Statistics.Bodies);
    }

    [TestMethod]
    public async Task RebaseAndEditedGenerationRejectDelayedValueAdoptionAndKeepLastValidState()
    {
        var fleet = new LooseBodyFleet();
        using var run = new Run(fleet); await run.Publish();
        using (await run.Open())
        {
            Assert.IsTrue(fleet.TryQueueAdd(Body(), Settings, out _));
            await run.Commit(fleet, run.Plan(fleet)); await run.Begin();
            var old = fleet.Publication;
            var proposal = run.Plan(fleet);
            var outcome = await run.FinalizeValues(fleet, proposal);
            Assert.IsTrue(run.Coordinator.View.Frame.TryRebase(new(100, 0, 0), out var rebased));
            run.Coordinator.ChangeView(rebased, run.Coordinator.View.RendererEpoch);
            Assert.IsFalse(fleet.TryAdopt(proposal, run.Coordinator, outcome));
            Assert.AreEqual(old, fleet.Publication);
            Assert.IsTrue(fleet.Cancel(proposal));
            CoreRuntimeFixture.PublishObserver(run.World, outcome.Stamp!.Value, 1);
        }
        await run.ReplaceTerrain(1, 2);
        using (await run.Open())
        {
            var current = run.Plan(fleet);
            Assert.AreEqual(2UL, current.Terrain.TerrainRevision);
            await run.Commit(fleet, current);
            Assert.AreEqual(1, fleet.Statistics.Bodies);
        }
    }

    [TestMethod]
    public void ValueEncodingCopiesEveryIdentityWithoutPaddingHashOrTruncation()
    {
        var fleet = new LooseBodyFleet();
        var terrain = new VolumePublicationInfo(1, 2, new(3, 4, PlanetLocalFrame.Create(new(16, 24, 32))),
            new(-5, 6, 7), 8, new string('a', 64));
        var nonce = Guid.Parse("aaec235d-4893-4f4d-b92c-dba335bec562");
        var proposal = new LooseBodyFleetProposal(fleet, 9, new(new(10), 11, BarrierKind.BeginTick, 12, 13), terrain, nonce);
        byte[] expected = new byte[LooseBodyFleet.PublicationPayloadBytes];
        Assert.IsTrue(LooseBodyFleet.EncodeProposal(proposal, expected));
        var variants = new[]
        {
            new LooseBodyFleetProposal(fleet, 10, proposal.Stamp, terrain, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp with { World = new(11) }, terrain, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp with { Tick = 12 }, terrain, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp with { Kind = BarrierKind.CommitResults }, terrain, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp with { Epoch = 13 }, terrain, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp with { Revision = 14 }, terrain, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp, terrain, Guid.NewGuid()),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp, terrain with { Generation = 2 }, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp, terrain with { TerrainRevision = 3 }, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp, terrain with { View = terrain.View with { RendererEpoch = 4 } }, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp, terrain with { View = terrain.View with { View = 5 } }, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp, terrain with { View = terrain.View with { Frame = PlanetLocalFrame.Create(new(24, 24, 32)) } }, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp, terrain with { Minimum = new(-6, 6, 7) }, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp, terrain with { Width = 9 }, nonce),
            new LooseBodyFleetProposal(fleet, 9, proposal.Stamp, terrain with { PlanIdentity = new string('a', 63) + 'b' }, nonce)
        };
        foreach (var variant in variants)
        {
            byte[] actual = new byte[expected.Length];
            Assert.IsTrue(LooseBodyFleet.EncodeProposal(variant, actual));
            Assert.IsFalse(expected.AsSpan().SequenceEqual(actual));
        }
        Assert.IsFalse(LooseBodyFleet.EncodeProposal(new(fleet, 9, proposal.Stamp, terrain with { PlanIdentity = new string('é', 64) }, nonce), expected));
        Assert.IsFalse(LooseBodyFleet.EncodeProposal(new(fleet, 9, proposal.Stamp, terrain with { PlanIdentity = new string('a', 65) }, nonce), expected));
    }
}
