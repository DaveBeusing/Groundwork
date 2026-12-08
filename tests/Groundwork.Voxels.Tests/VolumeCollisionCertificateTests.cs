using System.Numerics;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionCertificateTests
{
    private const double Radius = .25, Skin = 1e-4;
    private static readonly CollisionVector FaceStart = new(62.96550819280057, 62.71594768358541, 64.12273490994369);
    private static readonly CollisionVector FaceMotion = new(-.011409987402709534, .005139780901828553, -.004158445078931445);
    private static readonly CollisionVector EdgeStart = new(63.98275137486727, 62.73717154775004, 64.24988837360659);
    private static readonly CollisionVector EdgeMotion = new(-.017421815216529343, .005566582953704744, -.002177760132048421);
    private const double EdgeCurrent = .49905371581158214;

    [TestMethod]
    public void RecordedSlopeExhaustionFinishesInsideExistingSkinWithoutPenetratingPlane()
    {
        using var fixture = new Fixture(Slope());
        var trace = new LooseBodyHoldTrace(false);
        var result = Sweep(fixture, FaceStart, FaceMotion, VolumeQueryLimits.Default, trace);
        Assert.AreEqual(VolumeQueryStatus.Contact, result.Status);
        Assert.AreEqual("FaceCertificate", trace.Sweeps[0].ReturnReason);
        Assert.AreEqual(64, trace.IterationCount, "The certificate must not replace an earlier successful sweep.");
        var p = FaceStart + FaceMotion * result.Fraction;
        double distance = (p.Z - 56 - p.X / 8) / Math.Sqrt(1 + 1d / 64);
        Assert.IsTrue(distance >= Radius && distance <= Radius + Skin, $"Plane distance {distance:R}");
        // Signed distance to this plane is affine and decreasing, so the endpoint is
        // the minimum over the whole accepted movement, independently of narrowphase.
        Assert.IsTrue(FaceMotion.Z - FaceMotion.X / 8 < 0);
        Assert.IsTrue(result.TriangleTests <= VolumeQueryLimits.Default.TriangleTests);
        var shortResult = Sweep(fixture, FaceStart, FaceMotion, new(2_000_000, 1));
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, shortResult.Status);
        Assert.AreEqual(1, shortResult.TriangleTests);
    }

    [TestMethod]
    public void RecordedEdgeCertificateHasAnalyticallyNonpenetratingPrefixAndChargedExactBudget()
    {
        using var fixture = new Fixture(EdgeTriangles());
        int tests = 0;
        Assert.IsTrue(Edge(fixture, VolumeQueryLimits.Default, ref tests, out var result));
        Assert.AreEqual(VolumeQueryStatus.Contact, result.Status);
        Assert.IsTrue(result.Fraction > .78 && result.Fraction < .80, $"Fraction {result.Fraction:R}");
        Assert.AreEqual(tests, result.TriangleTests);
        var p = EdgeStart + EdgeMotion * result.Fraction;
        // Both endpoints and the intervening y values lie on the finite vertical
        // edge's y range. Distance to that edge is the following independent quadratic.
        Assert.IsTrue(p.Y > 62 && p.Y < 63);
        double x = 64.00001525878906;
        double dx = EdgeStart.X - x, dz = EdgeStart.Z - 64;
        double aa = EdgeMotion.X * EdgeMotion.X + EdgeMotion.Z * EdgeMotion.Z;
        double minimum = Math.Clamp(-(dx * EdgeMotion.X + dz * EdgeMotion.Z) / aa, 0, result.Fraction);
        double minDistance = Math.Sqrt(Math.Pow(dx + EdgeMotion.X * minimum, 2) + Math.Pow(dz + EdgeMotion.Z * minimum, 2));
        double contactDistance = Math.Sqrt(Math.Pow(p.X - x, 2) + Math.Pow(p.Z - 64, 2));
        Assert.IsTrue(minDistance >= Radius, $"Prefix minimum {minDistance:R}");
        Assert.IsTrue(contactDistance >= Radius && contactDistance <= Radius + Skin, $"Edge distance {contactDistance:R}");
        int exact = 0;
        Assert.IsTrue(Edge(fixture, new(tests, 64), ref exact, out var repeated));
        Assert.AreEqual(result, repeated);
        int insufficient = 0;
        Assert.IsFalse(Edge(fixture, new(tests - 1, 64), ref insufficient, out _));
        Assert.IsTrue(insufficient <= tests - 1, "A failed certificate must respect the same hard work ceiling.");
    }

    [TestMethod]
    public void EdgeCertificateRejectsPhysicalObstacleAcrossProposedPrefix()
    {
        var triangles = EdgeTriangles();
        // This vertical wall is initially outside r, but the proposed movement
        // crosses its r-offset before reaching the edge's skin contact.
        float wall = (float)(EdgeStart.X - Radius - .005);
        using var fixture = new Fixture([.. triangles, Triangle(new(wall, 60, 62), new(wall, 66, 62), new(wall, 60, 68))]);
        Assert.IsTrue(EdgeStart.X - wall > Radius);
        Assert.IsTrue(EdgeStart.X + EdgeMotion.X * .78 - wall < Radius);
        int tests = 0;
        Assert.IsFalse(Edge(fixture, VolumeQueryLimits.Default, ref tests, out _), "A local feature root cannot authorize crossing another triangle.");
    }

    [TestMethod]
    public void OrderedGlobalCandidatePreservesDuplicateTransitionTieAndNormal()
    {
        var original = EdgeTriangles();
        using var plain = new Fixture(original);
        using var duplicate = new Fixture([.. original, original[0] with { IsTransition = true }, original[1] with { IsTransition = true }]);
        int first = 0, second = 0;
        Assert.IsTrue(Edge(plain, VolumeQueryLimits.Default, ref first, out var a));
        Assert.IsTrue(Edge(duplicate, VolumeQueryLimits.Default, ref second, out var b));
        Assert.IsFalse(a.IsTransition);
        Assert.IsTrue(b.IsTransition);
        Assert.AreEqual(a.Fraction, b.Fraction);
        Assert.AreEqual(a.Normal, b.Normal, "Original candidate ordering must keep the first equal-distance normal.");
        Assert.IsTrue(second > first, "Duplicate geometry must still be charged.");
    }

    [TestMethod]
    public void TerminalCertificatesDenyLowIterationAndNontranslationCapsules()
    {
        using var fixture = new Fixture(EdgeTriangles());
        foreach (int variant in new[] { 0, 1, 2 })
        {
            var b = variant == 1 ? EdgeStart + new CollisionVector(0, .01, 0) : EdgeStart;
            var db = variant == 2 ? EdgeMotion + new CollisionVector(0, .001, 0) : EdgeMotion;
            var limits = variant == 0 ? new VolumeQueryLimits(2_000_000, 1) : VolumeQueryLimits.Default;
            int tests = 0;
            Assert.IsFalse(VolumeCollision.TryFinishSkinContact(fixture.Generation, EdgeStart, b, EdgeMotion, db, EdgeCurrent,
                Radius, Skin, 0, 0, limits, ref tests, out _));
            Assert.AreEqual(0, tests);
            Assert.IsFalse(VolumeCollision.TryFinishSeparated(fixture.Generation, EdgeStart, b, EdgeMotion, db, EdgeCurrent,
                Radius, Skin, limits, ref tests, out _));
            Assert.AreEqual(0, tests);
            Assert.IsFalse(VolumeCollision.TryFinishFace(fixture.Generation, EdgeStart, b, EdgeMotion, db, EdgeCurrent,
                Radius, Skin, 0, 0, limits, ref tests, out _));
            Assert.AreEqual(0, tests);
        }
    }

    [TestMethod]
    public void InvalidGeometryCannotCertifyAContactAndDegenerateFaceCannotSupplyPlaneProof()
    {
        using var invalid = new Fixture(Triangle(new(float.NaN, 0, 0), new(1, 0, 0), new(0, 1, 0)));
        int tests = 0;
        Assert.IsFalse(Edge(invalid, VolumeQueryLimits.Default, ref tests, out _));
        using var degenerate = new Fixture(Triangle(new(64, 62, 64), new(64, 62, 64), new(64, 62, 64)));
        tests = 0;
        Assert.IsFalse(VolumeCollision.TryFinishFace(degenerate.Generation, EdgeStart, EdgeStart, EdgeMotion, EdgeMotion,
            EdgeCurrent, Radius, Skin, 0, 0, VolumeQueryLimits.Default, ref tests, out _));
    }

    [TestMethod]
    public void SeparatedProofChargesEveryTriangleAndRejectsCrossingBetweenClearEndpoints()
    {
        using var fixture = new Fixture(Slope(), Slope() with { IsTransition = true });
        var a = new CollisionVector(63, 63, 70);
        var d = new CollisionVector(.01, 0, 0);
        int tests = 0;
        Assert.IsTrue(VolumeCollision.TryFinishSeparated(fixture.Generation, a, a, d, d, .5,
            Radius, Skin, new(2, 64), ref tests, out var clear));
        Assert.AreEqual(VolumeQueryStatus.Clear, clear.Status);
        Assert.AreEqual(1d, clear.Fraction);
        Assert.AreEqual(2, tests);
        tests = 0;
        Assert.IsFalse(VolumeCollision.TryFinishSeparated(fixture.Generation, a, a, d, d, .5,
            Radius, Skin, new(1, 64), ref tests, out _));
        Assert.AreEqual(1, tests);
        // Both endpoints are individually far from z=56+x/8, but the segment
        // crosses that plane inside the triangle. Endpoint emptiness is insufficient.
        d = new(0, 0, -12);
        tests = 0;
        Assert.IsFalse(VolumeCollision.TryFinishSeparated(fixture.Generation, a, a, d, d, 0,
            Radius, Skin, VolumeQueryLimits.Default, ref tests, out _));
    }
    private static bool Edge(Fixture fixture, VolumeQueryLimits limits, ref int tests, out VolumeSweepResult result) =>
        VolumeCollision.TryFinishSkinContact(fixture.Generation, EdgeStart, EdgeStart, EdgeMotion, EdgeMotion,
            EdgeCurrent, Radius, Skin, 0, 0, limits, ref tests, out result);

    private static VolumeSweepResult Sweep(Fixture fixture, CollisionVector a, CollisionVector d, VolumeQueryLimits limits, LooseBodyHoldTrace? trace = null)
    {
        var origin = fixture.Generation.Selection.Minimum.Vertex(0, 0, 0);
        var p = new PlanetVector(origin.X + a.X, origin.Y + a.Y, origin.Z + a.Z);
        return VolumeCollision.Sweep(fixture.Generation, new(p, p, Radius), d.Planet, limits, trace: trace);
    }

    private static VolumeTriangle Slope() => Triangle(new(0, 0, 56), new(128, 0, 72), new(0, 128, 56));
    private static VolumeTriangle[] EdgeTriangles() =>
    [
        Triangle(new(64, 62, 63.99998474121094f), new(64.00001525878906f, 62, 64), new(64.00001525878906f, 63, 64)),
        Triangle(new(64.00001525878906f, 62, 64), new(65, 63, 64.125f), new(64.00001525878906f, 63, 64))
    ];
    private static VolumeTriangle Triangle(Vector3 a, Vector3 b, Vector3 c) =>
        new(new(a, Vector3.UnitZ, 1), new(b, Vector3.UnitZ, 1), new(c, Vector3.UnitZ, 1));

    private sealed class Fixture : IDisposable
    {
        private readonly VolumeArtifacts artifacts;
        internal VolumeGeneration Generation { get; }
        internal Fixture(params VolumeTriangle[] triangles)
        {
            var source = new VoidSource();
            var selection = VolumeStreamingSelection.Select(source.Descriptor, new(0, 0, 32), new(-1, 0, 0));
            var store = new PlanetBrickStore(source, (long)selection.Requests.Length * PlanetBrickStore.BrickPayloadBytes, selection.Requests.Length);
            foreach (var request in selection.Requests) Assert.IsTrue(store.TryGenerate(request.Brick));
            var plan = VolumeMeshPlan.TryCreate(store, selection.Requests, 1, long.MaxValue);
            Assert.IsNotNull(plan);
            artifacts = new(store, plan, [new PlanetVolumeMesh(source.Descriptor, selection.Minimum.Vertex(0, 0, 0), 1, 0, plan.Identity, triangles)]);
            Generation = new(1, VolumeWorkClass.Movement, selection, 0, 1, default, 100000, default, source) { Artifacts = artifacts };
        }
        public void Dispose() => artifacts.Dispose();
    }
    private sealed class VoidSource : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor { get; } = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
        public long SampleDensity(LatticeCoordinate p) => 1;
        public ushort SampleMaterial(LatticeCoordinate p) => 1;
    }
}

