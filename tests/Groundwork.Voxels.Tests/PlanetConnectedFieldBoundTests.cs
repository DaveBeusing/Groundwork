namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetConnectedFieldBoundTests
{
    private static readonly PlanetGeologyRecipe Geology = new(
        new PlanetLandformRecipe(61, 0, 0, new(17, 0), new(11, 0), new(5, 0), 13, 7, 19),
        4, 92, 19, 1, 7, 0, 8, 104, 65536, 65536, 21, 22, 24, 26);

    [TestMethod]
    [DataRow(1, 512, 384, 256, 128)]
    [DataRow(2, 512, 384, 256, 128)]
    [DataRow(3, 65536, 65536, 65536, 65536)]
    [DataRow(59, 5632, 4096, 2560, 1024)]
    [DataRow(4096, 65536, 1, 65536, 7)]
    public void ReliefBoundsContainEverySampleOfTheirBox(int scale, int ridge, int main, int tributary, int cut)
    {
        var recipe = new PlanetConnectedRecipe(Geology, scale, ridge, main, tributary, cut);
        var random = new Random(115);
        var period = 256L * scale;
        foreach (var seed in new[] { 42UL, 20261111UL, ulong.MaxValue })
        {
            var relief = new PlanetConnectedRelief(seed, recipe);
            for (var i = 0; i < 1500; i++)
            {
                // Cover the whole period, and extreme signed coordinates in every fourth box.
                var far = (i & 3) == 0 ? (random.Next(2) == 0 ? -1 : 1) * (PlanetDensityField.MaximumCoordinate - 2 * period) : 0;
                AssertContained(relief, far + random.NextInt64(-period, period), far + random.NextInt64(-period, period),
                    random.Next(0, 34), random.Next(0, 34));
            }
            // The z profile restarts at the end of its period. Scan every offset around that line.
            var phase = PlanetDensityField.Mix(seed ^ 0x4c414e44464d0003UL);
            var restart = -(long)((phase >> 8) & 255) * scale;
            for (var offset = -34; offset <= 34; offset++)
            for (var x = 0L; x < period; x += Math.Max(1, period / 64))
                AssertContained(relief, x, restart + offset, 32, 32);
        }
    }

    [TestMethod]
    public void ReliefBoundsAreExactAwayFromEveryFeature()
    {
        var relief = new PlanetConnectedRelief(42, new(Geology, 2, 512, 384, 256, 128));
        // Off-feature control of the frozen seed 42 transect.
        var minimum = new LatticeCoordinate(236, 4148, -386);
        Assert.AreEqual((0L, 0L), relief.Bound(minimum, minimum with { X = minimum.X + 8, Z = minimum.Z + 8 }));
    }

    [TestMethod]
    public void OpenTerrainSamplesNoMoreBlocksThanTheReliefFreeGenerator()
    {
        // A looser V3 bound changes no value, but it makes streaming sample blocks V2 proves.
        const double radius = 4148;
        Guid world = new("00112233-4455-6677-8899-aabbccddeeff"), planet = new("a15674a1-cc47-49fc-8c0a-abd0ae90e036");
        var recipe = new PlanetConnectedRecipe(Geology, 2, 512, 384, 256, 128);
        var v2 = new PlanetGeologyField(new(world, planet, 42, 2, 1, 2, Geology.ParameterSha256, radius), Geology);
        var v3 = PlanetTerrainGenerator.CreateConnected(new(world, planet, 42, 3, 1, 2, recipe.ParameterSha256, radius), recipe);
        var compared = 0;
        for (var z = -8; z < 8; z++)
        for (var x = -8; x < 8; x++)
        {
            var key = new LatticeBrick(x, 129, z);
            if (HasRelief(v3, key))
                continue;
            Assert.AreEqual(ProvenBlocks(v2, key), ProvenBlocks(v3, key), $"{key}");
            compared++;
        }
        Assert.IsGreaterThan(20, compared);

        static int ProvenBlocks(PlanetGeologyField field, LatticeBrick key)
        {
            var store = new PlanetBrickStore(field, PlanetBrickStore.BrickPayloadBytes, 1);
            Assert.IsTrue(store.TryGenerateProfiled(key, out var timing));
            return timing.ProvenSubBlocks;
        }
    }

    private static void AssertContained(PlanetConnectedRelief relief, long x, long z, int width, int depth)
    {
        var minimum = new LatticeCoordinate(x, 0, z);
        var (low, high) = relief.Bound(minimum, minimum with { X = x + width, Z = z + depth });
        for (var dz = 0; dz <= depth; dz++)
        for (var dx = 0; dx <= width; dx++)
        {
            var elevation = relief.Sample(new(x + dx, 0, z + dz)).Elevation;
            if (elevation < low || elevation > high)
                Assert.Fail($"({x + dx}, {z + dz}): {elevation} outside [{low}, {high}].");
        }
    }

    private static bool HasRelief(PlanetGeologyField field, LatticeBrick key)
    {
        // Eight cells of margin keep the bounds of boundary blocks away from the feature as well.
        for (var z = -8; z <= 40; z += 2)
        for (var x = -8; x <= 40; x += 2)
            if (field.SampleConnectedRelief(key.Vertex(0, 0, 0) with { X = key.X * 32 + x, Z = key.Z * 32 + z }) != default)
                return true;
        return false;
    }
}
