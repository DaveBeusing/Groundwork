using System.Numerics;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed partial class VolumeCollisionCertificateTests
{
    private const double Radius = .25, Skin = 1e-4;
    private static readonly CollisionVector FaceStart = new(62.96550819280057, 62.71594768358541, 64.12273490994369);
    private static readonly CollisionVector FaceMotion = new(-.011409987402709534, .005139780901828553, -.004158445078931445);
    private static readonly CollisionVector EdgeStart = new(63.98275137486727, 62.73717154775004, 64.24988837360659);
    private static readonly CollisionVector EdgeMotion = new(-.017421815216529343, .005566582953704744, -.002177760132048421);
    // Separate synthetic collision: preserve the recorded shape, move further inward.
    private static readonly CollisionVector InwardMotion = EdgeMotion + new CollisionVector(0, 0, -.0002);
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
        Assert.IsLessThan(0d, FaceMotion.Z - FaceMotion.X / 8);
        Assert.IsLessThanOrEqualTo(VolumeQueryLimits.Default.TriangleTests, result.TriangleTests);
        var shortResult = Sweep(fixture, FaceStart, FaceMotion, new(2_000_000, 1));
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, shortResult.Status);
        Assert.AreEqual(1, shortResult.TriangleTests);
    }

    [TestMethod]
    public void RecordedGrazingEdgeSweepClearsWithIndependentPhysicalSeparationProof()
    {
        using var fixture = new Fixture(EdgeTriangles());
        var trace = new LooseBodyHoldTrace(false);
        var result = Sweep(fixture, EdgeStart, EdgeMotion, VolumeQueryLimits.Default, trace);
        Assert.AreEqual(VolumeQueryStatus.Clear, result.Status);
        Assert.AreEqual(1d, result.Fraction);
        Assert.IsGreaterThan(0, trace.IterationCount);
        Assert.IsLessThanOrEqualTo(64, trace.IterationCount);
        Assert.AreEqual(result, SeparatingSweep(fixture.Generation, EdgeStart, EdgeMotion,
            VolumeQueryLimits.Default, exhaustive: true));
        // Ordinary eligibility may finish sooner. Independently exercise the unchanged
        // stronger physical-radius certificate at the original recorded fraction.
        int certificateTests = 0;
        Assert.IsTrue(VolumeCollision.TryFinishSeparated(fixture.Generation, EdgeStart, EdgeStart,
            EdgeMotion, EdgeMotion, EdgeCurrent, Radius, Skin, VolumeQueryLimits.Default,
            ref certificateTests, out var physicalClear));
        Assert.AreEqual(VolumeQueryStatus.Clear, physicalClear.Status);
        Assert.AreEqual(1d, physicalClear.Fraction);
        Assert.AreEqual(certificateTests, physicalClear.TriangleTests);
        Assert.IsGreaterThan(0, certificateTests);
        int exactTests = 0;
        Assert.IsTrue(VolumeCollision.TryFinishSeparated(fixture.Generation, EdgeStart, EdgeStart,
            EdgeMotion, EdgeMotion, EdgeCurrent, Radius, Skin, new(certificateTests, 64),
            ref exactTests, out var exactClear, exhaustive: true));
        Assert.AreEqual(physicalClear, exactClear);
        Assert.AreEqual(certificateTests, exactTests);
        int insufficientTests = 0;
        Assert.IsFalse(VolumeCollision.TryFinishSeparated(fixture.Generation, EdgeStart, EdgeStart,
            EdgeMotion, EdgeMotion, EdgeCurrent, Radius, Skin, new(certificateTests - 1, 64),
            ref insufficientTests, out _));
        Assert.IsLessThanOrEqualTo(certificateTests - 1, insufficientTests);
        // Every sliver vertex has x>=64 and z<=64. The whole path remains
        // to its left and above, so this quadrant-distance quadratic is a
        // lower bound for distance to every point on the sliver.
        Assert.IsLessThan(64d, EdgeStart.X);
        Assert.IsGreaterThan(64d, EdgeStart.Z + EdgeMotion.Z);
        double sliverMinimum = EdgeDistanceMinimum(64, EdgeMotion, 1);
        Assert.IsGreaterThanOrEqualTo(Radius, sliverMinimum, $"Sliver lower bound {sliverMinimum:R}");
        // The neighboring main triangle lies on z=64+(x-edgeX)/8.
        // Its plane-distance is an independent lower bound for triangle distance;
        // signed distance is affine, so the endpoint minimum covers the path.
        const double edgeX = 64.00001525878906;
        double first = EdgeStart.Z - 64 - (EdgeStart.X - edgeX) / 8;
        double last = first + EdgeMotion.Z - EdgeMotion.X / 8;
        double planeMinimum = Math.Min(first, last) / Math.Sqrt(1 + 1d / 64);
        Assert.IsGreaterThanOrEqualTo(Radius, planeMinimum, $"Main plane lower bound {planeMinimum:R}");
    }

    [TestMethod]
    public void RecordedEdgeShapeWithInwardMotionCertifiesPhysicalContactAndChargesExactBudget()
    {
        using var fixture = new Fixture(EdgeTriangles()[0]);
        int tests = 0;
        Assert.IsTrue(Edge(fixture, VolumeQueryLimits.Default, ref tests, out var result));
        Assert.AreEqual(VolumeQueryStatus.Contact, result.Status);
        Assert.IsGreaterThan(EdgeCurrent, result.Fraction);
        Assert.IsLessThanOrEqualTo(1d, result.Fraction);
        Assert.AreEqual(tests, result.TriangleTests);
        var p = EdgeStart + InwardMotion * result.Fraction;
        Assert.IsTrue(p.Y > 62 && p.Y < 63);
        const double x = 64.00001525878906;
        double minDistance = EdgeDistanceMinimum(x, InwardMotion, result.Fraction);
        double contactDistance = Math.Sqrt(Math.Pow(p.X - x, 2) + Math.Pow(p.Z - 64, 2));
        Assert.IsGreaterThanOrEqualTo(Radius, minDistance, $"Prefix minimum {minDistance:R}");
        Assert.IsTrue(contactDistance >= Radius && contactDistance <= Radius + Skin, $"Edge distance {contactDistance:R}");
        // Unlike the unchanged recorded query, this synthetic trajectory actually
        // enters the physical radius later in its motion.
        Assert.IsLessThan(Radius, EdgeDistanceMinimum(x, InwardMotion, 1));
        int exact = 0;
        Assert.IsTrue(Edge(fixture, new(tests, 64), ref exact, out var repeated));
        Assert.AreEqual(result, repeated);
        int insufficient = 0;
        Assert.IsFalse(Edge(fixture, new(tests - 1, 64), ref insufficient, out _));
        Assert.IsLessThanOrEqualTo(tests - 1, insufficient, "A failed certificate must respect the same hard work ceiling.");
    }
    [TestMethod]
    public void EdgeCertificateRejectsPhysicalObstacleAcrossProposedPrefix()
    {
        var triangles = new[] { EdgeTriangles()[0] };
        // This vertical wall is initially outside r, but the proposed movement
        // crosses its r-offset before reaching the edge's skin contact.
        float wall = (float)(EdgeStart.X - Radius - .005);
        using var fixture = new Fixture([.. triangles, Triangle(new(wall, 60, 62), new(wall, 66, 62), new(wall, 60, 68))]);
        Assert.IsGreaterThan(Radius, EdgeStart.X - wall);
        Assert.IsLessThan(Radius, EdgeStart.X + EdgeMotion.X * .78 - wall);
        int tests = 0;
        Assert.IsFalse(Edge(fixture, VolumeQueryLimits.Default, ref tests, out _), "A local feature root cannot authorize crossing another triangle.");
    }

    [TestMethod]
    public void RecordedEdgeShapeWithInwardMotionPreservesDuplicateTransitionTieAndNormal()
    {
        var original = new[] { EdgeTriangles()[0] };
        using var plain = new Fixture(original);
        using var duplicate = new Fixture([.. original, original[0] with { IsTransition = true }]);
        int first = 0, second = 0;
        Assert.IsTrue(Edge(plain, VolumeQueryLimits.Default, ref first, out var a));
        Assert.IsTrue(Edge(duplicate, VolumeQueryLimits.Default, ref second, out var b));
        Assert.IsFalse(a.IsTransition);
        Assert.IsTrue(b.IsTransition);
        Assert.AreEqual(a.Fraction, b.Fraction);
        Assert.AreEqual(a.Normal, b.Normal, "Original candidate ordering must keep the first equal-distance normal.");
        Assert.IsGreaterThan(first, second, "Duplicate geometry must still be charged.");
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
    [TestMethod]
    public void TerminalHierarchyPruningMatchesUnprunedProofsAndBudgetBoundaries()
    {
        var far=Triangle(new(110,110,110),new(120,110,110),new(110,120,110));
        for(int kind=0;kind<3;kind++)
        {
            var triangles=Enumerable.Repeat(far,97).ToArray();
            triangles[35]=kind==0?Slope():EdgeTriangles()[0];
            using var fixture=new Fixture(triangles);
            var start=kind==0?FaceStart:EdgeStart;
            var motion=kind==0?FaceMotion:kind==1?EdgeMotion:InwardMotion;
            double fraction=EdgeCurrent;
            if(kind==0)
            {
                var trace=new LooseBodyHoldTrace(false);
                Sweep(fixture,start,motion,VolumeQueryLimits.Default,trace);
                fraction=trace.Iterations[trace.IterationCount-1].Fraction;
            }
            foreach(int budget in new[] {1,32,35,36,64,96,97,98,195,2_000_000})
            {
                var original=Run(true,budget); var accelerated=Run(false,budget);
                Assert.AreEqual(original,accelerated,$"Kind {kind}, budget {budget}");
            }
            Assert.IsTrue(Run(false,2_000_000).Accepted,$"Kind {kind} must exercise a successful certificate.");
            (bool Accepted,int Tests,VolumeSweepResult Result) Run(bool exhaustive,int budget)
            {
                int tests=0; VolumeSweepResult result; var limits=new VolumeQueryLimits(budget,64);
                bool accepted=kind switch
                {
                    0=>VolumeCollision.TryFinishFace(fixture.Generation,start,start,motion,motion,fraction,Radius,Skin,0,35,limits,ref tests,out result,exhaustive),
                    1=>VolumeCollision.TryFinishSeparated(fixture.Generation,start,start,motion,motion,fraction,Radius,Skin,limits,ref tests,out result,exhaustive),
                    _=>VolumeCollision.TryFinishSkinContact(fixture.Generation,start,start,motion,motion,fraction,Radius,Skin,0,35,limits,ref tests,out result,exhaustive)
                };
                return (accepted,tests,result);
            }
        }
    }

    [TestMethod]
    public void QueryLocalLeafCacheKeepsEveryOriginalBudgetBoundaryAndResult()
    {
        var triangles=new VolumeTriangle[513];
        Array.Fill(triangles,Triangle(new(110,110,110),new(120,110,110),new(110,120,110)));
        triangles[35]=Slope();
        using var fixture=new Fixture(triangles);
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var position=new PlanetVector(origin.X+FaceStart.X,origin.Y+FaceStart.Y,origin.Z+FaceStart.Z);
        foreach(int budget in new[] {1,512,513,514,1025,1026,1027,513*63,513*64,2_000_000})
        {
            var limits=new VolumeQueryLimits(budget,64);
            var cached=VolumeCollision.Sweep(fixture.Generation,new(position,position,Radius),FaceMotion.Planet,limits);
            var original=VolumeCollision.Sweep(fixture.Generation,new(position,position,Radius),FaceMotion.Planet,limits,reuseLeafCache:false);
            Assert.AreEqual(original,cached,$"Budget {budget}");
        }
    }

    [TestMethod]
    public void QueryLocalLeafCachePreservesMultipleMeshPrefixesAndTails()
    {
        var far=Triangle(new(110,110,110),new(120,110,110),new(110,120,110));
        var mixed=Enumerable.Repeat(far,97).ToArray(); mixed[35]=Slope();
        using var fixture=new Fixture(new[] { Enumerable.Repeat(far,65).ToArray(),mixed,Enumerable.Repeat(far,33).ToArray() });
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var position=new PlanetVector(origin.X+FaceStart.X,origin.Y+FaceStart.Y,origin.Z+FaceStart.Z);
        foreach(int budget in new[] {1,64,65,66,161,162,163,194,195,196,389,390,391,2_000_000})
        {
            var limits=new VolumeQueryLimits(budget,64);
            var cached=VolumeCollision.Sweep(fixture.Generation,new(position,position,Radius),FaceMotion.Planet,limits);
            var original=VolumeCollision.Sweep(fixture.Generation,new(position,position,Radius),FaceMotion.Planet,limits,reuseLeafCache:false);
            Assert.AreEqual(original,cached,$"Budget {budget}");
        }
    }

    [TestMethod]
    public void UnprovedRootDomainRetainsExactExhaustiveFallback()
    {
        var far=Triangle(new(2048,2048,2048),new(2050,2048,2048),new(2048,2050,2048));
        var triangles=Enumerable.Repeat(far,65).ToArray(); triangles[35]=Slope();
        using var fixture=new Fixture(triangles);
        Assert.IsFalse(fixture.Generation.Artifacts!.CollisionHierarchy[0][0].Bounds.HasFiniteTranslatedDomain(default));
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var position=new PlanetVector(origin.X+FaceStart.X,origin.Y+FaceStart.Y,origin.Z+FaceStart.Z);
        foreach(int budget in new[] {1,35,36,64,65,66,129,130,131,2_000_000})
        {
            var limits=new VolumeQueryLimits(budget,64);
            var accelerated=VolumeCollision.Sweep(fixture.Generation,new(position,position,Radius),FaceMotion.Planet,limits);
            var exhaustive=VolumeCollision.Sweep(fixture.Generation,new(position,position,Radius),FaceMotion.Planet,limits,exhaustive:true);
            Assert.AreEqual(exhaustive,accelerated,$"Budget {budget}");
        }
    }

    [TestMethod]
    public void QueryLocalLeafOverflowPublishesNoPartialCache()
    {
        using var fixture=new Fixture(Enumerable.Repeat(Slope(),545).ToArray());
        Span<VolumeCollision.LeafRangeRef> cache=stackalloc VolumeCollision.LeafRangeRef[16];
        Assert.IsFalse(VolumeCollision.TryCollectLeafRanges(fixture.Generation,FaceStart,FaceStart,
            FaceMotion,FaceMotion,Radius,Skin,FaceMotion.Length,cache,out int count));
        Assert.AreEqual(0,count);
    }

    private static bool Edge(Fixture fixture, VolumeQueryLimits limits, ref int tests, out VolumeSweepResult result) =>
        VolumeCollision.TryFinishSkinContact(fixture.Generation, EdgeStart, EdgeStart, InwardMotion, InwardMotion,
            EdgeCurrent, Radius, Skin, 0, 0, limits, ref tests, out result);

    private static double EdgeDistanceMinimum(double x, CollisionVector motion, double endFraction)
    {
        double dx = EdgeStart.X - x, dz = EdgeStart.Z - 64;
        double aa = motion.X * motion.X + motion.Z * motion.Z;
        double minimum = Math.Clamp(-(dx * motion.X + dz * motion.Z) / aa, 0, endFraction);
        return Math.Sqrt(Math.Pow(dx + motion.X * minimum, 2) + Math.Pow(dz + motion.Z * minimum, 2));
    }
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
        internal Fixture(params VolumeTriangle[] triangles) : this(new[] { triangles }) { }
        internal Fixture(VolumeTriangle[][] meshTriangles)
        {
            var source = new VoidSource();
            var selection = VolumeStreamingSelection.Select(source.Descriptor, new(0, 0, 32), new(-1, 0, 0));
            var store = new PlanetBrickStore(source, (long)selection.Requests.Length * PlanetBrickStore.BrickPayloadBytes, selection.Requests.Length);
            foreach (var request in selection.Requests) Assert.IsTrue(store.TryGenerate(request.Brick));
            var plan = VolumeMeshPlan.TryCreate(store, selection.Requests, 1, long.MaxValue);
            Assert.IsNotNull(plan);
            artifacts = new(store, plan, meshTriangles.Select(triangles => new PlanetVolumeMesh(source.Descriptor, selection.Minimum.Vertex(0, 0, 0), 1, 0, plan.Identity, triangles)).ToArray());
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
