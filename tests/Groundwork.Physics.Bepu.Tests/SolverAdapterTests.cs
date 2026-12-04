using Groundwork.Voxels;

namespace Groundwork.Physics.Bepu.Tests;

[TestClass]
public sealed class SolverAdapterTests
{
    [TestMethod]
    public void EqualMassSphereContactConservesLinearMomentumAndStopsNormalApproach()
    {
        using var host = new SolverPrototypeHost();
        SolverBody[] bodies = [SolverFixtures.Body(100, SolverShapeKind.Sphere), SolverFixtures.Body(200, SolverShapeKind.Sphere)];
        host.SetStates([SolverFixtures.State(bodies[0], new(-0.55, 0, 18), new(1, 0, 0)), SolverFixtures.State(bodies[1], new(0.55, 0, 18), new(-1, 0, 0))]);
        bool contacted = false;
        for (int i = 0; i < 12; i++)
        {
            Assert.AreEqual(SolverStatus.Ready, host.Advance(bodies));
            foreach (var contact in host.ContactValues)
            {
                contacted = true; Assert.AreEqual(100UL, contact.BodyA); Assert.AreEqual(200UL, contact.BodyB);
                Assert.IsLessThan(-0.9, contact.Normal.X); Near(1, Length(contact.Normal), 1e-4);
                Assert.IsLessThan(0.05, Math.Abs(contact.Position.X));
            }
        }
        Assert.IsTrue(contacted);
        Near(0, host.States.Sum(s => s.LinearMomentum.X), 1e-4);
        Assert.IsLessThan(0.05, Math.Abs(host.States[0].LinearMomentum.X));
        Assert.IsGreaterThan(0.99, host.States[1].Anchor.X - host.States[0].Anchor.X);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(4)]
    public void BoxesAndCompoundsRestOnAuthoritativeTerrainWithBoundedContacts(int parts)
    {
        using var host = new SolverPrototypeHost();
        SolverBody[] bodies = [SolverFixtures.Body(100, parts: parts)];
        double height = parts == 1 ? 16.5 : 16.125;
        host.SetStates([SolverFixtures.State(bodies[0], new(0, 0, height))]);
        bool contacted = false;
        for (int i = 0; i < 90; i++)
        {
            Assert.AreEqual(SolverStatus.Ready, host.Advance(bodies, new(0, 0, -1)));
            foreach (var contact in host.ContactValues)
            {
                if (contact.BodyA != 0) continue;
                contacted = true; Assert.AreEqual(100UL, contact.BodyB); Assert.IsLessThan(-0.8, contact.Normal.Z);
                Assert.IsLessThan(0.05, Math.Abs(contact.Position.Z - 16));
            }
        }
        Assert.IsTrue(contacted);
        Near(height, host.States[0].Anchor.Z, 0.03);
        Assert.IsLessThan(0.1, Math.Abs(AggregateDynamics.GetLinearVelocity(bodies[0].Definition, host.States[0]).Z));
        Assert.IsLessThanOrEqualTo(SolverAdapter.MaximumContacts, host.Contacts);
    }

    [TestMethod]
    public void BallSocketRetainsItsWorldAnchorUnderOpposedTangentialVelocities()
    {
        using var harness = new SolverReplayHarness("constraint");
        for (int i = 0; i < 120; i++) Assert.AreEqual(SolverStatus.Ready, harness.Advance(i));
        var a = harness.Host.States[0]; var b = harness.Host.States[1];
        var anchorA = Add(a.Anchor, Rotate(a.Orientation, new(0.5, 0, 0)));
        var anchorB = Add(b.Anchor, Rotate(b.Orientation, new(-0.5, 0, 0)));
        Assert.IsLessThan(0.02, Length(Subtract(anchorA, anchorB)));
    }

