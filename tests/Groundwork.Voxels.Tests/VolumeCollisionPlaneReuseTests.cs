using System.Numerics;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionPlaneReuseTests
{
    [TestMethod]
    public void WholeMeshPlanesPreserveCompleteSweepResultsAcrossTreeShapesAndWindings()
    {
        foreach (byte axis in (ReadOnlySpan<byte>)[1, 2, 3])
        foreach (int winding in (ReadOnlySpan<int>)[-1, 1])
        foreach (int count in (ReadOnlySpan<int>)[31, 32, 33, 65, 257])
        {
            using var fixture = new Fixture(axis, winding, count);
            Assert.IsTrue(fixture.Artifacts.CollisionHierarchy[0][0].Plane.Valid);
            var start = Point(axis, 20);
            Equal(fixture, new(start, start, .25), Delta(axis, -8), VolumeQueryStatus.Contact);
            Equal(fixture, new(start, start, .25), Delta(axis, 4), VolumeQueryStatus.Clear);
            var overlapping = Point(axis, 16.125);
            Equal(fixture, new(overlapping, overlapping, .25), default, VolumeQueryStatus.InitialOverlap);
            // Exact zero distance exercises the independent cross-product normal fallback.
            var onPlane = Point(axis, 16);
            Equal(fixture, new(onPlane, onPlane, .25), default, VolumeQueryStatus.InitialOverlap);
            // Both capsule endpoints move, but by different amounts.
            Equal(fixture, new(start, Point(axis, 22), .25), Delta(axis, -8),
                VolumeQueryStatus.Contact, endA: Point(axis, 12), endB: Point(axis, 18));
        }
    }

    [TestMethod]
    public void PlaneReusePreservesTransitionTiesAndLogicalBudgetBoundaries()
    {
        foreach (int count in (ReadOnlySpan<int>)[31, 32, 33, 65, 257])
        {
            using var fixture = new Fixture(3, 1, count, transitionLast: true);
            var start = Point(3, 20);
            var body = new VolumeCapsule(start, start, .25);
            var contact = Equal(fixture, body, Delta(3, -8), VolumeQueryStatus.Contact);
            Assert.IsTrue(contact.IsTransition, "The final equal-distance transition must participate in the tie.");
            foreach (int budget in new[] { count - 1, count, count + 1, 2 * count })
            {
                var limits = new VolumeQueryLimits(budget, 64);
                Equal(fixture, body, Delta(3, -8), limits: limits);
                var clear = Equal(fixture, body, Delta(3, 4), limits: limits);
                Assert.AreEqual(budget < count ? VolumeQueryStatus.BudgetExceeded : VolumeQueryStatus.Clear, clear.Status);
                Assert.AreEqual(Math.Min(budget, count), clear.TriangleTests);
            }
            Equal(fixture, body, Delta(3, -8), VolumeQueryStatus.BudgetExceeded,
                limits: new VolumeQueryLimits(2_000_000, 1));
        }
    }

    [TestMethod]
    public void UncertifiedWholeMeshesRetainTheExhaustiveFallbackResult()
    {
        foreach (int variant in (ReadOnlySpan<int>)[1, 2, 3])
        {
            using var fixture = new Fixture(3, 1, 65, invalidVariant: variant);
            Assert.IsFalse(fixture.Artifacts.CollisionHierarchy[0][0].Plane.Valid);
            var start = Point(3, 20);
            Equal(fixture, new(start, start, .25), Delta(3, -8), VolumeQueryStatus.Contact);
            Equal(fixture, new(start, start, .25), Delta(3, 4), VolumeQueryStatus.Clear);
        }
    }

    private static VolumeSweepResult Equal(Fixture fixture, VolumeCapsule body, PlanetVector delta,
        VolumeQueryStatus? expected = null, PlanetVector? endA = null, PlanetVector? endB = null,
        VolumeQueryLimits? limits = null)
    {
        var budget = limits ?? VolumeQueryLimits.Default;
        var oracle = VolumeCollision.Sweep(fixture.Generation, body, delta, budget, endA, endB, exhaustive: true);
        var accelerated = VolumeCollision.Sweep(fixture.Generation, body, delta, budget, endA, endB);
        Assert.AreEqual(oracle, accelerated, "All result fields, including logical work and transition ties, must agree.");
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(oracle.Fraction), BitConverter.DoubleToInt64Bits(accelerated.Fraction));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(oracle.Normal.X), BitConverter.DoubleToInt64Bits(accelerated.Normal.X));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(oracle.Normal.Y), BitConverter.DoubleToInt64Bits(accelerated.Normal.Y));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(oracle.Normal.Z), BitConverter.DoubleToInt64Bits(accelerated.Normal.Z));
        if (expected is { } status) Assert.AreEqual(status, accelerated.Status);
        return accelerated;
    }

    private static PlanetVector Point(byte axis, double coordinate) => axis switch
    {
        1 => new(coordinate, 8, 8), 2 => new(8, coordinate, 8), _ => new(8, 8, coordinate)
    };

    private static PlanetVector Delta(byte axis, double distance) => axis switch
    {
        1 => new(distance, 0, 0), 2 => new(0, distance, 0), _ => new(0, 0, distance)
    };

    private sealed class Fixture : IDisposable
    {
        public VolumeArtifacts Artifacts { get; }
        public VolumeGeneration Generation { get; }

        public Fixture(byte axis, int winding, int count, bool transitionLast = false, int invalidVariant = 0)
        {
            var source = new VoidSource();
            var selection = VolumeStreamingSelection.Select(source.Descriptor, new(16, 16, 16), new(1, 0, 0));
            var store = new PlanetBrickStore(source,
                (long)selection.Requests.Length * PlanetBrickStore.BrickPayloadBytes, selection.Requests.Length);
            foreach (var request in selection.Requests) Assert.IsTrue(store.TryGenerate(request.Brick));
            var plan = VolumeMeshPlan.TryCreate(store, selection.Requests, 1, long.MaxValue);
            Assert.IsNotNull(plan);
            Vector3 a, b, c;
            if (axis == 1) { a = new(16, 0, 0); b = new(16, 32, 0); c = new(16, 0, 32); }
            else if (axis == 2) { a = new(0, 16, 0); b = new(0, 16, 32); c = new(32, 16, 0); }
            else { a = new(0, 0, 16); b = new(32, 0, 16); c = new(0, 32, 16); }
            if (winding < 0) (b, c) = (c, b);
            var triangle = new VolumeTriangle(new(a, Vector3.UnitZ, 1), new(b, Vector3.UnitZ, 1), new(c, Vector3.UnitZ, 1));
            var triangles = new VolumeTriangle[count];
            Array.Fill(triangles, triangle);
            if (transitionLast) triangles[^1] = triangle with { IsTransition = true };
            if (invalidVariant == 1) triangles[^1] = new(triangle.A, triangle.C, triangle.B);
            if (invalidVariant == 2)
            {
                var distant = triangle.A with { Position = new(32, 32, 16) };
                triangles[^1] = new(distant, distant, distant);
            }
            if (invalidVariant == 3) triangles[^1] = triangle with { C = triangle.C with { Position = c + new Vector3(0, 0, .125f) } };
            Artifacts = new VolumeArtifacts(store, plan,
                [new PlanetVolumeMesh(source.Descriptor, default, 1, 0, plan.Identity, triangles)]);
            Generation = new VolumeGeneration(1, VolumeWorkClass.Movement, selection, 0, 1, default,
                100000, default, source) { Artifacts = Artifacts };
        }

        public void Dispose() => Artifacts.Dispose();
    }

    private sealed class VoidSource : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor { get; } = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
        public long SampleDensity(LatticeCoordinate p) => 1;
        public ushort SampleMaterial(LatticeCoordinate p) => 1;
    }
}
