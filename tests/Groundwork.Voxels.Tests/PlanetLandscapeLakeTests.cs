using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetLandscapeLakeTests
{
    private const double Radius = 8192;

    [TestMethod]
    [DataRow(42UL, false)]
    [DataRow(1UL, false)]
    [DataRow(ulong.MaxValue, false)]
    [DataRow(42UL, true)]
    [DataRow(1UL, true)]
    public void TheGroundHoldsTheWaterOfEveryLake(ulong seed, bool eroded)
    {
        var field = PlanetLandscapeTests.Field(seed, eroded ? PlanetLandscapeTests.Eroded : PlanetLandscapeTests.Lakes);
        var lakes = All(field);
        double lowest = double.MaxValue, high = 0, area = 0;
        var (mountain, fewest) = (0, 48);
        foreach (var lake in lakes)
        {
            var ways = Enumerable.Range(0, 48).Count(step => LeadsOut(field, lake, step * Math.Tau / 48));
            Assert.IsGreaterThan(12, ways, $"{lake} has steep banks on all sides.");
            fewest = Math.Min(fewest, ways);
            var bed = Ground(field, lake, 0, 0);
            Assert.IsLessThan(lake.LevelCells - Math.Min(8, .6 * lake.LevelCells), bed, $"{lake} has no depth.");
            Assert.IsGreaterThan(0, bed, $"{lake} reaches below the sea level.");
            // The whole last tenth of the water circle is dry on the exact ground.
            for (var step = 0; step < 48; step++)
            for (var part = .9; part <= 1; part += .05)
            {
                var bank = Ground(field, lake, step * Math.Tau / 48, part * lake.RadiusCells) - lake.LevelCells;
                Assert.IsGreaterThan(0, bank, $"{lake} runs out at {step}: {bank}.");
                lowest = Math.Min(lowest, bank);
            }
            high = Math.Max(high, lake.LevelCells);
            mountain += lake.LevelCells > 60 ? 1 : 0;
            area += Math.PI * lake.RadiusCells * lake.RadiusCells;
        }
        Console.WriteLine($"{seed}: {lakes.Count} lakes, {mountain} above 60, highest {high}, lowest bank {lowest:F1}, ways out {fewest} of 48, area {area / (4 * Math.PI * Radius * Radius):P2}");
        Assert.IsTrue(lakes.Count is > 100 and < 400, $"{lakes.Count} lakes.");
        // Channels and ledges leave fewer level places in the mountains.
        Assert.IsGreaterThan(eroded ? 0 : 2, mountain);
        for (var a = 0; a < lakes.Count; a++)
        for (var b = 0; b < a; b++)
            Assert.IsGreaterThan(lakes[a].RadiusCells + lakes[b].RadiusCells, Distance(lakes[a], lakes[b]) * Radius);
    }

    // From where a body begins to stand, 1.4 cells deep, to two cells above the water. Walking ends at 45 degrees.
    private static bool LeadsOut(PlanetDensityField field, PlanetLake lake, double angle)
    {
        double last = double.NegativeInfinity;
        for (var distance = lake.RadiusCells * .3; distance < lake.RadiusCells; distance += 2)
        {
            var ground = Ground(field, lake, angle, distance) - lake.LevelCells;
            if (ground > -1.4 && ground - last > 2 * .8)
                return false;
            if (ground > 2)
                return true;
            last = ground;
        }
        return true;
    }

    [TestMethod]
    public void OnlyTheGroundAtLakesChanges()
    {
        var field = PlanetLandscapeTests.Field(42, PlanetLandscapeTests.Lakes);
        var without = PlanetLandscapeTests.Field(42, PlanetLandscapeTests.Rivers);
        var random = new Random(5);
        var found = new PlanetLake[4];
        var near = 0;
        for (var i = 0; i < 20_000; i++)
        {
            var place = PlanetLandscapeTests.At(PlanetLandscapeTests.Direction(random), Radius);
            // The raised bank ends within a quarter of the radius outside of the water circle.
            if (field.FindLakes(place, 40, found) > 0) near++;
            else Assert.AreEqual(without.SampleLandform(place), field.SampleLandform(place));
        }
        Assert.IsGreaterThan(50, near);
    }

    [TestMethod]
    public void TheNearestLakesComeFirst()
    {
        var field = PlanetLandscapeTests.Field(42, PlanetLandscapeTests.Lakes);
        var all = All(field);
        var random = new Random(8);
        var few = new PlanetLake[3];
        for (var i = 0; i < 200; i++)
        {
            var (x, y, z) = PlanetLandscapeTests.Direction(random);
            var place = PlanetLandscapeTests.At((x, y, z), Radius);
            var length = Math.Sqrt((double)place.X * place.X + (double)place.Y * place.Y + (double)place.Z * place.Z);
            var at = new PlanetLake(place.X / length, place.Y / length, place.Z / length, 0, 0);
            var expected = all.Select(lake => (lake, d: Distance(lake, at) * Radius - lake.RadiusCells)).Where(e => e.d <= 2_000)
                .OrderBy(e => e.d).Take(3).Select(e => e.lake).ToArray();
            CollectionAssert.AreEqual(expected, few[..field.FindLakes(place, 2_000, few)]);
        }
        Assert.AreEqual(0, field.FindLakes(PlanetLandscapeTests.At((0, 1, 0), Radius), 100, []));
        Assert.AreEqual(0, PlanetLandscapeTests.Field(42, PlanetLandscapeTests.Rivers).FindLakes(PlanetLandscapeTests.At((0, 1, 0), Radius), 9_000, few));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => field.FindLakes(PlanetLandscapeTests.At((0, 1, 0), Radius), double.NaN, few));
        // Drawing asks once for each frame.
        var start = PlanetLandscapeTests.At((.2, .7, .4), Radius);
        _ = field.FindLakes(start, 600, few);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.GetTimestamp();
        for (var i = 0; i < 1_000; i++) _ = field.FindLakes(start, 600, few);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"{Stopwatch.GetElapsedTime(clock).TotalMicroseconds / 1_000:F1} us for each query");
        Assert.AreEqual(0, allocated);
    }

    [TestMethod]
    [DataRow(42UL, "9f07cfa6e57fa09e93bfd22b67cf7847e0073782a2ffa2f247997c1d797d1e99")]
    [DataRow(ulong.MaxValue, "5b5865755be5c1491671f68da8765419e3be116bc26fb2b37ff900a11d5f49de")]
    public void LakeBricksMatchScalarSamplesAndStayFrozen(ulong seed, string expected)
    {
        var field = PlanetLandscapeTests.Field(seed, PlanetLandscapeTests.Lakes);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var lake in All(field).OrderBy(lake => lake.LevelCells).Where((_, i) => i % 40 == 0))
        foreach (var part in new[] { 0, .75 })
        {
            var place = Place(lake, .3, part * lake.RadiusCells, Radius + lake.LevelCells);
            var key = new LatticeBrick(place.X >> 5, place.Y >> 5, place.Z >> 5);
            // A field of its own asks for the lakes in another order.
            using var lease = PlanetLandscapeTests.Generate(new PlanetBrickStore(PlanetLandscapeTests.Field(seed, PlanetLandscapeTests.Lakes),
                PlanetBrickStore.BrickPayloadBytes, 1), key);
            for (var z = 0; z <= 32; z += 3)
            for (var y = 0; y <= 32; y += 2)
            for (var x = 0; x <= 32; x++)
                Assert.AreEqual(field.SampleDensity(key.Vertex(x, y, z)), lease.ReadDensity(x, y, z), $"{key} {x},{y},{z}");
            hash.AppendData(Convert.FromHexString(PlanetLandscapeTests.Hash(field, key)));
        }
        Assert.AreEqual(expected, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static List<PlanetLake> All(PlanetDensityField field)
    {
        var lakes = new HashSet<PlanetLake>();
        var found = new PlanetLake[64];
        // Even spread over the sphere, denser than the reach of a query.
        const int count = 2_000;
        for (var i = 0; i < count; i++)
        {
            var x = 1 - (2 * i + 1.0) / count;
            var (sin, cos) = Math.SinCos(i * 2.399963229728653);
            var side = Math.Sqrt(1 - x * x);
            var hits = field.FindLakes(PlanetLandscapeTests.At((x, side * cos, side * sin), Radius), 700, found);
            Assert.IsLessThan(64, hits);
            lakes.UnionWith(found[..hits]);
        }
        return [.. lakes.OrderBy(lake => lake.X)];
    }

    private static double Ground(PlanetDensityField field, PlanetLake lake, double angle, double distance)
    {
        var form = field.SampleLandform(Place(lake, angle, distance, Radius + lake.LevelCells));
        return form.Elevation / (double)PlanetDensityField.UnitsPerCell;
    }

    private static LatticeCoordinate Place(PlanetLake lake, double angle, double distance, double radius)
    {
        var (ax, ay, az) = Math.Abs(lake.X) < .6 ? (0d, lake.Z, -lake.Y) : (-lake.Z, 0d, lake.X);
        var length = Math.Sqrt(ax * ax + ay * ay + az * az);
        (ax, ay, az) = (ax / length, ay / length, az / length);
        var (bx, by, bz) = (lake.Y * az - lake.Z * ay, lake.Z * ax - lake.X * az, lake.X * ay - lake.Y * ax);
        var (sin, cos) = Math.SinCos(angle);
        // The radius of a lake is a chord at the sea level.
        var chord = distance / Radius;
        var along = chord * Math.Sqrt(1 - chord * chord / 4);
        var up = 1 - chord * chord / 2;
        return PlanetLandscapeTests.At((lake.X * up + (ax * cos + bx * sin) * along, lake.Y * up + (ay * cos + by * sin) * along,
            lake.Z * up + (az * cos + bz * sin) * along), radius);
    }

    private static double Distance(PlanetLake a, PlanetLake b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
}
