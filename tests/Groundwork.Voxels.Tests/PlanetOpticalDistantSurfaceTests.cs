using System.Collections.Concurrent;
using System.Numerics;
using static Groundwork.Voxels.Tests.PlanetLandscapeTests;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetOpticalDistantSurfaceTests
{
    private const double Range = 400;
    private static readonly PlanetDensityField Ground = Field(42, PlanetLandscapeMassifTests.Massifs);
    private static readonly PlanetDistantTerrain Plain = Build();

    private static PlanetDistantTerrain Build()
    {
        var direction = Direction(new Random(679));
        var place = At(direction, Radius + Ground.SampleDistantElevation(At(direction, Radius)) + 2);
        return PlanetDistantTerrain.Build(new PlanetHorizon(Ground, hasSea: true), VolumeStreamingSelection.Select(Ground.Descriptor, new(place.X, place.Y, place.Z), new(1, 0, 0)),
            Range, 8_000, 90_000);
    }

    // Uneven on purpose: neighbours differ, so a place with two heights would open a gap.
    private static PlanetDistantSurface Crowns(in PlanetDistantPlace place) => new(
        (uint)HashCode.Combine(place.Material, (long)(place.PositionMeters.X * 64)) | 0xff000000,
        (float)(Math.Abs(Math.Sin(place.PositionMeters.X * .7) * Math.Cos(place.PositionMeters.Z * .9)) * 12));

    [TestMethod]
    public void AFlatSurfaceOnlyAddsColors()
    {
        var flat = Plain.WithSurface(static (in PlanetDistantPlace _) => new(0x80123456, 0));
        Assert.IsTrue(Plain.Mesh.Colors.IsEmpty);
        Assert.IsTrue(flat.Mesh.Triangles.SequenceEqual(Plain.Mesh.Triangles));
        Assert.AreEqual(Plain.Mesh.Triangles.Length * 3, flat.Mesh.Colors.Length);
        Assert.IsFalse(flat.Mesh.Colors.ContainsAnyExcept(0x80123456));
        Assert.AreEqual((Plain.MinimumMeters, Plain.MaximumMeters, Plain.OuterRadiusMeters, Plain.SheetTriangles, Plain.ReachesHorizon, Plain.RangeMeters),
            (flat.MinimumMeters, flat.MaximumMeters, flat.OuterRadiusMeters, flat.SheetTriangles, flat.ReachesHorizon, flat.RangeMeters));
        Assert.IsTrue(flat.Surrounds(Plain.Descriptor, Plain.Minimum, Plain.Width));
    }

    [TestMethod]
    public void EveryPlaceRisesOnceAndTheEdgeOfTheWindowStays()
    {
        Assert.IsTrue(Plain.ReachesHorizon);
        var before = Plain.Mesh.Triangles.ToArray();
        var asked = new ConcurrentDictionary<PlanetVector, PlanetDistantPlace>();
        var raised = Plain.WithSurface((in PlanetDistantPlace place) =>
        {
            Assert.IsTrue(asked.TryAdd(place.PositionMeters, place), "A place was asked twice.");
            return Crowns(place);
        });
        Assert.IsTrue(Plain.Mesh.Triangles.SequenceEqual(before), "The natural ground changed.");

        var origin = Plain.Mesh.Origin;
        var low = Plain.Minimum.Vertex(0, 0, 0);
        var half = Plain.Width * 16d;
        var middle = new PlanetVector(low.X + half, low.Y + half, low.Z + half);
        var moved = new Dictionary<Vector3, Vector3>();
        int kept = 0, inside = 0, first = 0;
        for (var index = 0; index < before.Length * 3; index++)
        {
            var (from, to) = (Corner(before[index / 3], index % 3), Corner(raised.Mesh.Triangles[index / 3], index % 3));
            Assert.AreEqual((from.Normal, from.Material), (to.Normal, to.Material));
            var natural = new PlanetVector(origin.X + (double)from.Position.X, origin.Y + (double)from.Position.Y, origin.Z + (double)from.Position.Z);
            var place = asked[natural];
            var wanted = Crowns(place);
            Assert.AreEqual(wanted.Color, raised.Mesh.Colors[index]);
            if (!moved.TryAdd(from.Position, to.Position))
            {
                Assert.AreEqual(moved[from.Position], to.Position, "Triangles that met no longer meet.");
                continue;
            }
            var actual = new PlanetVector(origin.X + (double)to.Position.X, origin.Y + (double)to.Position.Y, origin.Z + (double)to.Position.Z);
            var near = Math.Max(Math.Abs(natural.X - middle.X), Math.Max(Math.Abs(natural.Y - middle.Y), Math.Abs(natural.Z - middle.Z))) <= half;
            inside += near ? 1 : 0;
            // Half a diagonal of the widest cell before its range the sheet covers all ground.
            if (index >= 3 * Plain.SheetTriangles && place.DistanceMeters < Range - 20 * Math.Sqrt(.5) - 1)
            {
                Assert.AreEqual(from.Position, to.Position, "Ground below the end of the sheet rose.");
                first++;
                continue;
            }
            if (from.Position == to.Position && wanted.RiseMeters > .01f)
                kept++;
            else if (near)
                Assert.AreEqual(from.Position, to.Position, "Ground below the near window rose.");
            else
            {
                // Straight up, by the rise. Stored floats are a few thousandths off at this distance.
                var length = Length(natural);
                Assert.AreEqual(length + wanted.RiseMeters, Length(actual), .01);
                Assert.AreEqual(1, (natural.X * actual.X + natural.Y * actual.Y + natural.Z * actual.Z) / length / Length(actual), 1e-9);
            }
            Assert.IsTrue(actual.X > raised.MinimumMeters.X && actual.Y > raised.MinimumMeters.Y && actual.Z > raised.MinimumMeters.Z &&
                actual.X < raised.MaximumMeters.X && actual.Y < raised.MaximumMeters.Y && actual.Z < raised.MaximumMeters.Z);
            Assert.IsLessThanOrEqualTo(raised.OuterRadiusMeters, Length(actual));
        }
        Assert.HasCount(moved.Count, asked);
        Assert.IsGreaterThan(20, inside);
        Assert.IsGreaterThan(20, first);
        Assert.IsTrue(kept >= inside - 5 && kept < 500, $"{kept} places stayed, {inside} lie below the window.");
        Assert.IsTrue(raised.Mesh.Triangles.SequenceEqual(Plain.WithSurface(Crowns).Mesh.Triangles));
    }

    // Steep groups up to the largest rise, across patches whose cells differ in width.
    [TestMethod]
    public void TheLargestRiseOpensNoGapBetweenPatches()
    {
        var wide = new ConcurrentBag<double>();
        var raised = Plain.WithSurface((in PlanetDistantPlace place) =>
        {
            wide.Add(place.CellMeters);
            var (x, y, z) = (place.PositionMeters.X / 40, place.PositionMeters.Y / 40, place.PositionMeters.Z / 40);
            return new(0, (float)PlanetDistantTerrain.MaximumRiseCells * (float)Math.Clamp(2 * (Math.Sin(x) + Math.Sin(y) + Math.Sin(z)), 0, 1));
        });
        Assert.IsGreaterThan(4 * wide.Min(), wide.Max());
        var (before, after) = (Edges(Plain), Edges(raised));
        Assert.HasCount(before.Count, after);
        var (open, still) = (before.Count(edge => !before.Contains((edge.To, edge.From))), after.Count(edge => !after.Contains((edge.To, edge.From))));
        Assert.AreEqual(open, still);
        // The rest ends below the sheet, at the horizon or in the sea.
        Assert.IsLessThan(before.Count / 20, open);

        static HashSet<(Vector3 From, Vector3 To)> Edges(PlanetDistantTerrain ground)
        {
            var edges = new HashSet<(Vector3, Vector3)>();
            foreach (ref readonly var triangle in ground.Mesh.Triangles[ground.SheetTriangles..])
            {
                edges.Add((triangle.A.Position, triangle.B.Position));
                edges.Add((triangle.B.Position, triangle.C.Position));
                edges.Add((triangle.C.Position, triangle.A.Position));
            }
            return edges;
        }
    }

    [TestMethod]
    public void DistanceAndCellWidthDescribeThePlace()
    {
        var sheet = new List<(double Distance, double Cell)>();
        var beyond = new List<(double Distance, double Cell)>();
        var known = new ConcurrentDictionary<PlanetVector, PlanetDistantPlace>();
        _ = Plain.WithSurface((in PlanetDistantPlace place) =>
        {
            known[place.PositionMeters] = place;
            return default;
        });
        var origin = Plain.Mesh.Origin;
        for (var index = 0; index < Plain.Mesh.Triangles.Length; index++)
            for (var corner = 0; corner < 3; corner++)
            {
                var position = Corner(Plain.Mesh.Triangles[index], corner).Position;
                var place = known[new(origin.X + (double)position.X, origin.Y + (double)position.Y, origin.Z + (double)position.Z)];
                (index < Plain.SheetTriangles ? sheet : beyond).Add((place.DistanceMeters, place.CellMeters));
            }
        // The sheet has 4 m cells at the window and nearly 20 m at its end, half of that where it is rough.
        Assert.IsTrue(sheet.All(static place => place.Distance < Range + 16 && place.Cell is > 1.9 and < 21), $"{sheet.Max(static place => place.Cell)}");
        Assert.IsTrue(sheet.Any(static place => place.Cell < 5) && sheet.Any(static place => place.Cell > 15), $"{sheet.Min(static place => place.Cell)} {sheet.Max(static place => place.Cell)}");
        Assert.IsGreaterThan(Range - 40, beyond.Min(static place => place.Distance));
        // Wide cells of the coarsest patches lie far away only.
        Assert.IsTrue(beyond.All(static place => place.Cell is > 4 and < 130), $"{beyond.Min(static place => place.Cell)} {beyond.Max(static place => place.Cell)}");
        Assert.IsGreaterThan(2000, beyond.Max(static place => place.Distance));
    }

    [TestMethod]
    public void WrongSurfacesAreRefused()
    {
        foreach (var rise in new[] { -.01f, (float)PlanetDistantTerrain.MaximumRiseCells + 1, float.NaN, float.PositiveInfinity })
            Assert.ThrowsExactly<ArgumentException>(() => Plain.WithSurface((in PlanetDistantPlace _) => new(0, rise)));
        Assert.ThrowsExactly<ArgumentNullException>(() => Plain.WithSurface(null!));
        Assert.ThrowsExactly<InvalidOperationException>(() => Plain.WithSurface(Crowns).WithSurface(Crowns));
        Assert.ThrowsExactly<NotSupportedException>(() => Plain.WithSurface(static (in PlanetDistantPlace _) => throw new NotSupportedException()));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => Plain.WithSurface(Crowns, cancelled.Token));
    }

    private static VolumeVertex Corner(in VolumeTriangle triangle, int corner) => corner switch { 0 => triangle.A, 1 => triangle.B, _ => triangle.C };

    private static double Length(PlanetVector place) => Math.Sqrt(place.X * place.X + place.Y * place.Y + place.Z * place.Z);
}
