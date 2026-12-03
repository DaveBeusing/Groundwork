namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetDensityIntervalTests
{
    private static readonly PlanetLandformRecipe Relief =
        new(61, -512, 1280, new(17, 1536), new(11, 1024), new(5, 192), 13, 7, 19);

    [TestMethod]
    public void IntervalsContainEverySampleAcrossSignedNoisePlanesAndSeeds()
    {
        foreach (var seed in new[] { 0UL, 42UL, ulong.MaxValue })
        {
            var field = Field(Relief, seed);
            foreach (var plane in new[] { -122L, -61, -34, -22, -17, -11, -5, 0, 5, 11, 17, 22, 34, 61, 122 })
            {
                var minimum = new LatticeCoordinate(plane - 2, plane - 1, -plane - 2);
                var maximum = new LatticeCoordinate(plane + 2, plane + 3, -plane + 2);
                AssertContainsAll(field, minimum, maximum);
            }
            // A whole closed brick includes the shared upper faces and all stride-2 inputs.
            AssertContainsAll(field, new(-32, -32, 96), new(0, 0, 128));
        }
    }

    [TestMethod]
    public void FlatIntervalsGiveExactQuantizedRadialExtremaIncludingZeroCrossings()
    {
        var flat = new PlanetLandformRecipe(61, 0, 0, new(17, 0), new(11, 0), new(5, 0), 13, 7, 7);
        foreach (var radius in new[] { 1 + 1.0 / 512, 1 + 3.0 / 512, 125.0, 128.25 })
        {
            var field = Field(flat, radius: radius);
            var interval = field.GetDensityInterval(new(-3, -4, -2), new(5, 1, 0));
            Assert.AreEqual(field.SampleDensity(new LatticeCoordinate()), interval.Minimum);
            Assert.AreEqual(field.SampleDensity(new LatticeCoordinate(5, -4, -2)), interval.Maximum);
            AssertContainsAll(field, new(-3, -4, -2), new(5, 1, 0));
        }
        var sphere = Field(flat, radius: 125);
        var zero = sphere.GetDensityInterval(new(-75, 100, 0), new(-75, 100, 0));
        Assert.AreEqual(new PlanetDensityInterval(0, 0), zero);
        Assert.IsTrue(zero.IsSurfaceFree);
        Assert.IsFalse(sphere.GetDensityInterval(new(124, 0, 0), new(125, 0, 0)).IsSurfaceFree);
    }

    [TestMethod]
    public void ExtremeCoordinatesAndRecipeAmplitudesRemainConservative()
    {
        var maximum = PlanetDensityField.MaximumCoordinate;
        var large = new PlanetLandformRecipe(int.MaxValue, int.MinValue, int.MaxValue,
            new(1, int.MaxValue), new(3, int.MaxValue), new(7, int.MaxValue), 1, 1, 2);
        foreach (var recipe in new[] { Relief, large })
        {
            var field = Field(recipe, ulong.MaxValue);
            foreach (var sign in new[] { -1L, 1L })
            {
                var center = sign * (maximum - 2);
                AssertContainsAll(field, new(center - 2, -2, center - 2), new(center + 2, 2, center + 2));
            }
            var domain = field.GetDensityInterval(new(-maximum, -maximum, -maximum), new(maximum, maximum, maximum));
            foreach (var vertex in new[] { new LatticeCoordinate(), new(maximum, maximum, maximum), new(-maximum, -maximum, -maximum) })
                AssertContains(field, domain, vertex);
        }
    }

    [TestMethod]
    public void SignProofIsConservativeAndInvalidBoundsAreRejected()
    {
        Assert.IsTrue(new PlanetDensityInterval(long.MinValue, -1).IsSurfaceFree);
        Assert.IsTrue(new PlanetDensityInterval(0, long.MaxValue).IsSurfaceFree);
        Assert.IsFalse(new PlanetDensityInterval(-1, 0).IsSurfaceFree);
        Assert.IsFalse(new PlanetDensityInterval(-1, 1).IsSurfaceFree);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlanetDensityInterval(1, 0));

        var field = Field(Relief);
        Assert.IsTrue(field.GetDensityInterval(new(-1, -1, -1), new(1, 1, 1)).IsSurfaceFree);
        Assert.IsTrue(field.GetDensityInterval(new(1024, 1024, 1024), new(1056, 1056, 1056)).IsSurfaceFree);
        foreach (var upper in new[] { new LatticeCoordinate(-1, 0, 0), new(0, -1, 0), new(0, 0, -1) })
            Assert.ThrowsExactly<ArgumentException>(() => field.GetDensityInterval(default, upper));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => field.GetDensityInterval(new(long.MinValue, 0, 0), default));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => field.GetDensityInterval(default, new(0, PlanetDensityField.MaximumCoordinate + 1, 0)));
    }

    private static void AssertContainsAll(PlanetDensityField field, LatticeCoordinate minimum, LatticeCoordinate maximum)
    {
        var interval = field.GetDensityInterval(minimum, maximum);
        for (var z = minimum.Z; z <= maximum.Z; z++)
        for (var y = minimum.Y; y <= maximum.Y; y++)
        for (var x = minimum.X; x <= maximum.X; x++)
            AssertContains(field, interval, new(x, y, z));
    }

    private static void AssertContains(PlanetDensityField field, PlanetDensityInterval interval, LatticeCoordinate vertex)
    {
        var density = field.SampleDensity(vertex);
        Assert.IsTrue(interval.Minimum <= density && density <= interval.Maximum,
            $"{vertex}: {density} outside [{interval.Minimum}, {interval.Maximum}]");
    }

    private static PlanetDensityField Field(PlanetLandformRecipe recipe, ulong seed = 42, double radius = 128) =>
        new(new PlanetDescriptor(new("00112233-4455-6677-8899-aabbccddeeff"),
            new("10213243-5465-7687-98a9-bacbdcedfe0f"), seed, PlanetDensityField.GeneratorVersion,
            PlanetDensityField.TerrainSchemaVersion, 1, recipe.ParameterSha256, radius), recipe);
}
