using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class CloudLightingTests
{
    private const float Radius = 1000;
    private static readonly CloudProfile Profile = new(CloudShape.Stratus, 42, 0, 100, 200, 80,
        Vector3.Zero, 1, new(.01f, .02f, .03f), Vector3.Zero);
    private static readonly Vector3 Point = new(0, 1200, 0);
    private static readonly CloudIllumination Light = new(Vector3.UnitX, new(3, 2, 1), new(.3f), 1, 100, 4);

    [TestMethod]
    public void MidpointTransmissionMatchesTheDeclaredCloudOpticalDepth()
    {
        var light = Light with { LightSampleCount = 1 };
        Assert.IsTrue(CloudField.TryDensity(Profile, Radius, Point + Vector3.UnitX * 50, out var density));
        Assert.IsTrue(CloudLighting.TryTransmission(Profile, Radius, Point, light, out var transmission));
        Assert.AreEqual(MathF.Exp(-Profile.ExtinctionPerMeter.X * density * 100), transmission.X, 1e-6f);
        Assert.AreEqual(MathF.Exp(-Profile.ExtinctionPerMeter.Y * density * 100), transmission.Y, 1e-6f);
        Assert.AreEqual(MathF.Exp(-Profile.ExtinctionPerMeter.Z * density * 100), transmission.Z, 1e-6f);
        Assert.IsTrue(transmission.X > transmission.Y && transmission.Y > transmission.Z);
        Assert.IsTrue(CloudLighting.TryTransmission(Profile, Radius, Point, Light with { LightDistanceMeters = 0 }, out var zero));
        Assert.AreEqual(Vector3.One, zero);
        Assert.IsTrue(CloudLighting.TryTransmission(Profile with { Coverage = 0 }, Radius, Point, Light, out var clear));
        Assert.AreEqual(Vector3.One, clear);
    }

    [TestMethod]
    public void SelfShadowAttenuatesSunAndPreservesSkyAndAuthoredEmission()
    {
        var profile = Profile with { SourceRadiancePerMeter = new(.1f, .2f, .3f) };
        Assert.IsTrue(CloudLighting.TrySample(profile, Radius, Point, Vector3.UnitX, Light, out var shadow));
        Assert.IsTrue(CloudLighting.TrySample(profile, Radius, Point, Vector3.UnitX,
            Light with { LightDistanceMeters = 0 }, out var lit));
        Assert.IsLessThan(lit.SourceRadiancePerMeter.X, shadow.SourceRadiancePerMeter.X);
        Assert.AreEqual(lit.ExtinctionPerMeter, shadow.ExtinctionPerMeter);
        Assert.IsTrue(CloudLighting.TrySample(profile, Radius, Point, Vector3.UnitX,
            Light with { SingleScatteringAlbedo = 0 }, out var emission));
        Assert.IsTrue(CloudField.TrySample(profile, Radius, Point, out var unlit));
        Assert.AreEqual(unlit, emission);
        Assert.IsTrue(CloudLighting.TrySample(Profile, Radius, Point, Vector3.UnitX,
            Light with { SunRadiance = Vector3.Zero }, out var sky));
        Assert.AreEqual(0, Vector3.Distance(sky.ExtinctionPerMeter * Light.SkyRadiance / (4 * MathF.PI),
            sky.SourceRadiancePerMeter), 1e-6f);
    }

    [TestMethod]
    public void ForwardScatteringIsBrighterAndCombinedMediaStillIntegrateOnce()
    {
        Assert.IsTrue(CloudLighting.TrySample(Profile, Radius, Point, Vector3.UnitX, Light, out var forward));
        Assert.IsTrue(CloudLighting.TrySample(Profile, Radius, Point, -Vector3.UnitX, Light, out var backward));
        Assert.IsGreaterThan(backward.SourceRadiancePerMeter.X, forward.SourceRadiancePerMeter.X);
        var other = new OpticalMedium(new(.02f), new(.2f));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous([forward, other], 10, out var shared));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous([new(forward.ExtinctionPerMeter + other.ExtinctionPerMeter,
            forward.SourceRadiancePerMeter + other.SourceRadiancePerMeter)], 10, out var summed));
        Assert.AreEqual(0, Vector3.Distance(summed.Radiance, shared.Radiance), 1e-6f);
        Assert.AreEqual(0, Vector3.Distance(summed.Transmittance, shared.Transmittance), 1e-6f);
    }

    [TestMethod]
    public void InvalidLightingFailsBeforeEmptyCloudAdmission()
    {
        CloudIllumination[] invalid = [Light with { SunDirection = Vector3.Zero },
            Light with { SunDirection = new(float.NaN, 0, 0) }, Light with { SunRadiance = new(-1, 0, 0) },
            Light with { SkyRadiance = new(float.PositiveInfinity) }, Light with { SingleScatteringAlbedo = float.NaN },
            Light with { SingleScatteringAlbedo = 1.01f }, Light with { LightDistanceMeters = -1 },
            Light with { LightDistanceMeters = float.PositiveInfinity }, Light with { LightSampleCount = 0 },
            Light with { LightSampleCount = CloudLighting.MaximumLightSamples + 1 }];
        foreach (var light in invalid)
        {
            Assert.IsFalse(CloudLighting.TrySample(Profile with { Coverage = 0 }, Radius, Point, Vector3.UnitX, light, out var result));
            Assert.AreEqual(default, result);
            Assert.IsFalse(CloudLighting.TryTransmission(Profile, Radius, Point, light, out _));
        }
        Assert.IsFalse(CloudLighting.TrySample(Profile, Radius, Point, Vector3.Zero, Light, out _));
        Assert.IsFalse(CloudLighting.TrySample(Profile, Radius, new(float.NaN), Vector3.UnitX, Light, out _));
    }

    [TestMethod]
    public void ExtremeValidInputsRemainFiniteAndSamplingAllocatesNothing()
    {
        var light = Light with { SunRadiance = new(1024), SkyRadiance = new(1024),
            LightDistanceMeters = 1e9f, LightSampleCount = CloudLighting.MaximumLightSamples };
        Assert.IsTrue(CloudLighting.TrySample(Profile with { ExtinctionPerMeter = new(1024) },
            Radius, Point, Vector3.UnitX, light, out var medium));
        Assert.IsTrue(medium.IsValid);
        Assert.IsTrue(CloudLighting.TrySample(Profile, Radius, Point, Vector3.UnitX, Light, out _));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var valid = true;
        for (var index = 0; index < 1000; index++)
            valid &= CloudLighting.TrySample(Profile, Radius, Point, Vector3.UnitX, Light, out _);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(valid);
        Assert.AreEqual(0L, allocated);
    }
}
