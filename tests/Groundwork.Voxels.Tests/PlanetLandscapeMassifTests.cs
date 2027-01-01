using static Groundwork.Voxels.Tests.PlanetLandscapeTests;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetLandscapeMassifTests
{
    private const int Edge = 192, Height = 700;
    private static readonly PlanetReliefMap[] Maps = [Peaks(1), Peaks(2)];
    internal static readonly PlanetLandscapeShape Massifs = Lakes with
    {
        MountainPermille = 450, MountainHeightCells = Height, LedgeHeightCells = 16, ReliefScaleCells = 1024, Reliefs = Maps,
    };

    // Sharp peaks with slopes of about 50 degrees and a flat valley floor.
    private static PlanetReliefMap Peaks(int seed)
    {
        var random = new Random(seed);
        var peaks = Enumerable.Range(0, 14).Select(_ => (X: random.Next(Edge), Y: random.Next(Edge), H: random.Next(30_000, 65_536))).ToArray();
        var heights = new ushort[Edge * Edge];
        for (var y = 0; y < Edge; y++)
        for (var x = 0; x < Edge; x++)
            heights[y * Edge + x] = (ushort)Math.Max(0, peaks.Max(peak => peak.H - 900 * Math.Max(Math.Abs(x - peak.X), Math.Abs(y - peak.Y))));
        return new(Edge, 8, heights);
    }

    private static (PlanetDensityField Field, (double X, double Y, double Z)[] Places) Mountains(ulong seed, int count, float least = 20)
    {
        var field = Field(seed, Massifs);
        var random = new Random(7);
        var places = new List<(double X, double Y, double Z)>();
        while (places.Count < count)
        {
            var direction = Direction(random);
            if (field.SampleLandscape(At(direction, Radius)).Mountain >= least)
                places.Add(direction);
        }
        return (field, [.. places]);
    }

    [TestMethod]
    public void RowsPartsAndScalarSamplesAreTheSame()
    {
        foreach (var seed in Seeds)
        {
            var (field, places) = Mountains(seed, 6);
            foreach (var place in places)
            {
                var surface = Surface(field, place);
                var key = new LatticeBrick(surface.X >> 5, surface.Y >> 5, surface.Z >> 5);
                using var lease = Generate(new PlanetBrickStore(Field(seed, Massifs), PlanetBrickStore.BrickPayloadBytes, 1), key);
                for (var z = 0; z <= 32; z += 4)
                for (var y = 0; y <= 32; y += 4)
                for (var x = 0; x <= 32; x++)
                    Assert.AreEqual(field.SampleDensity(key.Vertex(x, y, z)), lease.ReadDensity(x, y, z), $"{seed} {key} {x},{y},{z}");
            }
        }
    }

    [TestMethod]
    public void BoundsHoldEverySample()
    {
        var (field, places) = Mountains(42, 150);
        foreach (var direction in places)
        {
            var surface = Surface(field, direction);
            var minimum = new LatticeCoordinate(surface.X - 9, surface.Y - 3, surface.Z - 5);
            var maximum = new LatticeCoordinate(minimum.X + 16, minimum.Y + 8, minimum.Z + 8);
            var local = field.GetLocalDensityInterval(minimum, maximum);
            var global = field.GetDensityInterval(minimum, maximum);
            Assert.IsTrue(global.Minimum <= local.Minimum && local.Maximum <= global.Maximum);
            for (var z = minimum.Z; z <= maximum.Z; z++)
            for (var y = minimum.Y; y <= maximum.Y; y++)
            for (var x = minimum.X; x <= maximum.X; x++)
                Assert.IsTrue(field.SampleDensity(new LatticeCoordinate(x, y, z)) is var density && local.Minimum <= density && density <= local.Maximum);
        }
    }

    // On a steep slope a vertex beside the ray is as much higher or lower as the ray moves on, so these rays go through vertices.
    [TestMethod]
    public void ARayFromTheCentreMeetsTheGroundOnce()
    {
        var rays = 0;
        foreach (var seed in Seeds)
        {
            var field = Field(seed, Massifs);
            for (var z = -7; z <= 7; z++)
            for (var y = -7; y <= 7; y++)
            for (var x = -7; x <= 7; x++)
            {
                if (System.Numerics.BigInteger.GreatestCommonDivisor(System.Numerics.BigInteger.GreatestCommonDivisor(x, y), z) != 1)
                    continue;
                var length = Math.Sqrt(x * x + y * y + z * z);
                var first = (int)(Radius / length);
                if (field.SampleLandscape(new(first * x, first * y, first * z)).Mountain < 20)
                    continue;
                rays++;
                var previous = long.MinValue;
                for (var step = first; step * length < Radius + Height + 40; step++)
                {
                    var density = field.SampleDensity(new LatticeCoordinate(step * x, step * y, step * z));
                    Assert.IsGreaterThan(previous, density, $"{seed}: {step} times ({x}, {y}, {z})");
                    previous = density;
                }
            }
        }
        Assert.IsGreaterThan(100, rays);
    }

    // A map that is high everywhere has no foot of its own, so only the edge of the massif can bring it down.
    [TestMethod]
    public void AHighMapEndsWithoutAStep()
    {
        var heights = new ushort[Edge * Edge];
        Array.Fill(heights, ushort.MaxValue);
        var field = Field(42, Massifs with { Reliefs = [new(Edge, 8, heights)] });
        var random = new Random(7);
        var edges = 0;
        for (var route = 0; route < 4000; route++)
        {
            (double X, double Y, double Z) start = Direction(random);
            (double X, double Y, double Z) end = Direction(random);
            var previous = -1f;
            for (var step = 0; step < 400; step++)
            {
                // Half a cell at a time.
                var t = step * .5 / Radius;
                var place = (X: start.X + end.X * t, Y: start.Y + end.Y * t, Z: start.Z + end.Z * t);
                var length = Math.Sqrt(place.X * place.X + place.Y * place.Y + place.Z * place.Z);
                var mountain = field.SampleLandscape(At((place.X / length, place.Y / length, place.Z / length), Radius)).Mountain;
                if (previous >= 0 && previous == 0 != (mountain == 0))
                {
                    edges++;
                    Assert.IsLessThan(4, Math.Max(previous, mountain), $"route {route}, step {step}");
                }
                previous = mountain;
            }
        }
        Assert.IsGreaterThan(20, edges);
    }

    [TestMethod]
    public void DistantElevationStaysCloseToTheGround()
    {
        var (field, places) = Mountains(42, 1500);
        var differences = places.Select(place => At(place, Radius)).Select(vertex => Math.Abs(field.SampleDistantElevation(vertex) -
            field.SampleLandform(vertex).Elevation / (double)PlanetDensityField.UnitsPerCell)).Order().ToArray();
        Console.WriteLine($"mean {differences.Average():F2}, p95 {differences[^75]:F2}, worst {differences[^1]:F2}");
        Assert.IsLessThan(1, differences.Average());
        Assert.IsLessThan(4, differences[^75]);
    }

    [TestMethod]
    public void EverySeedHasHighMassifsThatEndOnLand()
    {
        foreach (var seed in Seeds.Concat(Enumerable.Range(0, 12).Select(static i => (ulong)i)))
        {
            var field = Field(seed, Massifs);
            var random = new Random(1);
            double highest = 0;
            int land = 0, mountain = 0;
            for (var i = 0; i < 20_000; i++)
            {
                var vertex = At(Direction(random), Radius);
                var sample = field.SampleLandscape(vertex);
                if (sample.Inland == 0)
                {
                    Assert.AreEqual(0, sample.Mountain, "A massif stands in the sea.");
                    continue;
                }
                land++;
                mountain += sample.Mountain > 60 ? 1 : 0;
                highest = Math.Max(highest, sample.Height);
            }
            Console.WriteLine($"{seed}: highest {highest:F0}, {100.0 * mountain / land:F0} % of the land higher than 60 cells above its plain");
            Assert.IsGreaterThan(.6 * Height, highest);
            Assert.IsLessThanOrEqualTo(Height + Massifs.PlainHeightCells + Massifs.HillHeightCells, highest);
            Assert.IsTrue(mountain > .02 * land && mountain < .4 * land);
        }
    }

    [TestMethod]
    public void NeighboursAndEdgesLeaveNoStep()
    {
        var (field, places) = Mountains(42, 400, 1);
        var steepest = 0d;
        foreach (var (x, y, z) in places)
        {
            var size = 4 * Math.Sqrt(x * x + y * y + z * z) / Radius;
            for (var step = 0; step < 100; step++)
                steepest = Math.Max(steepest, Math.Abs(Ground(x + step * size, y, z) - Ground(x + (step + 1) * size, y, z)));
        }
        // The maps rise by at most 20 cells over a way of 4, across the peaks, and the other slopes add to it.
        Console.WriteLine($"Steepest step {steepest:F1} cells");
        Assert.IsLessThan(20, steepest);

        double Ground(double x, double y, double z) => field.SampleLandscape(At((x, y, z), Radius)).Height;
    }

    [TestMethod]
    public void QueriesFromManyThreadsRepeatAndDoNotAllocateOnceWarm()
    {
        var (field, places) = Mountains(42, 300);
        var alone = places.Select(place => field.SampleDistantElevation(At(place, Radius))).ToArray();
        var fresh = Field(42, Massifs);
        var together = new double[places.Length];
        Parallel.For(0, places.Length, i => together[^(i + 1)] = fresh.SampleDistantElevation(At(places[^(i + 1)], Radius)));
        CollectionAssert.AreEqual(alone, together);

        var vertex = Surface(field, places[0]);
        var sum = field.SampleDistantElevation(vertex) + field.SampleDensity(vertex);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            sum += field.SampleDistantElevation(vertex) + field.SampleDensity(vertex);
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.AreNotEqual(0, sum);
    }

    [TestMethod]
    public void IdentityCoversTheMapsAndOthersAreRefused()
    {
        static string Id(PlanetLandscapeShape shape) => new PlanetLandscapeRecipe(shape, 48, 7, 19).ParameterSha256;
        var heights = new ushort[256];
        var flat = new PlanetReliefMap(16, 8, heights);
        heights[7] = 1;
        Assert.HasCount(7, new[]
        {
            Id(Lakes), Id(Massifs), Id(Massifs with { ReliefScaleCells = 1025 }), Id(Massifs with { Reliefs = [Maps[0]] }),
            Id(Massifs with { Reliefs = [Maps[1], Maps[0]] }), Id(Massifs with { Reliefs = [flat] }),
            Id(Massifs with { Reliefs = [new(16, 8, heights)] }),
        }.ToHashSet());
        Assert.AreNotEqual(flat.Sha256, new PlanetReliefMap(16, 9, new ushort[256]).Sha256);

        // The recipe keeps its own list.
        var list = new List<PlanetReliefMap> { Maps[0] };
        var recipe = new PlanetLandscapeRecipe(Massifs with { Reliefs = list }, 48, 7, 19);
        list.Clear();
        Assert.HasCount(1, recipe.Shape.Reliefs);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Id(Massifs with { ReliefScaleCells = 255 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Id(Massifs with { ReliefScaleCells = 0 }));
        Assert.ThrowsExactly<ArgumentException>(() => Id(Massifs with { Reliefs = [] }));
        Assert.ThrowsExactly<ArgumentException>(() => Id(Massifs with { GullyDepthCells = 8 }));
        Assert.ThrowsExactly<ArgumentException>(() => Id(Massifs with { Reliefs = [null!] }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlanetReliefMap(15, 8, new ushort[225]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlanetReliefMap(16, 7, new ushort[256]));
        Assert.ThrowsExactly<ArgumentException>(() => new PlanetReliefMap(16, 8, new ushort[255]));
    }
}
