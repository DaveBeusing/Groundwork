using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class CloudLightDensityTests
{
    private const float Radius = 1000;
    private static readonly CloudProfile Profile = new(CloudShape.Cumulus, 42, 0, 100, 200, 80,
        new(8, 0, 0), 1, new(.01f, .02f, .03f), new(.1f));
    private static readonly Vector3 Point = new(32, 1200, 17);
    private static readonly CloudIllumination Light = new(Vector3.UnitX, new(3), new(.3f), 1, 100, 4);

    [TestMethod]
    public void DefaultFullTransmissionExactlyMatchesTheExistingDensityMarch()
    {
        Assert.AreEqual(CloudLightDensityQuality.Full, Light.LightDensityQuality);
        double column = 0;
        var step = (double)Light.LightDistanceMeters / Light.LightSampleCount;
        for (int index = 0; index < Light.LightSampleCount; index++)
        {
            var distance = (index + .5) * step;
            var point = new Vector3((float)(Point.X + distance), Point.Y, Point.Z);
            Assert.IsTrue(CloudField.TryDensity(Profile, Radius, point, out var density));
            column += density * step;
        }
        var expected = new Vector3((float)Math.Exp(-Profile.ExtinctionPerMeter.X * column),
            (float)Math.Exp(-Profile.ExtinctionPerMeter.Y * column), (float)Math.Exp(-Profile.ExtinctionPerMeter.Z * column));
        Assert.IsTrue(CloudLighting.TryTransmission(Profile, Radius, Point, Light, out var actual));
        Assert.AreEqual(expected, actual);
        Assert.IsTrue(CloudLighting.TryTransmission(Profile, Radius, Point,
            Light with { LightDensityQuality = CloudLightDensityQuality.Full }, out var explicitFull));
        Assert.AreEqual(expected, explicitFull);
    }

    [TestMethod]
    public void ShapeOnlyHasDeterministicDifferentLightTransportAndUnchangedViewExtinction()
    {
        var light = Light with { LightDensityQuality = CloudLightDensityQuality.ShapeOnly };
        foreach (var shape in Enum.GetValues<CloudShape>())
        {
            var profile = Profile with { Shape = shape };
            Assert.IsTrue(CloudLighting.TryTransmission(profile, Radius, Point, Light, out var full));
            Assert.IsTrue(CloudLighting.TryTransmission(profile, Radius, Point, light, out var simple));
            Assert.IsTrue(CloudLighting.TryTransmission(profile, Radius, Point, light, out var paused));
            Assert.AreEqual(simple, paused);
            Assert.AreNotEqual(full, simple);
            Assert.IsTrue(CloudField.TrySample(profile, Radius, Point, out var view));
            Assert.IsTrue(CloudLighting.TrySample(profile, Radius, Point, Vector3.UnitX, light, out var lit));
            Assert.AreEqual(view.ExtinctionPerMeter, lit.ExtinctionPerMeter);
            Assert.IsTrue(CloudLighting.TrySample(profile, Radius, Point, Vector3.UnitX,
                light with { SingleScatteringAlbedo = 0 }, out var emission));
            Assert.AreEqual(view, emission);
        }
    }

    [TestMethod]
    public void BothQualitiesRespectFiniteTransmissionAndTheExistingLightSampleCap()
    {
        foreach (var quality in Enum.GetValues<CloudLightDensityQuality>())
        foreach (var shape in Enum.GetValues<CloudShape>())
        foreach (var count in new[] { 1, CloudLighting.MaximumLightSamples })
        foreach (var distance in new[] { 0f, 100f, 1e9f })
        {
            var profile = Profile with { Shape = shape, SimulationTimeSeconds = double.MaxValue };
            var light = Light with { LightDensityQuality = quality, LightSampleCount = count, LightDistanceMeters = distance };
            Assert.IsTrue(CloudLighting.TryTransmission(profile, Radius, Point, light, out var value));
            Assert.IsTrue(value.X is >= 0 and <= 1 && value.Y is >= 0 and <= 1 && value.Z is >= 0 and <= 1);
        }
        foreach (var quality in Enum.GetValues<CloudLightDensityQuality>())
            Assert.IsFalse(CloudLighting.TryTransmission(Profile, Radius, Point,
                Light with { LightDensityQuality = quality, LightSampleCount = CloudLighting.MaximumLightSamples + 1 }, out _));
    }

    [TestMethod]
    public void UnknownQualityFailsEvenForEmptyOrZeroDistanceLightPaths()
    {
        foreach (var quality in new[] { (CloudLightDensityQuality)(-1), (CloudLightDensityQuality)2 })
        {
            var light = Light with { LightDensityQuality = quality, LightDistanceMeters = 0 };
            Assert.IsFalse(light.IsValid);
            Assert.IsFalse(CloudLighting.TryTransmission(Profile with { Coverage = 0 }, Radius, Point, light, out var value));
            Assert.AreEqual(default, value);
            Assert.IsFalse(CloudLighting.TrySample(Profile with { Coverage = 0 }, Radius, Point, Vector3.UnitX, light, out _));
        }
    }

    [TestMethod]
    public void ShapeOnlyLightSamplingRetainsNoStateAndAllocatesNothing()
    {
        var light = Light with { LightDensityQuality = CloudLightDensityQuality.ShapeOnly };
        Assert.IsTrue(CloudLighting.TryTransmission(Profile, Radius, Point, light, out var first));
        Assert.IsTrue(CloudLighting.TryTransmission(Profile with { SimulationTimeSeconds = 3 }, Radius, Point, light, out var moved));
        Assert.AreNotEqual(first, moved);
        Assert.IsTrue(CloudLighting.TryTransmission(Profile, Radius, Point, light, out var returned));
        Assert.AreEqual(first, returned);
        var before = GC.GetAllocatedBytesForCurrentThread();
        bool valid = true;
        for (int index = 0; index < 1000; index++)
            valid &= CloudLighting.TrySample(Profile, Radius, Point, Vector3.UnitX, light, out _);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(valid);
        Assert.AreEqual(0L, allocated);
    }
}
