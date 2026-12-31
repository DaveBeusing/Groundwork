using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Groundwork.Voxels.Tests;

/// <summary>Generator 6: the ground of generator 5 with ore and coal in it.</summary>
[TestClass]
public sealed class PlanetDepositTests
{
    internal const ushort Ore = 26, Coal = 28;
    private const double Radius = 8192;

    internal static readonly PlanetDepositShape OreShape = new()
    {
        Material = Ore, ScaleCells = 256, LowestGroundCells = 4, LowlandPermille = 150, HighlandCells = 60, HighlandPermille = 1000,
        FewestCells = 60, MostCells = 150, ThicknessCells = 5, LeastDepthCells = 2, GreatestDepthCells = 9,
    };

    internal static readonly PlanetDepositShape CoalShape = new()
    {
        Material = Coal, ScaleCells = 256, LowestGroundCells = 4, LowlandPermille = 900, HighlandCells = 60, HighlandPermille = 0,
        PolarPermille = 400, FewestCells = 40, MostCells = 100, ThicknessCells = 3, LeastDepthCells = 2, GreatestDepthCells = 8,
    };

    internal static PlanetDensityField Field(ulong seed, double radius = Radius, PlanetDepositShape? ore = null)
    {
        var recipe = new PlanetDepositRecipe(PlanetLandscapeTests.Recipe(PlanetLandscapeTests.Lakes), ore ?? OreShape, CoalShape, 0);
        return PlanetTerrainGenerator.CreateLandscape(new(new("00112233-4455-6677-8899-aabbccddeeff"), new("10213243-5465-7687-98a9-bacbdcedfe0f"),
            seed, PlanetDensityField.DepositGeneratorVersion, 1, 1, recipe.ParameterSha256, radius), recipe);
    }

    [TestMethod]
    public void OnlyTheRockOfDepositsDiffersFromGenerator5()
    {
        foreach (var seed in PlanetLandscapeTests.Seeds)
        {
            var (with, plain) = (Field(seed), PlanetLandscapeTests.Field(seed, PlanetLandscapeTests.Lakes));
            var changed = 0;
            foreach (var deposit in Sample(with, 12))
            {
                var key = Middle(deposit).Locate().Brick;
                using var a = PlanetLandscapeTests.Generate(new(with, PlanetBrickStore.BrickPayloadBytes, 1), key);
                using var b = PlanetLandscapeTests.Generate(new(plain, PlanetBrickStore.BrickPayloadBytes, 1), key);
                for (var z = 0; z <= 32; z++)
                for (var y = 0; y <= 32; y++)
                for (var x = 0; x <= 32; x++)
                {
                    var density = a.ReadDensity(x, y, z);
                    if (density != b.ReadDensity(x, y, z))
                        Assert.Fail($"The ground differs at {key.Vertex(x, y, z)}.");
                    if (x == 32 || y == 32 || z == 32 || a.ReadMaterial(x, y, z) == b.ReadMaterial(x, y, z))
                        continue;
                    changed++;
                    if (density >= 0 || a.ReadMaterial(x, y, z) is not (Ore or Coal))
                        Assert.Fail($"Material {a.ReadMaterial(x, y, z)} in place of {b.ReadMaterial(x, y, z)} at {key.Vertex(x, y, z)}.");
                }
            }
            Assert.IsGreaterThan(200, changed);
        }
    }

