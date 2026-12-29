namespace Groundwork.Voxels.Tests;

// Complete bricks of the WYU cave recipes. The class name keeps these tests in the required V3 field check.
[TestClass]
public sealed class PlanetConnectedFieldBrickTests
{
    private const double Radius = 4148;
    private static readonly ulong[] Seeds = [42, 20261111, ulong.MaxValue];
    private static readonly Guid World = new("00112233-4455-6677-8899-aabbccddeeff");
    private static readonly Guid Planet = new("a15674a1-cc47-49fc-8c0a-abd0ae90e036");
    private static readonly PlanetLandformRecipe Flat =
        new(61, 0, 0, new(17, 0), new(11, 0), new(5, 0), 13, 7, 19);

    [TestMethod]
    public void ReferenceBricksMatchTheDigestsOfTheOriginalEvaluators()
    {
        // Surface on +Y, the +X cave entrance, a negative face and two cave levels. Odd and even brick
        // coordinates start at different halves of a 64-cell geology cell.
        LatticeBrick[] bricks = [new(-4, 129, -4), new(3, 129, 5), new(0, 129, 0), new(129, 1, 1), new(129, 0, -1),
            new(-130, 2, -3), new(127, 1, 1), new(126, -2, 0)];
        var digests = Seeds.SelectMany(seed => Enumerable.Range(2, 2).Select(version =>
            PlanetGeologyFieldTests.BrickDigest(Open(seed, version == 3, strataRelief: 1), bricks, reverse: false, parallel: false)))
            // Wide strata noise, sparse features and a thin middle band reach the remaining material branches.
            .Append(PlanetGeologyFieldTests.BrickDigest(Open(7, true, strataRelief: 3, deepBand: 9, portalChance: 30000,
                shaftChance: 30000), bricks, reverse: true, parallel: true)).ToArray();
        CollectionAssert.AreEqual(ExpectedDigests, digests, string.Join(",", digests));
    }

    // V2 and V3 for each seed, then the sparse recipe. Recorded with the evaluators before rows shared cave features.
    private static readonly string[] ExpectedDigests =
    [
        "A003EAA58214E6A36A0359D141D9E96C751C72E79086785C75EFC4BF878F3889",
        "5A3981E41B9FE69F1A18FB1B7047040C3F4FF375E0DDE8FF81F81D10CDCDE88C",
        "E274235375A92E7E6E926C2843CD2096F6F24791C839ED6C4BA3119116AB5791",
        "BCD1F9085F3DEFADB26822CD4AAB1523D13F853BBE41B2F21133C1DCF5677B94",
        "CBD23921B6512630B65BF5F80B9294A406E7062BB7B4A2C6B2DA2687A1EABB21",
        "803376D573ECDFB96AB9D42E718E7354F98CE0BCA274CDA945BE680EAC8533DF",
        "07175554313865A8ABB0939BC3CB97F91207B07820D9D2ECFCF2FF83AAB166A1",
    ];

    [TestMethod]
    public void ChamberIsSealedInGeneratedBricksUntilARampOpensIt()
    {
        // The hub of this geology cell lies 20 cells below the +X surface, at the WYU cave entrance.
        var cell = new LatticeCoordinate(4096, 0, 0);
        foreach (var seed in Seeds)
        {
            var (sealedAir, sealedOpen) = Flood(Open(seed, true, strataRelief: 1, portalChance: 0, shaftChance: 0), cell);
            Assert.IsGreaterThan(1000, sealedAir, $"Seed {seed} has no chamber.");
            Assert.IsFalse(sealedOpen, $"Seed {seed}: the sealed chamber reaches the surface or the cell boundary.");
            var (_, rampOpen) = Flood(Open(seed, true, strataRelief: 1, portalChance: 0, shaftChance: 65536), cell);
            Assert.IsTrue(rampOpen, $"Seed {seed}: the ramp does not reach the surface.");
        }
    }

    // Fills connected non-solid vertices from the chamber hub through the eight bricks of one geology cell.
    private static (int Air, bool ReachesOutside) Flood(PlanetGeologyField field, LatticeCoordinate cell)
    {
        const int edge = 64;
        var density = new long[(edge + 1) * (edge + 1) * (edge + 1)];
        var minimum = cell.Locate().Brick;
        var store = new PlanetBrickStore(field, 8L * PlanetBrickStore.BrickPayloadBytes, 1);
        for (var i = 0; i < 8; i++)
        {
            int bx = i & 1, by = i >> 1 & 1, bz = i >> 2;
            var key = new LatticeBrick(minimum.X + bx, minimum.Y + by, minimum.Z + bz);
            Assert.IsTrue(store.TryGenerate(key));
            using var lease = store.TryAcquire(key)!;
            for (var z = 0; z <= 32; z++)
            for (var y = 0; y <= 32; y++)
            for (var x = 0; x <= 32; x++)
                density[Index(bx * 32 + x, by * 32 + y, bz * 32 + z)] = lease.ReadDensity(x, y, z);
        }

        var visited = new bool[density.Length];
        var open = new Stack<(int X, int Y, int Z)>();
        var air = 0;
        var outside = false;
        Visit(32, 32, 32);
        while (open.TryPop(out var point))
        {
            var (x, y, z) = point;
            air++;
            outside |= x is 0 or edge || y is 0 or edge || z is 0 or edge ||
                field.SampleUncarvedDensity(new(cell.X + x, cell.Y + y, cell.Z + z)) >= 0;
            if (x is 0 or edge || y is 0 or edge || z is 0 or edge)
                continue;
            Visit(x - 1, y, z); Visit(x + 1, y, z);
            Visit(x, y - 1, z); Visit(x, y + 1, z);
            Visit(x, y, z - 1); Visit(x, y, z + 1);
        }
        return (air, outside);

        void Visit(int x, int y, int z)
        {
            var index = Index(x, y, z);
            if (visited[index] || density[index] < 0)
                return;
            visited[index] = true;
            open.Push((x, y, z));
        }

        static int Index(int x, int y, int z) => (z * (edge + 1) + y) * (edge + 1) + x;
    }

    private static PlanetGeologyField Open(ulong seed, bool connected, int strataRelief, int deepBand = 92,
        int portalChance = 65536, int shaftChance = 65536)
    {
        var geology = new PlanetGeologyRecipe(Flat, 4, deepBand, 19, strataRelief, 7, 0, 8, 104, portalChance, shaftChance,
            21, 22, 24, 26);
        if (!connected)
            return new(new(World, Planet, seed, 2, 1, 2, geology.ParameterSha256, Radius), geology);
        var recipe = new PlanetConnectedRecipe(geology, 2, 512, 384, 256, 128);
        return PlanetTerrainGenerator.CreateConnected(new(World, Planet, seed, 3, 1, 2, recipe.ParameterSha256, Radius), recipe);
    }
}