    [TestMethod]
    public void RotatedFullTensorTransfersWorldForceAndTorqueWithoutChangingTheMassModel()
    {
        AggregateElement[] elements = [new(100, 3, new(-1, -0.5, -0.5), new(0.4, 0.6, 0.8), PlanetFlightOrientation.Identity),
            new(101, 5, new(1, 0.5, 0.5), new(0.4, 0.6, 0.8), PlanetFlightOrientation.Identity)];
        Assert.IsTrue(AggregateConstruction.TryBuild(elements, [new(100, 101)], out var definitions, out _));
        var definition = definitions[0]; var inertia = definition.MassProperties.Inertia;
        Assert.AreNotEqual(0d, inertia.XY); Assert.AreNotEqual(0d, inertia.XZ); Assert.AreNotEqual(0d, inertia.YZ);
        var body = new SolverBody(definition);
        Assert.IsTrue(AggregateDynamics.TryCreateState(definition, new(0, 0, 24), new(0.5, 0.5, 0.5, 0.5),
            default, new(0.01, -0.02, 0.03), out var initial));
        var wrench = new AggregateWrench(new(3, 4, 5), new(0.01, -0.02, 0.03));
        using var host = new SolverPrototypeHost(); host.SetStates([initial]);
        Assert.AreEqual(SolverStatus.Ready, host.Advance([body], wrenches: [wrench]));
        var final = host.States[0];
        Near(initial.LinearMomentum.X + 3d / 60, final.LinearMomentum.X, 1e-5);
        Near(initial.LinearMomentum.Y + 4d / 60, final.LinearMomentum.Y, 1e-5);
        Near(initial.LinearMomentum.Z + 5d / 60, final.LinearMomentum.Z, 1e-5);
        Near(initial.AngularMomentum.X + 0.01 / 60, final.AngularMomentum.X, 1e-5);
        Near(initial.AngularMomentum.Y - 0.02 / 60, final.AngularMomentum.Y, 1e-5);
        Near(initial.AngularMomentum.Z + 0.03 / 60, final.AngularMomentum.Z, 1e-5);
        Assert.AreEqual(0, host.Contacts);
    }

    [TestMethod]
    public void PauseAndRejectedPublicationRetryFromTheSameCommittedState()
    {
        using var reference = new SolverPrototypeHost(); using var host = new SolverPrototypeHost();
        SolverBody[] bodies = [SolverFixtures.Body(100)];
        var initial = SolverFixtures.State(bodies[0], new(0, 0, 18), new(0.1, 0, 0));
        reference.SetStates([initial]); host.SetStates([initial]);
        Assert.AreEqual(SolverStatus.Paused, host.Advance(bodies, pause: true)); Assert.AreEqual(initial, host.States[0]);
        Assert.AreEqual(SolverStatus.Ready, host.Advance(bodies, forceReadRejection: true)); Assert.AreEqual(initial, host.States[0]);
        Assert.AreEqual(SolverStatus.Ready, reference.Advance(bodies)); Assert.AreEqual(SolverStatus.Ready, host.Advance(bodies));
        Assert.AreEqual(reference.States[0], host.States[0]);
    }

    [TestMethod]
    public void RejectedContactProposalDoesNotRetainWarmstartHistory()
    {
        using var reference = new SolverPrototypeHost(); using var host = new SolverPrototypeHost();
        SolverBody[] bodies = [SolverFixtures.Body(100, parts: 4)];
        var initial = SolverFixtures.State(bodies[0], new(0, 0, 16.125));
        reference.SetStates([initial]); host.SetStates([initial]);
        Assert.AreEqual(SolverStatus.Ready, host.Advance(bodies, new(0, 0, -1), forceReadRejection: true));
        Assert.AreEqual(initial, host.States[0]); Assert.AreEqual(initial, host.CommittedStates[0]); Assert.IsGreaterThan(0, host.Last.ContactCount);
        Assert.AreEqual(SolverStatus.Ready, host.Advance(bodies, new(0, 0, -1)));
        Assert.AreEqual(SolverStatus.Ready, reference.Advance(bodies, new(0, 0, -1)));
        Assert.AreEqual(reference.States[0], host.States[0]);
    }