    [TestMethod]
    [DataRow(42UL)]
    [DataRow(20261111UL)]
    [DataRow(ulong.MaxValue)]
    public void DepositsFollowTheLandAndHoldWhatTheyPromise(ulong seed)
    {
        var field = Field(seed);
        var random = new Random(5);
        // [material][low or high ground][temperate or polar]
        var found = new int[2, 2, 2];
        var places = new int[2, 2];
        Span<PlanetDeposit> near = stackalloc PlanetDeposit[32];
        Span<PlanetLake> lakes = stackalloc PlanetLake[1];
        for (var place = 0; place < 6000; place++)
        {
            var vertex = PlanetLandscapeTests.At(PlanetLandscapeTests.Direction(random), Radius);
            var height = field.SampleLandscape(vertex).Height;
            if (height < 10)
                continue;
            var pole = Math.Abs(vertex.X) > Radius * .8 ? 1 : 0;
            var high = height > 50 ? 1 : 0;
            places[high, pole]++;
            foreach (var deposit in near[..field.FindDeposits(vertex, 150, near)])
            {
                found[deposit.Material == Ore ? 0 : 1, high, pole]++;
                Assert.IsGreaterThanOrEqualTo(4d, deposit.GroundCells);
                Assert.AreEqual(0, field.FindLakes(Above(deposit), 0, lakes), "A deposit lies below a lake.");
            }
        }
        double Rate(int kind, int high, int pole) => found[kind, high, pole] / (double)Math.Max(1, places[high, pole]);
        Console.WriteLine($"{seed}: within 150 cells, low/high/low polar: ore {Rate(0, 0, 0):F2}/{Rate(0, 1, 0):F2}/{Rate(0, 0, 1):F2}, coal {Rate(1, 0, 0):F2}/{Rate(1, 1, 0):F2}/{Rate(1, 0, 1):F2}");
        Assert.IsGreaterThan(2 * Rate(0, 0, 0), Rate(0, 1, 0), "Mountains are not richer in ore.");
        Assert.IsGreaterThan(2 * Rate(1, 1, 0), Rate(1, 0, 0), "Plains are not richer in coal.");
        Assert.IsGreaterThan(1.3 * Rate(1, 0, 1), Rate(1, 0, 0), "Coal does not thin out towards the poles.");

        var (deposits, cells, shallow, deep, surface) = (Sample(field, 60), new List<double>(), 99d, 0d, 0);
        foreach (var deposit in deposits)
        {
            var middle = Middle(deposit);
            var count = 0;
            var open = false;
            for (var z = -14; z <= 14; z++)
            for (var y = -14; y <= 14; y++)
            for (var x = -14; x <= 14; x++)
            {
                var cell = new LatticeCoordinate(middle.X + x, middle.Y + y, middle.Z + z);
                if (field.SampleMaterial(cell) != deposit.Material)
                    continue;
                count++;
                var depth = -field.SampleDensity(cell) / 256d;
                (shallow, deep, open) = (Math.Min(shallow, depth), Math.Max(deep, depth), open || depth < 1);
            }
            surface += open ? 1 : 0;
            cells.Add(count / (double)deposit.Cells);
        }
        Console.WriteLine($"cells against promise {cells.Min():P0} to {cells.Max():P0}, mean {cells.Average():P0}, depth {shallow:F1} to {deep:F1}, {surface} of {deposits.Count} at the surface");
        Assert.IsInRange(.93, 1.07, cells.Average());
        Assert.IsGreaterThan(.4, cells.Min(), "A deposit is nearly empty.");
        Assert.IsLessThan(13, deep);
        Assert.IsGreaterThan(0, surface);
    }

    [TestMethod]
    public void DistantTerrainShowsNoDeposits()
    {
        // Large deposits at the surface almost everywhere, so that the coarse grid would meet many.
        var field = Field(42, ore: OreShape with
            { ScaleCells = 128, LowlandPermille = 1000, FewestCells = 2000, MostCells = 2000, ThicknessCells = 16, LeastDepthCells = 0, GreatestDepthCells = 0 });
        var plain = PlanetLandscapeTests.Field(42, PlanetLandscapeTests.Lakes);
        var place = Sample(field, 1)[0];
        var height = Radius + place.GroundCells;
        var center = new PlanetVector(place.X * height, place.Y * height, place.Z * height);
        var sheet = PlanetDistantTerrain.Build(field, VolumeStreamingSelection.Select(field.Descriptor, center, new(1, 0, 0)), 400).Mesh;
        var expected = PlanetDistantTerrain.Build(plain, VolumeStreamingSelection.Select(plain.Descriptor, center, new(1, 0, 0)), 400).Mesh;
        CollectionAssert.AreEqual(expected.Triangles.ToArray(), sheet.Triangles.ToArray());
    }

    [TestMethod]
    public void OrderHistoryAndThreadsDoNotMatter()
    {
        var keys = Sample(Field(42), 24).Select(deposit => Middle(deposit).Locate().Brick).Distinct().ToArray();
        var first = Field(42);
        var expected = keys.Select(key => PlanetLandscapeTests.Hash(first, key)).ToArray();
        var second = Field(42);
        var actual = new string[keys.Length];
        Parallel.For(0, keys.Length, index => actual[keys.Length - 1 - index] = PlanetLandscapeTests.Hash(second, keys[^(index + 1)]));
        CollectionAssert.AreEqual(expected, actual);
    }

