using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class CloudFieldTests
{
    private const float Radius = 1000;
    private static readonly CloudProfile Profile = new(CloudShape.Cumulus, 42, 0, 100, 200, 80,
        new(8, 0, 0), 0.8f, new(0.1f, 0.2f, 0.3f), new(1, 2, 3));
    private static readonly Vector3 Point = new(32, 1200, 17);

    [TestMethod]
    public void SeedTimeAndShapeAreDeterministicWithoutCameraState()
    {
        Assert.IsTrue(CloudField.TryDensity(Profile, Radius, Point, out var initial));
        Assert.IsTrue(CloudField.TryDensity(Profile, Radius, Point, out var paused));
        Assert.AreEqual(initial, paused);
        Assert.IsGreaterThan(0f, initial);
        Assert.IsTrue(CloudField.TryDensity(Profile with { Seed = 43 }, Radius, Point, out var seeded));
        Assert.IsTrue(CloudField.TryDensity(Profile with { SimulationTimeSeconds = 3 }, Radius, Point, out var moved));
        Assert.IsTrue(CloudField.TryDensity(Profile with { Shape = CloudShape.Stratus }, Radius, Point, out var stratus));
        Assert.AreNotEqual(initial, seeded);
        Assert.AreNotEqual(initial, moved);
        Assert.AreNotEqual(initial, stratus);
    }

    [TestMethod]
    public void WindAdvectsCanonicalNoiseAndWrapsContinuously()
    {
        var profile = Profile with { SimulationTimeSeconds = 8 };
        Assert.IsTrue(CloudField.TryDensity(profile, Radius, Point, out var advected));
        // Mirroring X preserves radial altitude while x - wind*t reproduces the translated noise coordinate.
        Assert.IsTrue(CloudField.TryDensity(Profile, Radius, Point with { X = -Point.X }, out var reference));
        Assert.AreEqual(reference, advected);
        var period = CloudField.PeriodCells * Profile.FeatureSizeMeters / Profile.WindMetersPerSecond.X;
        Assert.IsTrue(CloudField.TryDensity(Profile, Radius, Point, out var initial));
        Assert.IsTrue(CloudField.TryDensity(Profile with { SimulationTimeSeconds = period }, Radius, Point, out var repeated));
        Assert.AreEqual(initial, repeated);
        foreach (var shape in Enum.GetValues<CloudShape>())
        {
            Assert.IsTrue(CloudField.TryDensity(Profile with { Shape = shape, SimulationTimeSeconds = period - 0.0001 }, Radius, Point, out var a));
            Assert.IsTrue(CloudField.TryDensity(Profile with { Shape = shape, SimulationTimeSeconds = 0.0001 }, Radius, Point, out var b));
            Assert.AreEqual(a, b, 0.0001f, $"{shape} wind wrap must be continuous.");
        }
        Assert.IsTrue(CloudField.TryDensity(Profile with { SimulationTimeSeconds = period - 0.0001 }, Radius, Point, out var before));
        Assert.IsTrue(CloudField.TryDensity(Profile with { SimulationTimeSeconds = 0.0001 }, Radius, Point, out var after));
        Assert.AreEqual(before, after, 0.0001f);
        Assert.IsTrue(CloudField.TryDensity(Profile with { WindMetersPerSecond = Vector3.Zero, SimulationTimeSeconds = double.MaxValue },
            Radius, Point, out var still));
        Assert.AreEqual(initial, still);
    }

    [TestMethod]
    public void RadialLayerAndCoverageEndpointsAreEmptyAndContinuous()
    {
        foreach (var shape in Enum.GetValues<CloudShape>())
        foreach (var height in new[] { -1f, 0f, 1f, 2f })
        {
            var point = Vector3.UnitX * (Radius + Profile.BaseAltitudeMeters + Profile.ThicknessMeters * height);
            Assert.IsTrue(CloudField.TrySample(Profile with { Shape = shape }, Radius, point, out var medium));
            Assert.AreEqual(default, medium);
        }
        foreach (var height in new[] { 0.00001f, 0.99999f })
        {
            var point = Vector3.UnitY * (Radius + Profile.BaseAltitudeMeters + Profile.ThicknessMeters * height);
            Assert.IsTrue(CloudField.TryDensity(Profile with { Coverage = 1 }, Radius, point, out var density));
            Assert.IsLessThan(1e-6f, density);
        }
        Assert.IsTrue(CloudField.TrySample(Profile with { Coverage = 0 }, Radius, Point, out var empty));
        Assert.AreEqual(default, empty);
        Assert.IsTrue(CloudField.TrySample(Profile, Radius, Vector3.Zero, out empty));
        Assert.AreEqual(default, empty);
    }

    [TestMethod]
    public void DensityAndCoefficientsStayWithinDeclaredBounds()
    {
        foreach (var shape in Enum.GetValues<CloudShape>())
        for (var angle = 0f; angle < MathF.Tau; angle += 0.2f)
        for (var height = 0.1f; height < 1; height += 0.1f)
        {
            var point = new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0) *
                (Radius + Profile.BaseAltitudeMeters + Profile.ThicknessMeters * height);
            var profile = Profile with { Shape = shape };
            Assert.IsTrue(CloudField.TryDensity(profile, Radius, point, out var density));
            Assert.IsTrue(density is >= 0 and <= 1);
            Assert.IsTrue(CloudField.TrySample(profile, Radius, point, out var medium));
            Assert.IsTrue(medium.IsValid);
            Assert.AreEqual(profile.ExtinctionPerMeter * density, medium.ExtinctionPerMeter);
            Assert.AreEqual(profile.SourceRadiancePerMeter * density, medium.SourceRadiancePerMeter);
        }
    }

    [TestMethod]
    public void InvalidRecipesAndCoordinatesFailEvenWhenCoverageIsZero()
    {
        CloudProfile[] invalid = [Profile with { Shape = (CloudShape)4 },
            Profile with { SimulationTimeSeconds = -1 }, Profile with { SimulationTimeSeconds = double.NaN },
            Profile with { SimulationTimeSeconds = double.PositiveInfinity },
            Profile with { BaseAltitudeMeters = -1 }, Profile with { BaseAltitudeMeters = float.NaN },
            Profile with { ThicknessMeters = 0 }, Profile with { ThicknessMeters = float.PositiveInfinity },
            Profile with { ThicknessMeters = Radius }, Profile with { FeatureSizeMeters = 0 },
            Profile with { FeatureSizeMeters = float.NaN }, Profile with { FeatureSizeMeters = 1.1e9f },
            Profile with { Coverage = float.NaN }, Profile with { Coverage = 1.01f },
            Profile with { WindMetersPerSecond = new(float.NaN, 0, 0) },
            Profile with { WindMetersPerSecond = new(0, -1025, 0) },
            Profile with { ExtinctionPerMeter = new(-1, 0, 0) },
            Profile with { SourceRadiancePerMeter = new(0, float.PositiveInfinity, 0) },
            Profile with { SourceRadiancePerMeter = new(0, 0, 1025) }];
        foreach (var profile in invalid)
        {
            Assert.IsFalse(CloudField.TrySample(profile, Radius, Point, out var medium));
            Assert.AreEqual(default, medium);

        }
        Assert.IsFalse(CloudField.TryDensity(Profile with { Coverage = 0, SimulationTimeSeconds = -1 }, Radius, Point, out _));
        foreach (var radius in new[] { 0f, float.NaN, float.PositiveInfinity, 1.1e9f })
            Assert.IsFalse(CloudField.TryDensity(Profile, radius, Point, out _));
        Assert.IsFalse(CloudField.TryDensity(Profile, Radius, new(0, float.NaN, 0), out _));
        Assert.IsFalse(CloudField.TryDensity(Profile with { Coverage = 0 }, Radius, new(float.PositiveInfinity, 0, 0), out _));
    }

    [TestMethod]
    public void FiniteExtremeTimeCoordinatesAndScalesRemainBounded()
    {
        foreach (var radius in new[] { 1f, 1e9f })
        foreach (var scale in new[] { 0.01f, 1e9f })
        {
            var profile = Profile with { BaseAltitudeMeters = 0.1f * radius, ThicknessMeters = 0.2f * radius,
                FeatureSizeMeters = scale, SimulationTimeSeconds = double.MaxValue, WindMetersPerSecond = new(1024, -1024, float.Epsilon) };
            Assert.IsTrue(CloudField.TrySample(profile, radius, Vector3.UnitY * radius * 1.2f, out var medium));
            Assert.IsTrue(medium.IsValid);
            Assert.IsTrue(CloudField.TrySample(profile, radius, new(float.MaxValue, float.MaxValue, float.MaxValue), out medium));
            Assert.AreEqual(default, medium);
        }
    }

    [TestMethod]
    public void CloudAndAuroraUseOneCombinedCoefficientIntegration()
    {
        var aurora = new RenderAurora(Quaternion.Identity, 123, 42, 1, 100, 200, 3);
        const float latitude = 0.7642801f;
        var horizontal = MathF.Sqrt(1 - latitude * latitude);
        var point = new Vector3(horizontal * MathF.Cos(0.4f), latitude, horizontal * MathF.Sin(0.4f)) * 1190;
        Assert.IsTrue(CloudField.TrySample(Profile with { Coverage = 1 }, Radius, point, out var cloud));
        Assert.IsTrue(AuroraField.TrySample(aurora, Radius, point, out var emission));
        Assert.IsGreaterThan(0f, emission.SourceRadiancePerMeter.Length());
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous([cloud, emission], 5, out var combined));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(
            [new(cloud.ExtinctionPerMeter + emission.ExtinctionPerMeter,
                cloud.SourceRadiancePerMeter + emission.SourceRadiancePerMeter)], 5, out var summed));
        // The reference adds the two sources in single precision, the integrator in double precision.
        Assert.IsLessThanOrEqualTo(summed.Radiance.Length() * 2.4e-7f, Vector3.Distance(summed.Radiance, combined.Radiance));
        Assert.AreEqual(summed.Transmittance, combined.Transmittance);
        Assert.IsTrue(combined.IsValid);
        Assert.IsLessThan(1f, combined.Transmittance.X);
    }

    [TestMethod]
    public void CirrusAndDeepConvectionHaveDistinctBoundedVerticalProfiles()
    {
        var profile = Profile with { Coverage = 1, WindMetersPerSecond = Vector3.Zero };
        Assert.IsTrue(CloudField.TryDensity(profile, Radius, Point, out var cumulus));
        Assert.IsTrue(CloudField.TryDensity(profile with { Shape = CloudShape.Cirrus }, Radius, Point, out var cirrus));
        Assert.IsTrue(CloudField.TryDensity(profile with { Shape = CloudShape.Cumulonimbus }, Radius, Point, out var deep));
        Assert.AreNotEqual(cumulus, cirrus);
        Assert.AreNotEqual(cumulus, deep);
        Assert.IsGreaterThan(0f, cirrus);
        Assert.IsGreaterThan(0f, deep);
        foreach (var shape in new[] { CloudShape.Cirrus, CloudShape.Cumulonimbus })
        {
            var sample = profile with { Shape = shape, SimulationTimeSeconds = double.MaxValue,
                WindMetersPerSecond = new(1024, -1024, float.Epsilon) };
            Assert.IsTrue(CloudField.TryDensity(sample, Radius, Point, out var density));
            Assert.IsTrue(density is >= 0 and <= 1);
        }
    }

    [TestMethod]
    public void RepeatedSamplingAllocatesNoManagedMemory()
    {
        Assert.IsTrue(CloudField.TrySample(Profile, Radius, Point, out _));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var success = true;
        for (var i = 0; i < 1000; i++)
            success &= CloudField.TrySample(Profile, Radius, Point, out _);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(success);
        Assert.AreEqual(0L, allocated);
    }
}