    [TestMethod]
    public void TicketsAreOwnerBoundSingleUseAndLateTerrainChecked()
    {
        using var first = new SolverPrototypeHost(); using var second = new SolverPrototypeHost();
        SolverBody[] bodies = [SolverFixtures.Body(100)]; var initial = SolverFixtures.State(bodies[0], new(0, 0, 18));
        first.SetStates([initial]); second.SetStates([initial]);
        var a = first.ProposeOnly(bodies, default, null, false, false, out var aRead);
        _ = second.ProposeOnly(bodies, default, null, false, false, out var bRead);
        var output = new AggregateBodyState[1]; var contacts = new SolverContact[1024];
        Assert.IsFalse(second.Copy(a, bRead, output, contacts));
        Assert.IsTrue(first.Copy(a, aRead, output, contacts)); Assert.IsFalse(first.Copy(a, aRead, output, contacts));
        a = first.ProposeOnly(bodies, default, null, false, false, out aRead);
        Assert.IsFalse(first.Copy(a, VolumePhysicsReadStatus.CoverageUnavailable, output, contacts));
        Assert.IsFalse(first.Copy(a, aRead, output, contacts));
        a = first.ProposeOnly(bodies, default, null, false, false, out aRead);
        first.ReplaceTerrain(17);
        Assert.IsFalse(first.Copy(a, aRead, output, contacts));
        a = first.ProposeOnly(bodies, default, null, false, false, out aRead);
        first.Terrain.Stop(); Assert.IsFalse(first.Copy(a, aRead, output, contacts));
    }

    [TestMethod]
    public void InvalidAndOverCapacityRequestsDoNotAdvanceOrPublish()
    {
        using var adapter = new SolverAdapter(); var body = SolverFixtures.Body(100);
        var state = SolverFixtures.State(body, new(0, 0, 18));
        Assert.AreEqual(SolverStatus.InvalidInput, adapter.Propose(default, [body], [state], default, default).Status);
        Assert.AreEqual(SolverStatus.InvalidInput, adapter.Propose(default, [body], [state with { Anchor = new(double.NaN, 0, 0) }], default, default).Status);
        Assert.AreEqual(SolverStatus.InvalidInput, adapter.Propose(default, [body with { Shape = SolverShapeKind.Sphere, SphereRadius = double.NaN }], [state], default, default).Status);
        Assert.AreEqual(SolverStatus.InvalidInput, adapter.Propose(default, [body], [state], default, new(double.PositiveInfinity, 0, 0)).Status);
        Assert.AreEqual(SolverStatus.CapacityExceeded, adapter.Propose(default, new SolverBody[17], new AggregateBodyState[17], default, default).Status);
        Assert.AreEqual(SolverStatus.CapacityExceeded, adapter.Propose(default, [body], [state], default, default, new SolverBallSocket[17]).Status);
        var large = SolverFixtures.Body(200, parts: 64);
        Assert.AreEqual(SolverStatus.CapacityExceeded, adapter.Propose(default, [large, body], [SolverFixtures.State(large, new(0, 0, 18)), state], default, default).Status);
        Assert.AreEqual(0UL, state.Tick);
    }

    [TestMethod]
    public void CombinedTerrainBudgetHoldsThenRetriesFromUnchangedCanonicalStates()
    {
        using var host = new SolverPrototypeHost(terrainHalfWidth: 24);
        using var reference = new SolverPrototypeHost();
        var bodies = new SolverBody[16]; var initial = new AggregateBodyState[16];
        for (int i = 0; i < bodies.Length; i++)
        {
            bodies[i] = SolverFixtures.Body((ulong)(i + 1) * 100, parts: 4);
            initial[i] = SolverFixtures.State(bodies[i], new((i % 4 - 1.5) * 1.5, (i / 4 - 1.5) * 1.5, 18));
        }
        host.SetStates(initial); reference.SetStates(initial);
        Assert.AreEqual(SolverStatus.CapacityExceeded, host.Advance(bodies));
        Assert.AreEqual(SolverAdapter.MaximumScannedTriangles, host.Last.ScannedTriangles);
        CollectionAssert.AreEqual(initial, host.States);
        CollectionAssert.AreEqual(initial, host.CommittedStates.ToArray());
        host.ReplaceTerrain(16, halfWidth: 8);
        Assert.AreEqual(SolverStatus.Ready, host.Advance(bodies));
        Assert.AreEqual(SolverStatus.Ready, reference.Advance(bodies));
        CollectionAssert.AreEqual(reference.States, host.States);
    }

