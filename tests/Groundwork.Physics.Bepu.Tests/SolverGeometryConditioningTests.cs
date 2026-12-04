using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Physics.Bepu.Tests;

[TestClass]
public sealed class SolverGeometryConditioningTests
{
    [TestMethod]
    public void NormalTriangleRetainsTheAuthoritativeFrontAfterBepuWindingConversion()
    {
        var source = new VolumePhysicsTriangle(new(10, 20, 30), new(11, 20, 30), new(10, 21, 30), true);
        Assert.IsTrue(BepuSolverKernel.TryProjectTriangle(source, new(10, 20, 30), out var triangle));
        Assert.AreEqual(Vector3.Zero, triangle.A);
        Assert.AreEqual(Vector3.UnitY, triangle.B);
        Assert.AreEqual(Vector3.UnitX, triangle.C);
        var front = Vector3.Cross(triangle.C - triangle.A, triangle.B - triangle.A);
        Assert.AreEqual(Vector3.UnitZ, front);
    }

    [TestMethod]
    public void DistinctQ16DoubleVerticesThatCollapseInTheLocalFloatFrameAreRejected()
    {
        double delta = 0.01 / 65536;
        var source = new VolumePhysicsTriangle(new(4 + delta, 4, 4), new(4, 4 + delta, 4), new(4, 4, 4 + delta), false);
        Assert.AreNotEqual(source.A, source.B); Assert.AreNotEqual(source.B, source.C);
        Assert.AreEqual(new Vector3(4, 4, 4), new Vector3((float)source.A.X, (float)source.A.Y, (float)source.A.Z));
        Assert.IsFalse(BepuSolverKernel.TryProjectTriangle(source, default, out var projected));
        Assert.AreEqual(default(BepuPhysics.Collidables.Triangle), projected);
    }

    [TestMethod]
    public void TinyAndSkinnyTrianglesFailTheActualBepuThresholdWithoutDroppingAValidSmallTriangle()
    {
        VolumePhysicsTriangle[] invalid = [new(default, new(1e-7, 0, 0), new(0, 1e-7, 0), false),
            new(default, new(1, 0, 0), new(1, 1e-7, 0), false)];
        foreach (var source in invalid)
        {
            Assert.IsFalse(BepuSolverKernel.TryProjectTriangle(source, default, out var projected));
            Assert.AreEqual(default(BepuPhysics.Collidables.Triangle), projected);
        }
        var small = new VolumePhysicsTriangle(default, new(0.001, 0, 0), new(0, 0.001, 0), false);
        Assert.IsTrue(BepuSolverKernel.TryProjectTriangle(small, default, out _));
    }

    [TestMethod]
    public void InvalidTerrainClearsTheWholeKernelProposalAndAValidRetryMatchesAFreshKernel()
    {
        using var kernel = new BepuSolverKernel(); using var reference = new BepuSolverKernel();
        var body = SolverFixtures.Body(100); var state = SolverFixtures.State(body, new(0, 0, 8), new(0.1, 0, 0));
        var output = new AggregateBodyState[] { state with { Tick = 99 } };
        var contacts = new SolverContact[SolverAdapter.MaximumContacts]; contacts[0] = new(100, 0, new(1, 2, 3), new(0, 0, 1), 0.1);
        double delta = 0.01 / 65536;
        var invalid = new VolumePhysicsTriangle(new(4 + delta, 4, 4), new(4, 4 + delta, 4), new(4, 4, 4 + delta), false);
        var status = kernel.Solve([body], [state], [default], default, [], default, [invalid], output, contacts, out int count);
        Assert.AreEqual(SolverStatus.InvalidInput, status); Assert.AreEqual(0, count);
        Assert.AreEqual(default, output[0]); Assert.IsTrue(contacts.All(contact => contact == default));
        var valid = new VolumePhysicsTriangle(new(-2, -2, 0), new(2, -2, 0), new(0, 2, 0), false);
        Assert.AreEqual(SolverStatus.Ready, kernel.Solve([body], [state], [default], default, [], default, [valid], output, contacts, out _));
        var expected = new AggregateBodyState[1];
        Assert.AreEqual(SolverStatus.Ready, reference.Solve([body], [state], [default], default, [], default, [valid], expected,
            new SolverContact[SolverAdapter.MaximumContacts], out _));
        Assert.AreEqual(expected[0], output[0]); Assert.AreEqual(1UL, output[0].Tick);
    }
}
