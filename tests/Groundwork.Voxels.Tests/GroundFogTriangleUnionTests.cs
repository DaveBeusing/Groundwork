using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels.Tests;

// Analytic projected geometry only. These meshes carry no runtime source/frame/height authority.
[TestClass]
public sealed class GroundFogTriangleUnionTests
{
    private static readonly PlanetDescriptor UnionDescriptor = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
        new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
    private static NorthGroundFogFootprint Interior => new(-.1, .1, -.1, .1, 9);
    private static VolumeVertex V(float x, float z, float y = 10) => new(new(x, y, z), Vector3.UnitY, 1);
    private static VolumeTriangle T(VolumeVertex a, VolumeVertex b, VolumeVertex c) => new(a, b, c);
    private static VolumeTriangle Reverse(VolumeTriangle t) => new(t.A, t.C, t.B);
    private static VolumeTriangle[] Quad(float x0 = -2, float x1 = 2, float z0 = -2, float z1 = 2)
    {
        var a = V(x0, z0); var b = V(x1, z0); var c = V(x1, z1); var d = V(x0, z1);
        return [T(a, b, c), T(a, c, d)];
    }
    private static PlanetVolumeMesh Mesh(VolumeTriangle[] triangles, LatticeCoordinate origin = default) =>
        new(UnionDescriptor, origin, 1, 0, "analytic-union-only", triangles);
    private static bool Bit(uint[] words, int x, int y) => (words[(y * 16 + x) >> 5] & (1u << ((y * 16 + x) & 31))) != 0;
    private static uint[] Cover(PlanetVolumeMesh[] meshes, NorthGroundFogFootprint? footprint = null)
    {
        int count = meshes.Sum(m => m.Triangles.Length);
        var scratch = new GroundFogTriangleUnion.BoundaryEdge[count * 3];
        var words = new uint[8];
        Assert.IsTrue(GroundFogTriangleUnion.TryCover(meshes, footprint ?? Interior, 1, words, scratch,
            VolumeGroundFogCoverage.MaximumVisits, out var visits));
        Assert.IsTrue(visits >= 0 && visits <= VolumeGroundFogCoverage.MaximumVisits);
        return words;
    }

    [TestMethod]
    public void GroundFogTriangleUnionPlanarQuadCoversAllCellsAcrossInternalDiagonalAndWinding()
    {
        var triangles = Quad();
        VolumeTriangle[][] variants = [triangles, [triangles[1], triangles[0]],
            [Reverse(triangles[0]), triangles[1]], [Reverse(triangles[1]), Reverse(triangles[0])]];
        foreach (var variant in variants)
        {
            var words = Cover([Mesh(variant)]);
            foreach (uint word in words) Assert.AreEqual(uint.MaxValue, word);
        }
        // Exact endpoint equality across separate mesh arrays is equally admissible mathematically.
        foreach (uint word in Cover([Mesh([triangles[0]]), Mesh([triangles[1]])])) Assert.AreEqual(uint.MaxValue, word);
    }

    [TestMethod]
    public void GroundFogTriangleUnionMeasuresTheRadiusAwayFromThePole()
    {
        // A flat quad that touches the sphere of radius 100 at U = 1/2. Its Y stays below 92.
        var normal = Vector3.Normalize(new(.5f, 1, 0));
        var along = Vector3.Normalize(new(1, -.5f, 0));
        VolumeVertex P(float s, float t) => new(normal * 100 + along * s + Vector3.UnitZ * t, normal, 1);
        VolumeTriangle[] quad = [T(P(-4, -4), P(4, -4), P(4, 4)), T(P(-4, -4), P(4, 4), P(-4, 4))];
        var footprint = new NorthGroundFogFootprint(.49, .51, -.01, .01, 99);
        foreach (uint word in Cover([Mesh(quad)], footprint)) Assert.AreEqual(uint.MaxValue, word);
        foreach (uint word in Cover([Mesh(quad)], footprint with { MinimumRadiusMeters = 100.1 })) Assert.AreEqual(0u, word);
    }

    [TestMethod]
    public void GroundFogTriangleUnionTessellatedRingRetainsHoleAndCoversFarInterior()
    {
        float[] axis = [-2, -.5f, .5f, 2];
        var triangles = new List<VolumeTriangle>();
        for (int y = 0; y < 3; y++)
        for (int x = 0; x < 3; x++)
            if (x != 1 || y != 1) triangles.AddRange(Quad(axis[x], axis[x + 1], axis[y], axis[y + 1]));
        var words = Cover([Mesh(triangles.ToArray())]);
        Assert.IsTrue(Bit(words, 1, 1)); Assert.IsTrue(Bit(words, 14, 14));
        for (int y = 5; y <= 10; y++)
        for (int x = 5; x <= 10; x++) Assert.IsFalse(Bit(words, x, y), "A point wholly inside the hole cannot be covered.");
        for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
        {
            if (!Bit(words, x, y)) continue;
            // Every accepted closed cell must be disjoint from the analytic closed hole[-.05,.05]^2.
            double u0 = -.1 + .2 * x / 16, u1 = -.1 + .2 * (x + 1) / 16;
            double v0 = -.1 + .2 * y / 16, v1 = -.1 + .2 * (y + 1) / 16;
            Assert.IsTrue(u1 < -.05 || u0 > .05 || v1 < -.05 || v0 > .05);
        }
        var reversed = Cover([Mesh(triangles.AsEnumerable().Reverse().Select(Reverse).ToArray())]);
        CollectionAssert.AreEqual(words, reversed);
    }

