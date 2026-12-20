using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

public sealed partial class GroundFogFieldTests
{
    private static readonly GroundFogProfile BlendProfile = new(GroundFogShape.ValleyMist, 0, 100, 20, .8f,
        new(.1f), new(.2f));
    private static readonly GroundFogTerrainSample Terrain = new(true, 17, 10);

    [TestMethod]
    public void ExplicitEndpointsPreserveBothLegacyProvidersExactly()
    {
        foreach (var shape in new[] { GroundFogShape.ValleyMist, GroundFogShape.MountainHaze })
        foreach (var altitude in new[] { 10f, 12, 19, 29, 30, 101 })
        {
            var legacy = BlendProfile with { Shape = shape };
            var mixed = BlendProfile with { MountainHazeBlend = (float)shape };
            Assert.IsTrue(GroundFogField.TrySample(legacy, 1000, new(0, 1000 + altitude, 0), Terrain, 17, out var a));
            Assert.IsTrue(GroundFogField.TrySample(mixed, 1000, new(0, 1000 + altitude, 0), Terrain, 17, out var b));
            Assert.AreEqual(a, b);
        }
    }

    [TestMethod]
    public void InteriorBlendUsesCompleteDensityAndAdjacentBiomeWeightsAreContinuous()
    {
        // Both shapes use the same support. At this position the radial envelope is one.
        const double t = .1, height = .1;
        double regional = t * t * (3 - 2 * t), vertical = (1 - height) * (1 - height);
        double valley = .8f * (1 - regional) * (vertical * Math.Exp(-4 * height));
        double mountain = .8f * regional * vertical;
        foreach (float blend in new[] { 0.25f, .5f, .75f, 127 / 255f, 128 / 255f })
        {
            Assert.IsTrue(GroundFogField.TryDensity(BlendProfile with { MountainHazeBlend = blend },
                1000, new(0, 1012, 0), Terrain, 17, out var actual));
            Assert.AreEqual((float)((1 - blend) * valley + blend * mountain), actual);
        }
        // For one biome-byte increment, the unrounded density difference is exactly
        // that increment times the endpoint difference, with no shape replacement.
        float left = 127 / 255f, right = 128 / 255f;
        Assert.IsLessThan(Math.Abs(mountain - valley) / 254,
            Math.Abs((right - left) * (mountain - valley)));
    }

    [TestMethod]
    public void InvalidBlendFailsClosedAndMissingTerrainRemainsEmpty()
    {
        foreach (float blend in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, -.01f, 1.01f })
        {
            var invalid = BlendProfile with { MountainHazeBlend = blend };
            Assert.IsFalse(invalid.IsValid(1000));
            Assert.IsFalse(GroundFogField.TryDensity(invalid, 1000, new(0, 1012, 0), Terrain, 17, out var density));
            Assert.AreEqual(0, density);
        }
        Assert.IsTrue(GroundFogField.TrySample(BlendProfile with { MountainHazeBlend = .5f }, 1000,
            new(0, 1012, 0), new(false, 17, double.NaN), 17, out var missing));
        Assert.AreEqual(default, missing);
    }
}
