using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class CloudFormationBlendTests
{
    private const float Radius = 1000;
    private static readonly CloudProfile Profile = new(CloudShape.Cumulus, 42, 0, 100, 200, 80,
        new(0, 8, 0), .8f, new(.01f), new(.1f));
    private static readonly Vector3 Point = new(32, 1200, 17);

    [TestMethod]
    public void NullAndUnitFormationWeightsPreserveLegacyProfiles()
    {
        Vector4[] weights = [Vector4.UnitX, Vector4.UnitY, Vector4.UnitZ, Vector4.UnitW];
        foreach (var shape in Enum.GetValues<CloudShape>())
        foreach (var time in new[] { 0d, 3d, 512d })
        {
            var profile = Profile with { Shape = shape, SimulationTimeSeconds = time };
            Assert.IsTrue(CloudField.TryDensity(profile, Radius, Point, out var legacy));
            Assert.IsTrue(CloudField.TryDensity(profile with { FormationWeights = null }, Radius, Point, out var unmodified));
            Assert.AreEqual(legacy, unmodified);
            Assert.IsTrue(CloudField.TryDensity(profile with { FormationWeights = weights[(int)shape] }, Radius, Point, out var blended));
            Assert.AreEqual(legacy, blended, shape == CloudShape.Cirrus ? 1e-6f : 0f);
        }

    }

    [TestMethod]
    public void MixedChartRemainsContinuousAcrossItsEffectiveWindPeriod()
    {
        var profile = Profile with { FormationWeights = new(.25f) };
        // Cirrus weight .25 -> Y chart scale1.25, effective feature64m, period512s.
        Assert.IsTrue(CloudField.TryDensity(profile, Radius, Point, out var initial));
        Assert.IsTrue(CloudField.TryDensity(profile with { SimulationTimeSeconds = 512 }, Radius, Point, out var repeated));
        Assert.AreEqual(initial, repeated);
        Assert.IsTrue(CloudField.TryDensity(profile with { SimulationTimeSeconds = 512 - .0001 }, Radius, Point, out var before));
        Assert.IsTrue(CloudField.TryDensity(profile with { SimulationTimeSeconds = .0001 }, Radius, Point, out var after));
        Assert.AreEqual(before, after, .0001f);
        float previous = 0;
        for (int step = 0; step <= 1000; step++)
        {
            var t = step / 1000f;
            Assert.IsTrue(CloudField.TryDensity(profile with { FormationWeights = new(1 - t, 0, t, 0) }, Radius, Point, out var density));
            Assert.IsTrue(density is >= 0 and <= 1);
            if (step > 0) Assert.IsLessThan(.1f, MathF.Abs(density - previous));
            previous = density;
        }
    }

    [TestMethod]
    public void InvalidWeightsFailEvenWhenCoverageIsZeroAndValidWeightsNormalize()
    {
        Vector4[] invalid = [Vector4.Zero, Vector4.One, new(-.1f, .4f, .4f, .3f),
            new(float.NaN, 0, 0, 1), new(0, float.PositiveInfinity, 0, 0), new(0, 0, float.NaN, 0),
            new(0, 0, 0, float.NegativeInfinity), new(1.01f, 0, 0, 0), new(.24f)];
        foreach (var weights in invalid)
        {
            Assert.IsFalse(CloudField.TryDensity(Profile with { FormationWeights = weights, Coverage = 0 }, Radius, Point, out var density));
            Assert.AreEqual(0f, density);
        }
        var raw = Profile with { FormationWeights = new(.25f, .25f, .25f, .25005f) };
        var w = raw.FormationWeights!.Value;
        Assert.IsTrue(CloudField.TryDensity(raw, Radius, Point, out var normalized));
        Assert.IsTrue(CloudField.TryDensity(raw with { FormationWeights = w / (w.X + w.Y + w.Z + w.W) }, Radius, Point, out var explicitNormalized));
        Assert.AreEqual(normalized, explicitNormalized, 1e-6f);
        Assert.IsFalse(CloudField.TryDensity(raw with { Shape = (CloudShape)99 }, Radius, Point, out _));
    }

    [TestMethod]
    public void ExplicitAdvectionKeepsMorphologyIndependentOfAbsoluteClockAndWraps()
    {
        var profile = Profile with { FormationWeights = new(.25f), AdvectionOffsetCells = new(3, 5, 7) };
        float previous = 0;
        for (int step = 0; step <= 1000; step++)
        {
            var t = step / 1000f;
            var sample = profile with { FormationWeights = new(1 - t, 0, t, 0) };
            Assert.IsTrue(CloudField.TryDensity(sample, Radius, Point, out var small));
            Assert.IsTrue(CloudField.TryDensity(sample with { SimulationTimeSeconds = double.MaxValue }, Radius, Point, out var large));
            Assert.AreEqual(small, large);
            if (step > 0) Assert.IsLessThan(.1f, MathF.Abs(small - previous));
            previous = small;
        }
        Assert.IsTrue(CloudField.TryDensity(profile with { AdvectionOffsetCells = Vector3.Zero }, Radius, Point, out var zero));
        Assert.IsTrue(CloudField.TryDensity(profile with { AdvectionOffsetCells = new(64) }, Radius, Point, out var wrapped));
        Assert.AreEqual(zero, wrapped, 1e-6f);
        foreach (var offset in new[] { new Vector3(-1, 0, 0), new(0, 65, 0), new(0, 0, float.NaN), new(float.PositiveInfinity, 0, 0) })
            Assert.IsFalse(CloudField.TryDensity(profile with { AdvectionOffsetCells = offset }, Radius, Point, out _));
        Assert.IsFalse(CloudField.TryDensity(Profile with { AdvectionOffsetCells = Vector3.Zero }, Radius, Point, out _));
    }

    [TestMethod]
    public void BlendedViewAndLightAreDeterministicFiniteAndAllocationFree()
    {
        var profile = Profile with { FormationWeights = new(.25f) };
        Assert.IsTrue(CloudField.TryDensity(profile, Radius, Point, out var initial));
        var origin = new Vector3(16, 1024, 8);
        Assert.IsTrue(CloudField.TryDensity(profile, Radius, origin + (Point - origin), out var canonical));
        Assert.AreEqual(initial, canonical);
        foreach (var time in new[] { 0d, 3d, double.MaxValue })
        foreach (var quality in Enum.GetValues<CloudLightDensityQuality>())
        {
            var light = new CloudIllumination(Vector3.UnitX, Vector3.One, Vector3.One, 1, 100, 8)
                { LightDensityQuality = quality };
            var moving = profile with { SimulationTimeSeconds = time };
            Assert.IsTrue(CloudLighting.TryTransmission(moving, Radius, Point, light, out var value));
            Assert.IsTrue(value.X is >= 0 and <= 1);
            Assert.IsTrue(CloudLighting.TryTransmission(moving, Radius, Point, light, out var paused));
            Assert.AreEqual(value, paused);
        }
        Assert.IsTrue(CloudField.TrySample(profile, Radius, Point, out _));
        var before = GC.GetAllocatedBytesForCurrentThread();
        bool valid = true;
        for (int index = 0; index < 1024; index++) valid &= CloudField.TrySample(profile, Radius, Point, out _);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(valid);
        Assert.AreEqual(0L, allocated);
    }
}