    [TestMethod]
    public void GroundFogTriangleUnionAmbiguousEdgesDoNotCancelIntoFalseCoverage()
    {
        var q = Quad(); var a = V(-2, -2); var c = V(2, 2); var d = V(-2, 2); var middle = V(0, 0);
        var doubledDepth = new VolumeTriangle(
            q[1].A with { Position = q[1].A.Position * 2 },
            q[1].B with { Position = q[1].B.Position * 2 },
            q[1].C with { Position = q[1].C.Position * 2 });
        VolumeTriangle[][] cases =
        [
            [q[0], q[1], q[0]], // Three incidences on the diagonal: nonmanifold.
            [q[0], q[1], q[0], q[1]], // Duplicate complete surface: four diagonal incidences.
            [q[0], Reverse(q[0])], // Same geometric side despite opposite vertex winding.
            [q[0], doubledDepth], // Same projected edge, unequal exact3D endpoints.
            [q[0], T(a, middle, d), T(middle, c, d)], // Tjunction: long edge differs from two subedges.
            [q[0], T(a, c, V(-2, 2, 8))] // Shared edge belongs to an ineligible minimum-Y triangle.
        ];
        foreach (var candidate in cases)
            foreach (uint word in Cover([Mesh(candidate)]))
                Assert.AreEqual(0u, word, "An unresolved diagonal crosses the full requested cell domain.");
    }

    [TestMethod]
    public void GroundFogTriangleUnionBoundaryContactIsInclusiveAndBadCanonicalSumIsAtomic()
    {
        var words = Cover([Mesh(Quad(0, 2))]);
        Assert.IsFalse(Bit(words, 7, 8)); // Outside, ending onU0.
        Assert.IsFalse(Bit(words, 8, 8)); // Inside, beginning onU0: closed boundary contact remains unknown.
        Assert.IsTrue(Bit(words, 9, 8));
        var tiny = new VolumeTriangle(V(float.Epsilon, -2), V(2, -2), V(2, 2));
        var meshes = new[] { Mesh(Quad()), Mesh([tiny], new(1L << 40, 0, 0)) };
        var scratch = new GroundFogTriangleUnion.BoundaryEdge[9];
        Array.Fill(words, uint.MaxValue);
        Assert.IsFalse(GroundFogTriangleUnion.TryCover(meshes, Interior, 1, words, scratch,
            VolumeGroundFogCoverage.MaximumVisits, out _), "TwoSum must refuse loss of a nonzero canonical endpoint residual.");
        foreach (uint word in words) Assert.AreEqual(0u, word, "No earlier triangle may publish partial bits on refusal.");
    }

    [TestMethod]
    public void GroundFogTriangleUnionScratchVisitAndAllocationBoundsAreExplicit()
    {
        Assert.AreEqual(56, Unsafe.SizeOf<GroundFogTriangleUnion.BoundaryEdge>());
        Assert.AreEqual(4096L, GroundFogTriangleUnion.ScratchBytes(0));
        Assert.AreEqual(11014144L, GroundFogTriangleUnion.ScratchBytes(65536));
        Assert.AreEqual(-1L, GroundFogTriangleUnion.ScratchBytes(-1));
        Assert.AreEqual(-1L, GroundFogTriangleUnion.ScratchBytes(65537));
        var meshes = new[] { Mesh(Quad()) }; var words = new uint[8];
        var shortScratch = new GroundFogTriangleUnion.BoundaryEdge[5];
        Array.Fill(words, uint.MaxValue);
        Assert.IsFalse(GroundFogTriangleUnion.TryCover(meshes, Interior, 1, words, shortScratch, 1000, out _));
        foreach (uint word in words) Assert.AreEqual(0u, word);
        var scratch = new GroundFogTriangleUnion.BoundaryEdge[6];
        Array.Fill(words, uint.MaxValue);
        Assert.IsFalse(GroundFogTriangleUnion.TryCover(meshes, Interior, 1, words, scratch, 0, out _));
        foreach (uint word in words) Assert.AreEqual(0u, word);
        Assert.IsFalse(GroundFogTriangleUnion.TryCover(meshes, Interior, 1, words.AsSpan(0, 7), scratch, 1000, out _));
        Assert.IsFalse(GroundFogTriangleUnion.TryCover(meshes, Interior, double.NaN, words, scratch, 1000, out _));
        Assert.IsFalse(GroundFogTriangleUnion.TryCover(meshes, Interior, 1, words, scratch, -1, out _));
        Assert.IsFalse(GroundFogTriangleUnion.TryCover(meshes, Interior, 1, words, scratch,
            VolumeGroundFogCoverage.MaximumVisits + 1, out _));
        Assert.IsTrue(GroundFogTriangleUnion.TryCover(meshes, Interior, 1, words, scratch, 1000, out _));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 32; i++)
            if (!GroundFogTriangleUnion.TryCover(meshes, Interior, 1, words, scratch, 1000, out _))
                throw new InvalidOperationException("Warmed planar union unexpectedly failed.");
        Assert.AreEqual(before, GC.GetAllocatedBytesForCurrentThread(), "Caller scratch is reused with no helper array/cache allocations.");
    }
}
