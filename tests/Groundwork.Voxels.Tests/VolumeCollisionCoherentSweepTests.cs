using System.Numerics;
using static Groundwork.Voxels.Tests.VolumeCollisionCertificateTests;

namespace Groundwork.Voxels.Tests;

// Separate class: the protected diagnostic CI step counts VolumeCollisionCertificateTests cases exactly.
[TestClass]
public sealed class VolumeCollisionCoherentSweepTests
{
    /// <summary>A trace selects the original SweepCore loop with the same leaf cache, so it is the exact oracle.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CoherentSweepMatchesTheOriginalLoopBitForBit(bool projected)
    {
        var random = new Random(116);
        var outcomes = new HashSet<VolumeQueryStatus>();
        int contacts = 0, longSweeps = 0;
        for (int scene = 0; scene < 24; scene++)
        {
            // Two meshes of a jittered, folded height field with duplicated transition triangles.
            using var fixture = new Fixture([Terrain(random, 60), Terrain(random, 63)]);
            var caches = new VolumeCollisionCoherentCache[1]; var oracleCaches = new VolumeCollisionCoherentCache[1];
            var origin = fixture.Generation.Selection.Minimum.Vertex(0, 0, 0);
            for (int query = 0; query < 160; query++)
            {
                var start = new PlanetVector(origin.X + 60 + random.NextDouble() * 6, origin.Y + 60 + random.NextDouble() * 6,
                    origin.Z + 60 + random.NextDouble() * 5);
                double length = query % 5 == 0 ? 0 : Math.Pow(10, -4 + random.NextDouble() * 4.5);
                var direction = new CollisionVector(random.NextDouble() - .5, random.NextDouble() - .5, random.NextDouble() - .8);
                var motion = (direction / direction.Length * length).Planet;
                var limits = query % 7 == 0 ? new VolumeQueryLimits(random.Next(1, 4 * 128), random.Next(1, 65)) : VolumeQueryLimits.Default;
                // The second query starts at the first contact, as the second sweep of a body does.
                for (int sweep = 0; sweep < 2; sweep++)
                {
                    var trace = new LooseBodyHoldTrace(false);
                    var expected = Sweep(fixture, start, motion, limits, projected, oracleCaches, trace, false, out var expectedManifold);
                    var actual = Sweep(fixture, start, motion, limits, projected, caches, null, sweep == 1, out var actualManifold);
                    Assert.AreEqual(expected, actual, $"scene {scene} query {query} sweep {sweep} {limits}");
                    CollectionAssert.AreEqual(expectedManifold, actualManifold);
                    Assert.AreEqual(oracleCaches[0].Count, caches[0].Count);
                    Assert.AreEqual(oracleCaches[0].Minimum, caches[0].Minimum);
                    outcomes.Add(actual.Status);
                    // Projected advancement needs few steps; the original path grinds along grazing contacts.
                    if (trace.IterationCount > (projected ? 1 : 4)) longSweeps++;
                    if (actual.Status != VolumeQueryStatus.Contact) break;
                    contacts++;
                    if (actual.Fraction != 0) break;
                }
            }
        }
        foreach (var status in new[] { VolumeQueryStatus.Clear, VolumeQueryStatus.Contact, VolumeQueryStatus.InitialOverlap, VolumeQueryStatus.BudgetExceeded })
            Assert.Contains(status, outcomes);
        Assert.IsGreaterThan(100, contacts);
        Assert.IsGreaterThan(20, longSweeps, "The queries must include sweeps with many advancement steps.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CoherentSweepKeepsEveryContactOfAGroove(bool projected)
    {
        Vector3 low = new(63, 50, 60), high = new(63, 76, 60);
        using var fixture = new Fixture([[Triangle(low, high, new(50, 63, 73)), Triangle(low, new(76, 63, 73), high)]]);
        var origin = fixture.Generation.Selection.Minimum.Vertex(0, 0, 0);
        var start = new PlanetVector(origin.X + 63, origin.Y + 63, origin.Z + 60 + (.25 + Skin / 2) * Math.Sqrt(2));
        foreach (var motion in new PlanetVector[] { new(0, 0, -.01), new(.002, .01, -.003), default })
        {
            var expected = Sweep(fixture, start, motion, VolumeQueryLimits.Default, projected, new VolumeCollisionCoherentCache[1],
                new LooseBodyHoldTrace(false), false, out var expectedManifold);
            var actual = Sweep(fixture, start, motion, VolumeQueryLimits.Default, projected, new VolumeCollisionCoherentCache[1],
                null, false, out var actualManifold);
            Assert.AreEqual(expected, actual);
            CollectionAssert.AreEqual(expectedManifold, actualManifold);
            if (motion is not { X: 0, Z: < 0 }) continue;
            Assert.AreEqual(VolumeQueryStatus.Contact, actual.Status);
            Assert.HasCount(2, actualManifold);
        }
    }

    private static VolumeSweepResult Sweep(Fixture fixture, PlanetVector start, PlanetVector motion, VolumeQueryLimits limits,
        bool projected, VolumeCollisionCoherentCache[] cache, LooseBodyHoldTrace? trace, bool densityClear, out VolumeContactProposal[] proposals)
    {
        Span<VolumeContactProposal> storage = stackalloc VolumeContactProposal[VolumeCollisionContactManifold.Capacity];
        var manifold = new VolumeCollisionContactManifold(storage);
        var result = VolumeCollision.Sweep(fixture.Generation, new(start, start, .25), motion, limits, ref manifold,
            trace: trace, coherentCache: cache, projectedContact: projected, densityClear: densityClear);
        proposals = manifold.Available ? storage[..manifold.Count].ToArray() : [];
        return result;
    }

    private static VolumeTriangle[] Terrain(Random random, float height)
    {
        const int cells = 8;
        var points = new Vector3[(cells + 1) * (cells + 1)];
        for (int y = 0; y <= cells; y++)
        for (int x = 0; x <= cells; x++)
            points[y * (cells + 1) + x] = new(59 + x, 59 + y, height + (float)random.NextDouble() * (random.Next(4) == 0 ? 1.5f : .05f));
        var triangles = new List<VolumeTriangle>();
        for (int y = 0; y < cells; y++)
        for (int x = 0; x < cells; x++)
        {
            var a = points[y * (cells + 1) + x]; var b = points[y * (cells + 1) + x + 1];
            var c = points[(y + 1) * (cells + 1) + x]; var d = points[(y + 1) * (cells + 1) + x + 1];
            triangles.Add(Triangle(a, b, c)); triangles.Add(Triangle(b, d, c));
            if (random.Next(5) == 0) triangles.Add(Triangle(a, b, c) with { IsTransition = true });
        }
        return [.. triangles];
    }

    private static VolumeTriangle Triangle(Vector3 a, Vector3 b, Vector3 c) =>
        new(new(a, Vector3.UnitZ, 1), new(b, Vector3.UnitZ, 1), new(c, Vector3.UnitZ, 1));
}