    [TestMethod]
    public void RetentionCeilingsRejectInvalidOrImpossibleConstruction()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SolverAdapter(0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SolverAdapter(-1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SolverAdapter(1));
        using var adapter = new SolverAdapter();
        Assert.IsGreaterThan(0, adapter.PoolHighWaterBytes);
        Assert.AreEqual(adapter.PoolCapacityBytes, adapter.PoolHighWaterBytes);
    }

    [TestMethod]
    public void RetentionGrowthFaultDisposesWorkingContextWithoutAdoptingItsMotion()
    {
        using var probe = new SolverAdapter(); long initialCapacity = probe.PoolCapacityBytes;
        using var host = new SolverPrototypeHost(maximumRetainedPoolBytes: initialCapacity);
        SolverBody[] bodies = [SolverFixtures.Body(100, parts: 4)];
        var initial = SolverFixtures.State(bodies[0], new(0, 0, 16.125)); host.SetStates([initial]);
        Assert.AreEqual(SolverStatus.CapacityExceeded, host.Advance(bodies, new(0, 0, -1)));
        Assert.AreEqual(initial, host.States[0]); Assert.AreEqual(initial, host.CommittedStates[0]); Assert.AreEqual(0L, host.Adapter.PoolCapacityBytes);
        Assert.IsGreaterThan(initialCapacity, host.Adapter.PoolHighWaterBytes);
        Assert.AreEqual(SolverStatus.Disposed, host.Advance(bodies)); Assert.AreEqual(initial, host.States[0]);
    }

    [TestMethod]
    public void SingleOwnerAndDisposalAreEnforced()
    {
        using var adapter = new SolverAdapter(); Exception? failure = null;
        var thread = new Thread(() => { try { _ = adapter.PoolCapacityBytes; } catch (Exception ex) { failure = ex; } });
        thread.Start(); thread.Join(); Assert.IsInstanceOfType<InvalidOperationException>(failure);
        adapter.Dispose(); Assert.AreEqual(SolverStatus.Disposed, adapter.Propose(default, [], [], default, default).Status);
    }

    [TestMethod]
    public void TenThousandTickReplaysMatchPermutationAndRenderRebaseControls()
    {
        foreach (var scenario in SolverReplayHarness.Scenarios)
        {
            using var first = new SolverReplayHarness(scenario);
            using var second = new SolverReplayHarness(scenario, reverse: true, renderRebase: false);
            Assert.AreEqual(first.ReplayHash(), second.ReplayHash(), scenario);
            if (scenario == "edit-coverage") { Assert.AreEqual(20, first.Held); Assert.AreEqual(2UL, first.Host.States[0].Revision); }
            if (scenario == "rebase-pause") { Assert.AreEqual(100, first.Paused); Assert.IsGreaterThan(0, first.PhysicsOriginChanges); Assert.IsGreaterThan(0, first.RenderRebases); }
        }
    }