    /// <summary>A save names mined cells. It loads only while each of them still holds a deposit, so a change here needs a new generator version.</summary>
    [TestMethod]
    [DataRow(42UL, Ore, "f79a48f52792cf56e240325d3730264f874cb40c5d78c30727fac558bfd13b77")]
    [DataRow(42UL, Coal, "ce69cd0a906f3e87915a864f17d599a09503790cf08ac6b0dcd8470e10e5ac8b")]
    [DataRow(ulong.MaxValue, Ore, "3986c01f7e6b93490d7c694c3a1294991db1f5d468397836c885eba099c21476")]
    [DataRow(ulong.MaxValue, Coal, "78ad77e7331efd5dce8fa270f40ce6ca005be53706cbce6245bd3e834a347cd8")]
    public void DepositsKeepTheirPlaces(ulong seed, int material, string expected)
    {
        var field = Field(seed);
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var deposit in Sample(field, 40).Where(deposit => deposit.Material == material).Take(8))
        {
            var key = Middle(deposit).Locate().Brick;
            hash.AppendData(System.Text.Encoding.ASCII.GetBytes($"{key.X},{key.Y},{key.Z}:{PlanetLandscapeTests.Hash(field, key)}\n"));
        }
        var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        Assert.AreEqual(expected, actual, $"The deposits have moved: {actual}");
    }

    [TestMethod]
    public void NearDepositsComeFirstAndMatchAWideSearch()
    {
        var field = Field(42);
        var all = new PlanetDeposit[64];
        var few = new PlanetDeposit[3];
        foreach (var origin in Sample(field, 20))
        {
            var vertex = Above(origin);
            var count = field.FindDeposits(vertex, 600, all);
            Assert.AreEqual(origin, all[0]);
            Assert.AreEqual(Math.Min(3, count), field.FindDeposits(vertex, 600, few));
            CollectionAssert.AreEqual(all[..Math.Min(3, count)], few[..Math.Min(3, count)]);
        }
        Assert.AreEqual(0, PlanetLandscapeTests.Field(42).FindDeposits(new(0, 8192, 0), 600, all));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => field.FindDeposits(new(0, 8192, 0), double.NaN, all));
    }

    [TestMethod]
    public void RecipesKeepTheirIdentityAndRejectWrongValues()
    {
        var landscape = PlanetLandscapeTests.Recipe(PlanetLandscapeTests.Lakes);
        Assert.AreEqual("4825da26609929a819d54725905bbcd7f76be52ca91dced1a1eb9748cbc3515a",
            new PlanetDepositRecipe(landscape, OreShape, CoalShape, 0).ParameterSha256);
        var digests = new[]
        {
            new PlanetDepositRecipe(landscape, OreShape, CoalShape, 0), new(landscape, OreShape, CoalShape, 1),
            new(landscape, OreShape with { MostCells = 151 }, CoalShape, 0), new(landscape, OreShape, CoalShape with { PolarPermille = 401 }, 0),
            new(PlanetLandscapeTests.Recipe(PlanetLandscapeTests.Rivers), OreShape, CoalShape, 0),
        }.Select(static recipe => recipe.ParameterSha256).ToArray();
        CollectionAssert.AllItemsAreUnique(digests);
        Assert.ThrowsExactly<ArgumentException>(() => new PlanetDepositRecipe(landscape, OreShape with { Material = 7 }, CoalShape, 0));
        Assert.ThrowsExactly<ArgumentException>(() => new PlanetDepositRecipe(landscape, OreShape with { Material = Coal }, CoalShape, 0));
        foreach (var wrong in new[]
        {
            OreShape with { ScaleCells = 127 }, OreShape with { LowestGroundCells = 3 }, OreShape with { HighlandCells = 4 },
            OreShape with { LowlandPermille = 1001 }, OreShape with { MostCells = 59 }, OreShape with { MostCells = 4000 },
            OreShape with { GreatestDepthCells = 1 }, OreShape with { ThicknessCells = 1 },
        })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlanetDepositRecipe(landscape, wrong, CoalShape, 0));
        var v5 = PlanetLandscapeTests.Field(42).Descriptor;
        Assert.ThrowsExactly<ArgumentException>(() => PlanetTerrainGenerator.CreateLandscape(v5, new PlanetDepositRecipe(landscape, OreShape, CoalShape, 0)));
    }

    /// <summary>Deposits at random places of the land.</summary>
    internal static List<PlanetDeposit> Sample(PlanetDensityField field, int count)
    {
        var random = new Random(3);
        var result = new List<PlanetDeposit>();
        var near = new PlanetDeposit[1];
        while (result.Count < count)
            if (field.FindDeposits(PlanetLandscapeTests.At(PlanetLandscapeTests.Direction(random), field.Descriptor.RadiusMeters), 300, near) != 0 &&
                !result.Contains(near[0]))
                result.Add(near[0]);
        return result;
    }

    private static LatticeCoordinate Above(PlanetDeposit deposit) => PlanetLandscapeTests.At((deposit.X, deposit.Y, deposit.Z), Radius);

    /// <summary>The middle of a deposit below the exact ground.</summary>
    internal static LatticeCoordinate Middle(PlanetDeposit deposit) =>
        PlanetLandscapeTests.At((deposit.X, deposit.Y, deposit.Z), Radius + deposit.GroundCells - deposit.DepthCells);
}
