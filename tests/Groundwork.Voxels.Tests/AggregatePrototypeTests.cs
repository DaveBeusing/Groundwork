namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class AggregatePrototypeTests
{
    // Prototype conformance proposal, not owner-approved gameplay acceptance limits.
    private static void Near(double expected, double actual, double floor = 1e-12) => Assert.AreEqual(expected, actual, Math.Max(floor, Math.Abs(expected) * 1e-6));
    private static AggregateElement Box(ulong id, double mass = 12, PlanetVector center = default) => new(id, mass, center, new(1, 2, 3), PlanetFlightOrientation.Identity);
    private static AggregateDefinition Build(AggregateElement[] elements, AggregateConnection[]? connections = null)
    {
        Assert.IsTrue(AggregateConstruction.TryBuild(elements, connections ?? [], out var bodies, out var status), status.ToString());
        Assert.HasCount(1, bodies);
        return bodies[0];
    }
    private static AggregateBodyState State(AggregateDefinition definition, PlanetVector velocity = default, PlanetVector spin = default)
    {
        Assert.IsTrue(AggregateDynamics.TryCreateState(definition, new(1e6, 0, 0), PlanetFlightOrientation.Identity, velocity, spin, out var state));
        return state;
    }

    [TestMethod]
    public void OneCuboidMatchesAnalyticMassCenterAndInertia()
    {
        var p = Build([Box(1, center: new(2, 3, 4))]).MassProperties;
        Near(12, p.Mass, 1e-9); Assert.AreEqual(new PlanetVector(2, 3, 4), p.LocalCenterOfMass);
        Near(13, p.Inertia.XX); Near(10, p.Inertia.YY); Near(5, p.Inertia.ZZ);
        Near(0, p.Inertia.XY); Near(0, p.Inertia.XZ); Near(0, p.Inertia.YZ);
        Assert.IsTrue(p.IsValid);
        Assert.IsTrue(p.Inertia.TryInverse(out var inverse));
        var unit = inverse.Multiply(p.Inertia.Multiply(new(1, 2, 3)));
        Near(1, unit.X); Near(2, unit.Y); Near(3, unit.Z);
    }

    [TestMethod]
    public void FullThreeDimensionalTensorAndWorldRotationRecoverAngularVelocity()
    {
        var d = Build([Box(1, center: new(-1, -2, -3)), Box(2, 24, new(2, 1, 4))], [new(1, 2)]);
        var tensor = d.MassProperties.Inertia;
        Assert.AreNotEqual(0d, tensor.XY); Assert.AreNotEqual(0d, tensor.XZ); Assert.AreNotEqual(0d, tensor.YZ);
        Assert.IsTrue(tensor.TryInverse(out var inverse));
        var recovered = inverse.Multiply(tensor.Multiply(new(0.7, -1.2, 2.3)));
        Near(0.7, recovered.X); Near(-1.2, recovered.Y); Near(2.3, recovered.Z);
        var q = new PlanetFlightOrientation(0.5, 0.5, 0.5, 0.5);
        var expected = new PlanetVector(0.13, -0.21, 0.34);
        Assert.IsTrue(AggregateDynamics.TryCreateState(d, default, q, default, expected, out var state));
        var actual = AggregateDynamics.GetAngularVelocity(d, state);
        Near(expected.X, actual.X); Near(expected.Y, actual.Y); Near(expected.Z, actual.Z);
    }
    [TestMethod]
    public void TwoCuboidsUseFullParallelAxisTensor()
    {
        var p = Build([Box(1, center: new(-1, -2, 0)), Box(2, center: new(1, 2, 0))], [new(1, 2)]).MassProperties;
        Near(24, p.Mass, 1e-9); Assert.AreEqual(default, p.LocalCenterOfMass);
        Near(122, p.Inertia.XX); Near(44, p.Inertia.YY); Near(130, p.Inertia.ZZ);
        Near(-48, p.Inertia.XY); Near(0, p.Inertia.XZ); Near(0, p.Inertia.YZ);
    }

    [TestMethod]
    public void RotatedCuboidProducesExpectedOffDiagonalTerms()
    {
        var angle = Math.PI / 8;
        var p = Build([Box(1) with { Orientation = new(0, 0, Math.Sin(angle), Math.Cos(angle)) }]).MassProperties;
        Near(11.5, p.Inertia.XX); Near(11.5, p.Inertia.YY); Near(5, p.Inertia.ZZ); Near(1.5, p.Inertia.XY);
    }

    [TestMethod]
    public void SixtyFourUnitCubesMatchSolidFourMeterCube()
    {
        var elements = new AggregateElement[64]; var edges = new AggregateConnection[63];
        for (int i = 0; i < 64; i++)
        {
            elements[i] = new((ulong)i + 1, 1, new(i % 4 - 1.5, i / 4 % 4 - 1.5, i / 16 - 1.5), new(1, 1, 1), PlanetFlightOrientation.Identity);
            if (i > 0) edges[i - 1] = new((ulong)i, (ulong)i + 1);
        }
        var p = Build(elements, edges).MassProperties;
        Near(64, p.Mass, 1e-9); Assert.AreEqual(default, p.LocalCenterOfMass);
        Near(64 * 32d / 12, p.Inertia.XX); Near(p.Inertia.XX, p.Inertia.YY); Near(p.Inertia.XX, p.Inertia.ZZ);
        Near(0, p.Inertia.XY); Near(0, p.Inertia.XZ); Near(0, p.Inertia.YZ);
    }

    [TestMethod]
    public void ConstructionCanonicalizesComponentsAndRejectsBadOrOverCapacityInput()
    {
        Assert.IsTrue(AggregateConstruction.TryBuild([Box(2), Box(1)], [], out var bodies, out _));
        Assert.HasCount(2, bodies); Assert.AreEqual(1UL, bodies[0].Id);
        var first = Build([Box(2), Box(1)], [new(2, 1)]);
        var second = Build([Box(1), Box(2)], [new(1, 2)]);
        Assert.AreEqual(first.MassProperties, second.MassProperties);
        AggregateElement[] invalid = [Box(0), Box(1, double.NaN), Box(1, -1), Box(1) with { Size = new(0, 1, 1) }, Box(1) with { LocalCenter = new(double.PositiveInfinity, 0, 0) }, Box(1) with { Orientation = default }];
        foreach (var element in invalid) Assert.IsFalse(AggregateConstruction.TryBuild([element], [], out _, out _));
        Assert.IsFalse(AggregateConstruction.TryBuild([Box(1), Box(1)], [], out _, out _));
        Assert.IsFalse(AggregateConstruction.TryBuild([Box(1)], [new(1, 2)], out _, out _));
        var tooMany = Enumerable.Range(1, 65).Select(i => Box((ulong)i)).ToArray();
        Assert.IsFalse(AggregateConstruction.TryBuild(tooMany, [], out _, out var status)); Assert.AreEqual(AggregateStatus.CapacityExceeded, status);
        var chain = Enumerable.Range(1, 64).Select(i => new AggregateConnection((ulong)i, (ulong)i + 1)).ToArray();
        Assert.IsFalse(AggregateConstruction.TryBuild(tooMany, chain, out _, out status)); Assert.AreEqual(AggregateStatus.CapacityExceeded, status);
    }

    [TestMethod]
    public void ForceTorqueAndLocalApplicationPointHaveAnalyticResponse()
    {
        var definition = Build([Box(1)]); var state = State(definition);
        var next = AggregateDynamics.Step(definition, state, new(new(12, 0, 0), new(0, 0, 5)), new(0, -2, 0));
        Assert.AreEqual(AggregateStatus.Advanced, next.Status);
        Near(0.2, next.State.LinearMomentum.X); Near(-0.4, next.State.LinearMomentum.Y);
        Near(5d / 60, next.State.AngularMomentum.Z); Near(1d / 60, AggregateDynamics.GetAngularVelocity(definition, next.State).Z);
        Assert.AreEqual(1e6 + 0.5 / 3600, AggregateDynamics.GetCenterOfMass(definition, next.State).X, 1e-8);
        Near(-1d / 3600, AggregateDynamics.GetCenterOfMass(definition, next.State).Y);
        var wrench = AggregateWrench.AtLocalPoint(definition, state, new(0, 3, 0), new(2, 0, 0));
        Assert.AreEqual(new PlanetVector(0, 0, 6), wrench.Torque);
    }

    [TestMethod]
    public void ResourceCapsOwnershipAndRejectedTransitionsAreAtomic()
    {
        AggregateTensor[] invalidTensors = [default, new(1, 0, 1, 0, 0, 0), new(double.NaN, 1, 1, 0, 0, 0)];
        foreach (var tensor in invalidTensors) { Assert.IsFalse(tensor.IsPositiveDefinite); Assert.IsFalse(tensor.TryInverse(out _)); }
        var elements = new[] { Box(1), Box(2) }; var connections = new[] { new AggregateConnection(1, 2) };
        var d = Build(elements, connections); var properties = d.MassProperties;
        elements[0] = Box(1, 24); connections[0] = new(1, 1);
        Assert.AreEqual(properties, d.MassProperties); Assert.AreEqual(12d, d.Elements[0].Mass); Assert.AreEqual(new AggregateConnection(1, 2), d.Connections[0]);
        var overElements = Enumerable.Range(1, 4097).Select(i => Box((ulong)i)).ToArray();
        Assert.IsFalse(AggregateConstruction.TryBuild(overElements, [], out var empty, out var status));
        Assert.AreEqual(AggregateStatus.CapacityExceeded, status); Assert.HasCount(0, empty);
        var overConnections = Enumerable.Repeat(new AggregateConnection(1, 2), 8193).ToArray();
        Assert.IsFalse(AggregateConstruction.TryBuild([Box(1), Box(2)], overConnections, out empty, out status));
        Assert.AreEqual(AggregateStatus.CapacityExceeded, status); Assert.HasCount(0, empty);
        var state = State(d);
        var excessive = AggregateDynamics.Step(d, state, new(default, new(AggregateDynamics.MaximumTorque + 1, 0, 0)), default);
        Assert.AreEqual(AggregateStatus.LimitExceeded, excessive.Status); Assert.AreEqual(state, excessive.State);
        var exhausted = state with { Tick = ulong.MaxValue };
        var overflow = AggregateDynamics.Step(d, exhausted, default, default);
        Assert.AreEqual(AggregateStatus.LimitExceeded, overflow.Status); Assert.AreEqual(exhausted, overflow.State);
    }

    [TestMethod]
    public void EqualThrustAtSymmetricApplicationPointsCancelsTorque()
    {
        var d = Build([Box(1)]); var state = State(d);
        var left = AggregateWrench.AtLocalPoint(d, state, new(0, 1, 0), new(-1, 0, 0));
        var right = AggregateWrench.AtLocalPoint(d, state, new(0, 1, 0), new(1, 0, 0));
        var combined = new AggregateWrench(new(left.Force.X + right.Force.X, left.Force.Y + right.Force.Y, left.Force.Z + right.Force.Z),
            new(left.Torque.X + right.Torque.X, left.Torque.Y + right.Torque.Y, left.Torque.Z + right.Torque.Z));
        Assert.AreEqual(default, combined.Torque);
        var result = AggregateDynamics.Step(d, state, combined, default);
        Assert.AreEqual(AggregateStatus.Advanced, result.Status); Assert.AreEqual(default, result.State.AngularMomentum);
        Near(2d / 60, result.State.LinearMomentum.Y);
    }
    [TestMethod]
    public void PausesRejectedInputsAndStaleRevisionsLeaveStateUntouched()
    {
        var d = Build([Box(1)]); var state = State(d);
        var pause = AggregateDynamics.Step(d, state, default, default, true);
        Assert.AreEqual(AggregateStatus.Paused, pause.Status); Assert.AreEqual(state, pause.State);
        var invalid = AggregateDynamics.Step(d, state, new(new(double.NaN, 0, 0), default), default);
        Assert.AreNotEqual(AggregateStatus.Advanced, invalid.Status); Assert.AreEqual(state, invalid.State);
        var stale = state with { Revision = state.Revision + 1 };
        var result = AggregateDynamics.Step(d, stale, default, default);
        Assert.AreEqual(AggregateStatus.StaleRevision, result.Status); Assert.AreEqual(stale, result.State);
        Assert.IsFalse(AggregateDynamics.TryCreateState(d, new(1e10, 0, 0), PlanetFlightOrientation.Identity, default, default, out _));
        Assert.IsFalse(AggregateDynamics.TryCreateState(d, default, PlanetFlightOrientation.Identity, new(1001, 0, 0), default, out _));
    }

    [TestMethod]
    public void EditConservesLinearAndTotalAngularMomentumAboutUnchangedAnchor()
    {
        var d = Build([Box(1, center: new(-1, 0, 0)), Box(2, center: new(1, 0, 0))], [new(1, 2)]);
        var state = State(d, new(0, 2, 0), new(0.1, 0.2, 0.3));
        var edit = AggregateDynamics.Rebuild(d, state, [Box(1, center: new(-1, 0, 0)), Box(2, 24, new(2, 0, 0))], [new(1, 2)], 2);
        Assert.AreEqual(AggregateStatus.Ready, edit.Status); Assert.AreEqual(state.Anchor, edit.State.Anchor);
        Assert.AreEqual(state.Orientation, edit.State.Orientation); Assert.AreEqual(state.LinearMomentum, edit.State.LinearMomentum); Assert.AreEqual(state.Tick, edit.State.Tick);
        Near(state.AngularMomentum.Z, edit.State.AngularMomentum.Z + edit.Definition.MassProperties.LocalCenterOfMass.X * state.LinearMomentum.Y);
        Assert.AreEqual(d.Id, edit.Definition.Id); Assert.AreEqual(2UL, edit.State.Revision);
        var reject = AggregateDynamics.Rebuild(d, state, [Box(1), Box(2)], [], 2);
        Assert.AreEqual(AggregateStatus.Disconnected, reject.Status); Assert.AreSame(d, reject.Definition); Assert.AreEqual(state, reject.State);
        reject = AggregateDynamics.Rebuild(d, state, [Box(1)], [], 1);
        Assert.AreEqual(AggregateStatus.StaleRevision, reject.Status); Assert.AreEqual(state, reject.State);
    }

    [TestMethod]
    public void RotatedEditConservesAngularMomentumInWorldAxes()
    {
        var d = Build([Box(1), Box(2, center: new(2, 0, 0))], [new(1, 2)]);
        var q = new PlanetFlightOrientation(0, 0, Math.Sqrt(0.5), Math.Sqrt(0.5));
        Assert.IsTrue(AggregateDynamics.TryCreateState(d, default, q, new(2, 0, 0), new(0, 0, 0.3), out var state));
        var edit = AggregateDynamics.Rebuild(d, state, [Box(1), Box(2, 24, new(2, 0, 0))], [new(1, 2)], 2);
        Assert.AreEqual(AggregateStatus.Ready, edit.Status);
        var before = AggregateDynamics.GetCenterOfMass(d, state);
        var after = AggregateDynamics.GetCenterOfMass(edit.Definition, edit.State);
        Near(state.AngularMomentum.Z - before.Y * state.LinearMomentum.X, edit.State.AngularMomentum.Z - after.Y * edit.State.LinearMomentum.X);
    }

    [TestMethod]
    public void TorqueFreeMotionConservesTotalAngularMomentumAboutFixedWorldOrigin()
    {
        var d = Build([Box(1, center: new(1, 2, 3))]);
        Assert.IsTrue(AggregateDynamics.TryCreateState(d, default, PlanetFlightOrientation.Identity, new(2, 1, -0.5), new(0.13, 0.21, 0.34), out var state));
        var initial = TotalMomentum(d, state);
        for (int tick = 0; tick < 10_000; tick++)
        {
            var next = AggregateDynamics.Step(d, state, default, default);
            Assert.AreEqual(AggregateStatus.Advanced, next.Status);
            state = next.State;
        }
        var final = TotalMomentum(d, state);
        Near(initial.X, final.X, 1e-8); Near(initial.Y, final.Y, 1e-8); Near(initial.Z, final.Z, 1e-8);
    }

    private static PlanetVector TotalMomentum(AggregateDefinition definition, AggregateBodyState state)
    {
        var c = AggregateDynamics.GetCenterOfMass(definition, state); var p = state.LinearMomentum; var l = state.AngularMomentum;
        return new(l.X + c.Y * p.Z - c.Z * p.Y, l.Y + c.Z * p.X - c.X * p.Z, l.Z + c.X * p.Y - c.Y * p.X);
    }
    [TestMethod]
    public void TenThousandTickReplaysAreStableUnderInputPermutationAndRebase()
    {
        foreach (var scenario in AggregateReplayHarness.Scenarios)
        {
            var first = new AggregateReplayHarness(scenario);
            var second = new AggregateReplayHarness(scenario, reverse: true, rebase: false);
            Assert.AreEqual(first.ReplayHash(), second.ReplayHash(), scenario);
            Assert.IsLessThan(1e-9, first.MaximumQuaternionError, scenario);
            if (scenario is "isotropic" or "anisotropic" or "fleet")
            {
                var expected = new AggregateReplayHarness(scenario);
                Assert.AreEqual(expected.States[0].LinearMomentum, first.States[0].LinearMomentum);
                Assert.AreEqual(expected.States[0].AngularMomentum, first.States[0].AngularMomentum);
                Assert.IsLessThan(1e-4, Math.Abs(first.Energy() / first.InitialEnergy - 1), scenario);
            }
            if (scenario == "edit-pause-rebase") { Assert.AreEqual(9900UL, first.States[0].Tick); Assert.IsGreaterThan(0, first.Rebases); }
        }
    }
}