    [TestMethod]
    public void ContactGeneratedSpinOutsideAngularSurfaceDomainHoldsTheWholeProposal()
    {
        using var host = new SolverPrototypeHost();
        SolverBody[] bodies = [SolverFixtures.Body(100), SolverFixtures.Body(200)];
        Assert.IsTrue(AggregateDynamics.TryCreateState(bodies[0].Definition, new(0, 0, 16.69),
            new(0, Math.Sin(Math.PI / 12), 0, Math.Cos(Math.PI / 12)), new(0, 0, -9), default, out var impact));
        var untouched = SolverFixtures.State(bodies[1], new(3, 0, 18), new(0.1, 0, 0));
        AggregateBodyState[] initial = [impact, untouched];
        host.SetStates(initial);
        var proposal = host.ProposeOnly(bodies, new(0, 0, -9.81), null, false, false, out var outcome);
        var output = (AggregateBodyState[])initial.Clone();
        var contacts = new SolverContact[SolverAdapter.MaximumContacts];
        var sentinel = new SolverContact(999, 998, new(1, 2, 3), new(0, 0, 1), 0.125);
        Array.Fill(contacts, sentinel);
        bool copied = host.Copy(proposal, outcome, output, contacts);
        // Without candidate admission this contact produces 2.956 rad/s: below 10 rad/s,
        // but the conservative 0.866 m radius travels 0.0427 m/tick, above 0.025 m.
        Assert.AreEqual(SolverStatus.NumericalFailure, proposal.Status);
        Assert.AreEqual(0, proposal.ContactCount);
        Assert.IsGreaterThan(0, proposal.ScannedTriangles);
        Assert.IsFalse(copied);
        CollectionAssert.AreEqual(initial, output);
        Assert.IsTrue(contacts.All(contact => contact == sentinel));
        Assert.AreEqual(SolverStatus.NumericalFailure, host.Advance(bodies, new(0, 0, -9.81)));
        CollectionAssert.AreEqual(initial, host.States);
        CollectionAssert.AreEqual(initial, host.CommittedStates.ToArray());
        // Reduce the predicted impact without replacing the held canonical snapshot.
        // Rejected contacts must not contaminate the next solve with warm-start history.
        using var reference = new SolverPrototypeHost();
        reference.SetStates(initial);
        AggregateWrench[] braking = [new(new(0, 0, 369.81), default), default];
        Assert.AreEqual(SolverStatus.Ready, host.Advance(bodies, new(0, 0, -9.81), wrenches: braking));
        Assert.AreEqual(SolverStatus.Ready, reference.Advance(bodies, new(0, 0, -9.81), wrenches: braking));
        Assert.IsGreaterThan(0, host.Contacts);
        CollectionAssert.AreEqual(reference.States, host.States);
        CollectionAssert.AreEqual(reference.ContactValues.ToArray(), host.ContactValues.ToArray());
        Assert.AreEqual(impact.Tick + 1, host.States[0].Tick);
        double angularSpeed = Length(AggregateDynamics.GetAngularVelocity(bodies[0].Definition, host.States[0]));
        Assert.IsLessThanOrEqualTo(0.025, Math.Sqrt(3) / 2 * angularSpeed * AggregateDynamics.StepSeconds);
        Assert.AreEqual(SolverStatus.Ready, host.Advance(bodies, new(0, 0, -9.81)));
        Assert.AreEqual(SolverStatus.Ready, reference.Advance(bodies, new(0, 0, -9.81)));
        CollectionAssert.AreEqual(reference.States, host.States);
    }

    private static void Near(double expected, double actual, double tolerance) => Assert.AreEqual(expected, actual, tolerance);
    private static PlanetVector Add(PlanetVector a, PlanetVector b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    private static PlanetVector Subtract(PlanetVector a, PlanetVector b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static double Length(PlanetVector p) => Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
    private static PlanetVector Rotate(PlanetFlightOrientation q, PlanetVector p)
    {
        PlanetVector axis = new(q.X, q.Y, q.Z);
        PlanetVector Cross(PlanetVector a, PlanetVector b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        var t = Cross(axis, p); t = new(t.X * 2, t.Y * 2, t.Z * 2); var c = Cross(axis, t);
        return new(p.X + q.W * t.X + c.X, p.Y + q.W * t.Y + c.Y, p.Z + q.W * t.Z + c.Z);
    }
}
