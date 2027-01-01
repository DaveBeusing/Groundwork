using System.Numerics;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetOpticalDistantTerrainTests
{
    private const int Unit = PlanetDensityField.UnitsPerCell;
    private const double Range = 400;
    private static readonly PlanetLandformRecipe Landform = new(1024, -24 * Unit, 32 * Unit,
        new(192, 24 * Unit), new(96, 12 * Unit), new(24, 2 * Unit), 48, 7, 19);
    private static readonly PlanetVector[] Directions = [new(0, 1, 0), new(-0.6, 0.48, 0.64), new(1, -1, 1)];

    private static IPlanetBrickSource Field(uint generator, ulong seed = 42)
    {
        if (generator == PlanetDensityField.LandscapeGeneratorVersion)
            return PlanetLandscapeTests.Field(seed, radius: 4096);
        var geology = new PlanetGeologyRecipe(Landform, 4, 92, 19, 1, 7, 0, 8, 104, 65536, 65536, 21, 22, 24, 26);
        var connected = new PlanetConnectedRecipe(geology, 2, 512, 384, 256, 128);
        var parameters = generator switch
        {
            1 => Landform.ParameterSha256,
            2 => geology.ParameterSha256,
            _ => connected.ParameterSha256,
        };
        var descriptor = new PlanetDescriptor(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), seed, generator, 1, 1, parameters, 4096);
        return generator switch
        {
            1 => new PlanetDensityField(descriptor, Landform),
            2 => new PlanetGeologyField(descriptor, geology),
            _ => PlanetTerrainGenerator.CreateConnected(descriptor, connected),
        };
    }

    private static double Elevation(IPlanetBrickSource source, LatticeCoordinate vertex) =>
        (source is PlanetDensityField density ? density.SampleLandform(vertex) : ((PlanetGeologyField)source).SampleLandform(vertex))
            .Elevation / (double)Unit;

    private static VolumeStreamingSelection Window(IPlanetBrickSource source, PlanetVector direction, double offset = 0)
    {
        var length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
        var radius = source.Descriptor.RadiusMeters;
        for (var iteration = 0; iteration < 12; iteration++)
            radius = source.Descriptor.RadiusMeters + Elevation(source, new((long)Math.Round(direction.X / length * radius),
                (long)Math.Round(direction.Y / length * radius), (long)Math.Round(direction.Z / length * radius)));
        return VolumeStreamingSelection.Select(source.Descriptor, new(direction.X / length * radius + offset,
            direction.Y / length * radius, direction.Z / length * radius), new(1, 0, 0));
    }

    // Trilinear uncarved density: the field that the coarse sheet approximates.
    private static double Density(IPlanetBrickSource source, double x, double y, double z)
    {
        var low = new LatticeCoordinate((long)Math.Floor(x), (long)Math.Floor(y), (long)Math.Floor(z));
        double fx = x - low.X, fy = y - low.Y, fz = z - low.Z, sum = 0;
        for (var corner = 0; corner < 8; corner++)
        {
            var vertex = new LatticeCoordinate(low.X + (corner & 1), low.Y + (corner >> 1 & 1), low.Z + (corner >> 2));
            var density = source is PlanetGeologyField geology ? geology.SampleUncarvedDensity(vertex) : source.SampleDensity(vertex);
            sum += density / (double)Unit * ((corner & 1) == 0 ? 1 - fx : fx) *
                ((corner >> 1 & 1) == 0 ? 1 - fy : fy) * (corner >> 2 == 0 ? 1 - fz : fz);
        }
        return sum;
    }

    [TestMethod]
    [DataRow(1u)]
    [DataRow(2u)]
    [DataRow(3u)]
    [DataRow(5u)]
    public void SheetFollowsTheLandformOutsideAndStaysBelowItInsideTheWindow(uint generator)
    {
        var source = Field(generator);
        foreach (var direction in Directions)
        {
            var window = Window(source, direction);
            var sheet = PlanetDistantTerrain.Build(source, window, Range);
            Assert.IsTrue(sheet.Surrounds(source.Descriptor, window.Minimum, window.Width));
            var low = window.Minimum.Vertex(0, 0, 0);
            var edge = window.Width * 32;
            var origin = sheet.Mesh.Origin;
            var inside = 0;
            var errors = new List<double>();
            for (var index = 0; index < sheet.Mesh.Triangles.Length; index++)
            {
                var triangle = sheet.Mesh.Triangles[index];
                foreach (var (b, c) in new[] { (1 / 3f, 1 / 3f), (0.5f, 0.5f), (0.5f, 0), (0, 0.5f) })
                {
                    var local = triangle.A.Position * (1 - b - c) + triangle.B.Position * b + triangle.C.Position * c;
                    double x = origin.X + (double)local.X, y = origin.Y + (double)local.Y, z = origin.Z + (double)local.Z;
                    if (x >= low.X && x <= low.X + edge && y >= low.Y && y <= low.Y + edge && z >= low.Z && z <= low.Z + edge)
                    {
                        inside++;
                        Assert.IsLessThan(0, Density(source, x, y, z), "Near terrain must cover the overlapping sheet.");
                    }
                    else if (index % 7 == 0)
                        errors.Add(Math.Abs(Density(source, x, y, z)));
                }
            }
            Assert.IsGreaterThan(0, inside, "The sheet must reach under the near window.");
            errors.Sort();
            Assert.IsLessThan(generator == 3 ? 0.5 : 0.25, errors[errors.Count / 2]);
            Assert.IsLessThan(generator == 3 ? 6 : 2.5, errors[errors.Count * 99 / 100]);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SheetStaysBelowTheGroundOnTheSteepestMountains(bool rivers)
    {
        var source = PlanetLandscapeTests.Field(42, rivers ? PlanetLandscapeTests.Rivers : null);
        // The steepest of evenly spread places, without two on the same slope.
        var steepest = Enumerable.Range(0, 6000).Select(index =>
        {
            var x = 1 - (2 * index + 1) / 6000d;
            var (sin, cos) = Math.SinCos(index * 2.399963229728653);
            var side = Math.Sqrt(1 - x * x);
            return new PlanetVector(x, side * sin, side * cos);
        }).OrderByDescending(direction => Math.Abs(Rise(direction, 8, 0)) + Math.Abs(Rise(direction, 0, 8))).Take(6);
        var inside = 0;
        foreach (var direction in steepest)
        {
            var window = Window(source, direction);
            var sheet = PlanetDistantTerrain.Build(source, window, Range);
            var low = window.Minimum.Vertex(0, 0, 0);
            var edge = window.Width * 32;
            var origin = sheet.Mesh.Origin;
            foreach (var triangle in sheet.Mesh.Triangles)
            foreach (var (b, c) in new[] { (0, 0), (1 / 3f, 1 / 3f), (0.5f, 0.5f), (0.5f, 0), (0, 0.5f) })
            {
                var local = triangle.A.Position * (1 - b - c) + triangle.B.Position * b + triangle.C.Position * c;
                double x = origin.X + (double)local.X, y = origin.Y + (double)local.Y, z = origin.Z + (double)local.Z;
                if (x < low.X || x > low.X + edge || y < low.Y || y > low.Y + edge || z < low.Z || z > low.Z + edge)
                    continue;
                inside++;
                Assert.IsLessThan(0, Density(source, x, y, z), "Near terrain must cover the overlapping sheet.");
            }
        }
        Assert.IsGreaterThan(5000, inside);

        double Rise(PlanetVector direction, int y, int z)
        {
            var radius = source.Descriptor.RadiusMeters;
            long X(double value) => (long)Math.Round(value * radius);
            return source.SampleDistantElevation(new(X(direction.X), X(direction.Y) + y, X(direction.Z) + z)) -
                source.SampleDistantElevation(new(X(direction.X), X(direction.Y) - y, X(direction.Z) - z));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DryShoresStayAboveTheWaterAroundTheWindow(bool lakes)
    {
        var source = PlanetLandscapeTests.Field(42, lakes ? PlanetLandscapeTests.Lakes : null);
        var radius = source.Descriptor.RadiusMeters;
        // Evenly spread places on flat, dry ground close to the sea or to a lake.
        var beaches = Enumerable.Range(0, lakes ? 200_000 : 20_000).Select(index =>
        {
            var x = 1 - (2 * index + 1) / (lakes ? 200_000d : 20_000);
            var (sin, cos) = Math.SinCos(index * 2.399963229728653);
            var side = Math.Sqrt(1 - x * x);
            return new PlanetVector(x, side * sin, side * cos);
        }).Where(direction => (!lakes || Level(direction) > 0) && Height(direction) - Level(direction) is > 0.3 and < 1.5).Take(12).ToArray();
        Assert.HasCount(12, beaches);
        double dry = 0, flooded = 0;
        foreach (var beach in beaches)
        {
            var window = Window(source, beach);
            var sheet = PlanetDistantTerrain.Build(source, window, Range);
            var half = window.Width * PlanetDescriptor.BrickEdge / 2f;
            var origin = sheet.Mesh.Origin;
            foreach (var triangle in sheet.Mesh.Triangles)
            {
                var middle = (triangle.A.Position + triangle.B.Position + triangle.C.Position) / 3;
                var offset = Vector3.Abs(middle - new Vector3(half));
                var reach = Math.Max(offset.X, Math.Max(offset.Y, offset.Z));
                if (reach <= half || reach > half + 8)
                    continue;
                double x = origin.X + (double)middle.X, y = origin.Y + (double)middle.Y, z = origin.Z + (double)middle.Z;
                var length = Math.Sqrt(x * x + y * y + z * z);
                var place = new PlanetVector(x / length, y / length, z / length);
                var level = Level(place);
                if (lakes && level == 0 || Height(place) - level is not (> 0.1 and < 2))
                    continue;
                var area = Vector3.Cross(triangle.B.Position - triangle.A.Position, triangle.C.Position - triangle.A.Position).Length() / 2;
                dry += area;
                if (length < radius + level)
                    flooded += area;
            }
        }
        Assert.IsGreaterThan(500, dry);
        Assert.IsLessThan(0.1, flooded / dry, "Water must not flood dry ground around the window.");

        double Level(PlanetVector direction)
        {
            var found = new PlanetLake[1];
            return source.FindLakes(new((long)(direction.X * radius), (long)(direction.Y * radius), (long)(direction.Z * radius)), 0, found) == 0
                ? 0 : found[0].LevelCells;
        }

        double Height(PlanetVector direction)
        {
            var height = 0d;
            for (var iteration = 0; iteration < 4; iteration++)
                height = Elevation(source, new((long)Math.Round(direction.X * (radius + height)),
                    (long)Math.Round(direction.Y * (radius + height)), (long)Math.Round(direction.Z * (radius + height))));
            return height;
        }
    }

    [TestMethod]
    public void SheetIsClosedBetweenTheWindowAndItsRange()
    {
        var source = Field(1);
        var window = Window(source, Directions[1]);
        var sheet = PlanetDistantTerrain.Build(source, window, Range);
        var low = window.Minimum.Vertex(0, 0, 0);
        var edge = window.Width * 32;
        var center = new Vector3(edge / 2f);
        var edges = new Dictionary<(Vector3, Vector3), int>();
        foreach (var triangle in sheet.Mesh.Triangles)
        {
            Count(triangle.A.Position, triangle.B.Position);
            Count(triangle.B.Position, triangle.C.Position);
            Count(triangle.C.Position, triangle.A.Position);
        }
        var inner = 0;
        var outer = 0;
        foreach (var ((a, b), uses) in edges)
        {
            Assert.IsLessThanOrEqualTo(2, uses);
            if (uses == 2)
                continue;
            if (Contains(a) && Contains(b)) inner++;
            else if (Vector3.Distance((a + b) / 2, center) > Range - 40) outer++;
            else Assert.Fail($"Open edge between the window and the range: {a} {b}");
        }
        Assert.IsGreaterThan(0, inner);
        Assert.IsGreaterThan(0, outer);
        Assert.AreEqual(low, sheet.Mesh.Origin);

        bool Contains(Vector3 p) => p.X >= 0 && p.X <= edge && p.Y >= 0 && p.Y <= edge && p.Z >= 0 && p.Z <= edge;
        void Count(Vector3 a, Vector3 b)
        {
            var key = (a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z)) < 0 ? (a, b) : (b, a);
            edges[key] = edges.GetValueOrDefault(key) + 1;
        }
    }

    [TestMethod]
    public void SheetDependsOnlyOnSourceWindowAndRangeAndItsBoundsEncloseIt()
    {
        var source = Field(1, 478);
        var window = Window(source, Directions[0]);
        var moved = VolumeStreamingSelection.Select(source.Descriptor,
            new(window.Camera.X + 9, window.Camera.Y, window.Camera.Z - 7), new(0, 0, 1), previous: window);
        Assert.AreEqual(window.Minimum, moved.Minimum);
        Assert.AreNotEqual(window.Camera, moved.Camera);
        var first = PlanetDistantTerrain.Build(source, window, Range);
        var second = PlanetDistantTerrain.Build(source, moved, Range);
        Assert.IsTrue(first.Mesh.Triangles.SequenceEqual(second.Mesh.Triangles));
        Assert.IsFalse(first.Surrounds(source.Descriptor, new(window.Minimum.X + 2, window.Minimum.Y, window.Minimum.Z), window.Width));
        Assert.IsFalse(first.Surrounds(Field(1, 43).Descriptor, window.Minimum, window.Width));

        var origin = first.Mesh.Origin;
        foreach (var triangle in first.Mesh.Triangles)
        {
            var face = Vector3.Cross(triangle.B.Position - triangle.A.Position, triangle.C.Position - triangle.A.Position);
            foreach (var vertex in new[] { triangle.A, triangle.B, triangle.C })
            {
                double x = origin.X + (double)vertex.Position.X, y = origin.Y + (double)vertex.Position.Y,
                    z = origin.Z + (double)vertex.Position.Z;
                Assert.IsTrue(x > first.MinimumMeters.X && x < first.MaximumMeters.X && y > first.MinimumMeters.Y &&
                    y < first.MaximumMeters.Y && z > first.MinimumMeters.Z && z < first.MaximumMeters.Z);
                Assert.IsLessThan(first.OuterRadiusMeters, Math.Sqrt(x * x + y * y + z * z));
                Assert.AreEqual(1f, vertex.Normal.Length(), 1e-5f);
                Assert.IsGreaterThan(0f, Vector3.Dot(face, new((float)x, (float)y, (float)z)), "Triangles face outward.");
                Assert.IsTrue(vertex.Material is 7 or 19);
            }
        }
        Assert.IsLessThan(16_000, first.Mesh.Triangles.Length);
    }

    [TestMethod]
    public void InvalidRequestsAndCancellationAreRejected()
    {
        var source = Field(1);
        var window = Window(source, Directions[0]);
        foreach (var range in new[] { double.NaN, 0, PlanetDistantTerrain.MinimumRangeCells - 1, PlanetDistantTerrain.MaximumRangeCells + 1 })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PlanetDistantTerrain.Build(source, window, range));
        Assert.ThrowsExactly<ArgumentException>(() => PlanetDistantTerrain.Build(Field(1, 43), window, Range));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PlanetDistantTerrain.Build(source, window, Range, -1));
        Assert.ThrowsExactly<ArgumentException>(() => PlanetDistantTerrain.Build(new CustomSource(source.Descriptor), window, Range));
        var deep = VolumeStreamingSelection.Select(source.Descriptor, new(0, 100, 0), new(1, 0, 0));
        Assert.ThrowsExactly<ArgumentException>(() => PlanetDistantTerrain.Build(source, deep, Range));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => PlanetDistantTerrain.Build(source, window, Range, cancelled.Token));
    }

    private sealed class CustomSource(PlanetDescriptor descriptor) : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor { get; } = descriptor;
        public long SampleDensity(LatticeCoordinate vertex) => 1;
        public ushort SampleMaterial(LatticeCoordinate cell) => 1;
    }
}
