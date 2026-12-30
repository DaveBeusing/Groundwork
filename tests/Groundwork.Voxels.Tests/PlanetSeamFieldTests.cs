namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetSeamFieldTests
{
    private const ushort Seam = 27;
    private static readonly PlanetLandformRecipe Landform = new(61, 0, 0, new(17, 0), new(11, 0), new(5, 0), 13, 7, 19);
    private static readonly PlanetGeologyRecipe Geology = new(Landform, 4, 92, 19, 1, 7, 0, 8, 104, 65536, 65536, 21, 22, 24, 26);
    private static readonly PlanetConnectedRecipe Connected = new(Geology, 2, 512, 384, 256, 128);
    private static readonly PlanetSeamRecipe Recipe = new(Connected, 9, 9000, 10, Seam);

    [TestMethod]
    [DataRow(42UL)]
    [DataRow(ulong.MaxValue)]
    public void SeamKeepsV3ShapeAndReplacesOnlySolidMiddleRockBelowItsDepth(ulong seed)
    {
        var field = Open(Recipe, seed);
        var previous = PlanetTerrainGenerator.CreateConnected(
            Describe(PlanetGeologyField.ConnectedGeneratorVersion, Connected.ParameterSha256, seed), Connected);
        var seams = 0;
        var fromOre = 0;
        var fromRock = 0;
        for (var x = 24; x <= 134; x += 2)
        for (var y = -30; y <= 30; y += 3)
        for (var z = -30; z <= 30; z += 3)
        {
            var cell = new LatticeCoordinate(x, y, z);
            Assert.AreEqual(previous.SampleDensity(cell), field.SampleDensity(cell));
            var before = previous.SampleMaterial(cell);
            var after = field.SampleMaterial(cell);
            if (after != Seam)
            {
                Assert.AreEqual(before, after);
                continue;
            }
            seams++;
            Assert.IsLessThan(0L, field.SampleDensity(cell));
            Assert.IsLessThanOrEqualTo(-10L * PlanetDensityField.UnitsPerCell, field.SampleUncarvedDensity(cell));
            if (before == Geology.Ore)
                fromOre++;
            else if (before == Geology.MiddleRock)
                fromRock++;
            else
                Assert.Fail($"Seam replaced material {before}.");
        }
        Assert.IsGreaterThan(0, seams);
        Assert.IsGreaterThan(0, fromOre);
        Assert.IsGreaterThan(0, fromRock);
    }

    [TestMethod]
    public void OneEditCountsBothDepositsOnceAndRestoresOnlyWithItsGenerator()
    {
        var previous = PlanetTerrainGenerator.CreateConnected(
            Describe(PlanetGeologyField.ConnectedGeneratorVersion, Connected.ParameterSha256, 42), Connected);
        var field = Open(new PlanetSeamRecipe(Connected, 5, 0, 10, Seam), 42);
        var (minimum, maximum) = MixedBrush(field, previous);
        var ore = 0;
        var seams = 0;
        // A brush over n vertices clears the n - 1 cells between them.
        for (var x = minimum.X; x < maximum.X; x++)
        for (var y = minimum.Y; y < maximum.Y; y++)
        for (var z = minimum.Z; z < maximum.Z; z++)
        {
            var material = field.SampleMaterial(new(x, y, z));
            ore += material == Geology.Ore ? 1 : 0;
            seams += material == Seam ? 1 : 0;
        }

        var removed = Apply(new VolumeEditOverlay(field), 1, VolumeBrushOperation.Remove, out var first);
        Assert.IsFalse(first.IsEmpty);
        Assert.AreEqual((Geology.Ore, ore, Seam, seams),
            (first.Material, first.Deposits, first.SeamMaterial, first.SeamDeposits));
        var refilled = Apply(removed, 2, VolumeBrushOperation.Add, out var added);
        Assert.IsTrue(added.IsEmpty);
        Apply(refilled, 3, VolumeBrushOperation.Remove, out var second);
        Assert.IsTrue(second.IsEmpty);

        var bytes = new byte[8 + 32 * removed.Count];
        Assert.IsTrue(removed.TryWrite(bytes, out _));
        var restored = VolumeEditOverlay.Restore(field, 4096, bytes, static _ => true);
        CollectionAssert.AreEqual(removed.Digest, restored.Digest);
        // V3 has plain rock in one of the mined seam cells, so its depletion mark is invalid there.
        Assert.ThrowsExactly<InvalidDataException>(() =>
            VolumeEditOverlay.Restore(previous, 4096, bytes, static _ => true));

        VolumeEditOverlay Apply(VolumeEditOverlay overlay, ulong tick, VolumeBrushOperation operation,
            out VolumeOreDepletion depletion)
        {
            var result = overlay.Apply(new(tick, 1, tick, minimum, maximum, operation,
                operation == VolumeBrushOperation.Add ? Geology.ShallowRock : (ushort)0), 4096, static () => { }, out depletion);
            Assert.IsNotNull(result);
            return result;
        }
    }

    [TestMethod]
    public void RecipeIdentityCoversEveryParameterAndRejectsInvalidValues()
    {
        PlanetSeamRecipe[] recipes =
        [
            Recipe,
            new(new PlanetConnectedRecipe(Geology, 3, 512, 384, 256, 128), 9, 9000, 10, Seam),
            new(Connected, 8, 9000, 10, Seam),
            new(Connected, 9, 9001, 10, Seam),
            new(Connected, 9, 9000, 11, Seam),
            new(Connected, 9, 9000, 10, 28),
        ];
        Assert.AreEqual(recipes.Length, recipes.Select(item => item.ParameterSha256).Distinct().Count());
        Assert.AreEqual("8013c53d4a5ff82cc47746d4e4c8d804a012cf1c3640e967baf572d2cf3c9f8c", Recipe.ParameterSha256);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlanetSeamRecipe(Connected, 0, 9000, 10, Seam));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlanetSeamRecipe(Connected, 9, 32769, 10, Seam));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlanetSeamRecipe(Connected, 9, 9000, -1, Seam));
        foreach (var used in (ushort[])[0, 21, 22, 24, 26])
            Assert.ThrowsExactly<ArgumentException>(() => new PlanetSeamRecipe(Connected, 9, 9000, 10, used));
        Assert.ThrowsExactly<ArgumentException>(() => PlanetTerrainGenerator.CreateSeamed(
            Describe(PlanetGeologyField.SeamGeneratorVersion, Connected.ParameterSha256, 42), Recipe));
        Assert.ThrowsExactly<ArgumentException>(() => PlanetTerrainGenerator.CreateSeamed(
            Describe(PlanetGeologyField.ConnectedGeneratorVersion, Recipe.ParameterSha256, 42), Recipe));
    }

    private static (LatticeCoordinate Minimum, LatticeCoordinate Maximum) MixedBrush(PlanetGeologyField field,
        PlanetGeologyField previous)
    {
        for (var x = 80; x < 112; x++)
        for (var y = -20; y < 20; y++)
        {
            var minimum = new LatticeCoordinate(x, y, 3);
            var cells = Enumerable.Range(0, 27).Select(i =>
                new LatticeCoordinate(x + i % 3, y + i / 3 % 3, 3 + i / 9)).ToArray();
            var cleared = Enumerable.Range(0, 8).Select(i =>
                new LatticeCoordinate(x + (i & 1), y + ((i >> 1) & 1), 3 + (i >> 2))).ToArray();
            if (cells.All(cell => field.SampleDensity(cell) < 0) &&
                cleared.Any(cell => field.SampleMaterial(cell) == Geology.Ore) &&
                cleared.Any(cell => field.SampleMaterial(cell) == Seam && previous.SampleMaterial(cell) == Geology.MiddleRock))
                return (minimum, cells[^1]);
        }
        throw new InvalidOperationException("No brush covers both deposits.");
    }

    private static PlanetGeologyField Open(PlanetSeamRecipe recipe, ulong seed) => PlanetTerrainGenerator.CreateSeamed(
        Describe(PlanetGeologyField.SeamGeneratorVersion, recipe.ParameterSha256, seed), recipe);

    private static PlanetDescriptor Describe(uint version, string recipe, ulong seed) =>
        new(new Guid("00112233-4455-6677-8899-aabbccddeeff"), new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), seed,
            version, PlanetDensityField.TerrainSchemaVersion, 2, recipe, 128);
}
