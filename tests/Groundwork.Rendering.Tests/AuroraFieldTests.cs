using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class AuroraFieldTests
{
    private const float Radius = 1_000_000;
    private static readonly RenderAurora Profile = new(Quaternion.Identity, 123, 42, 0.8f, 20_000, 30_000, 3);

    [TestMethod]
    public void PausedFieldIsDeterministicAndSimulationTimeAndSeedEvolveIt()
    {
        var point = Point(0.7642801f, 0.4f, 0.45f);
        Assert.IsTrue(AuroraField.TrySample(Profile, Radius, point, out var first));
        Assert.IsTrue(AuroraField.TrySample(Profile, Radius, point, out var paused));
        Assert.AreEqual(first, paused);
        Assert.IsTrue(AuroraField.TrySample(Profile with { SimulationTimeSeconds = 130 }, Radius, point, out var advanced));
        Assert.IsTrue(AuroraField.TrySample(Profile with { Seed = 43 }, Radius, point, out var reseeded));
        Assert.IsGreaterThan(1e-8f, Vector3.Distance(first.SourceRadiancePerMeter, advanced.SourceRadiancePerMeter));
        Assert.IsGreaterThan(1e-8f, Vector3.Distance(first.SourceRadiancePerMeter, reseeded.SourceRadiancePerMeter));
    }

    [TestMethod]
    public void BoundedPhasePreservesLargeTimeAndContinuousPeriodicWrap()
    {
        Assert.AreEqual(AuroraField.AnimationPhase(123.25), AuroraField.AnimationPhase(4096d * 1_000_000_000 + 123.25));
        Assert.AreEqual(0, AuroraField.AnimationPhase(4096));
        var point = Point(0.7642801f, 0.4f, 0.45f);
        Assert.IsTrue(AuroraField.TrySample(Profile with { SimulationTimeSeconds = 4096 - 0.00001 }, Radius, point, out var before));
        Assert.IsTrue(AuroraField.TrySample(Profile with { SimulationTimeSeconds = 0.00001 }, Radius, point, out var after));
        Near(before.SourceRadiancePerMeter, after.SourceRadiancePerMeter, 1e-7f);
    }

    [TestMethod]
    public void MagneticFrameRotatesTheSamePlanetFieldWithoutCameraOrRebaseInputs()
    {
        var point = Point(0.7642801f, 0.4f, 0.45f);
        var rotation = Quaternion.CreateFromYawPitchRoll(0.6f, -0.3f, 0.2f);
        Assert.IsTrue(AuroraField.TrySample(Profile, Radius, point, out var original));
        Assert.IsTrue(AuroraField.TrySample(Profile with { MagneticToPlanet = rotation }, Radius,
            Vector3.Transform(point, rotation), out var rotated));
        Near(original.SourceRadiancePerMeter, rotated.SourceRadiancePerMeter, 1e-7f);
    }

    [TestMethod]
    public void FiniteShellEndpointsAreDarkAndContinuous()
    {
        foreach (var height in new[] { -1f, 0f, 1f, 2f })
        {
            Assert.IsTrue(AuroraField.TrySample(Profile, Radius, Point(0.7642801f, 0.4f, height), out var outside));
            Near(Vector3.Zero, outside.SourceRadiancePerMeter, 1e-12f);
            Assert.AreEqual(Vector3.Zero, outside.ExtinctionPerMeter);
        }
        foreach (var height in new[] { 0.00001f, 0.99999f })
        {
            Assert.IsTrue(AuroraField.TrySample(Profile, Radius, Point(0.7642801f, 0.4f, height), out var edge));
            Assert.IsLessThanOrEqualTo(1e-9f, edge.SourceRadiancePerMeter.Length());
        }
    }

    [TestMethod]
    public void EmissionIsBoundedAndZeroActivityOrGainIsExactlyDark()
    {
        for (var latitude = -1f; latitude <= 1; latitude += 0.05f)
        for (var longitude = -3f; longitude <= 3; longitude += 0.3f)
        for (var height = 0.1f; height < 1; height += 0.2f)
        {
            Assert.IsTrue(AuroraField.TrySample(Profile, Radius, Point(latitude, longitude, height), out var sample));
            Assert.IsTrue(sample.IsValid);
            Assert.AreEqual(Vector3.Zero, sample.ExtinctionPerMeter);
            var bound = Profile.Activity * Profile.EmissionRadiance / Profile.ThicknessMeters;
            Assert.IsLessThanOrEqualTo(bound, sample.SourceRadiancePerMeter.X);
            Assert.IsLessThanOrEqualTo(bound, sample.SourceRadiancePerMeter.Y);
            Assert.IsLessThanOrEqualTo(bound, sample.SourceRadiancePerMeter.Z);
        }
        foreach (var inactive in new[] { Profile with { Activity = 0 }, Profile with { EmissionRadiance = 0 } })
        {
            Assert.IsTrue(AuroraField.TrySample(inactive, Radius, Point(0.7642801f, 0.4f, 0.45f), out var dark));
            Assert.AreEqual(default, dark);
        }
    }

    [TestMethod]
    public void ThinCurtainDoesNotBecomeAConstantBroadOvalGlow()
    {
        // Analytic oval centre for this fixed seed/time/longitude recipe, independent of sample height.
        const float centre = 0.7642801f;
        Assert.IsTrue(AuroraField.TrySample(Profile, Radius, Point(centre, 0.4f, 0.45f), out var curtain));
        Assert.IsTrue(AuroraField.TrySample(Profile, Radius, Point(centre + 0.03f, 0.4f, 0.45f), out var outside));
        Assert.IsGreaterThan(1e-6f, curtain.SourceRadiancePerMeter.Length());
        Assert.IsLessThan(curtain.SourceRadiancePerMeter.Length() * 0.001f, outside.SourceRadiancePerMeter.Length());
    }

    [TestMethod]
    public void InvalidInputsFailWithoutInventingRadiance()
    {
        RenderAurora[] invalid = [Profile with { MagneticToPlanet = default },
            Profile with { MagneticToPlanet = new(float.NaN, 0, 0, 1) },
            Profile with { SimulationTimeSeconds = double.NaN }, Profile with { SimulationTimeSeconds = double.PositiveInfinity },
            Profile with { SimulationTimeSeconds = -1 }, Profile with { Activity = float.NaN }, Profile with { Activity = 1.01f },
            Profile with { BaseAltitudeMeters = -1 }, Profile with { BaseAltitudeMeters = Radius },
            Profile with { ThicknessMeters = 0 }, Profile with { ThicknessMeters = Radius },
            Profile with { EmissionRadiance = float.PositiveInfinity }, Profile with { EmissionRadiance = -1 }];
        foreach (var profile in invalid)
        {
            Assert.IsFalse(AuroraField.TrySample(profile, Radius, Vector3.UnitY * Radius, out var sample));
            Assert.AreEqual(default, sample);
        }
        foreach (var radius in new[] { 0f, float.NaN, float.PositiveInfinity, 1.1e9f })
            Assert.IsFalse(AuroraField.TrySample(Profile, radius, Vector3.One, out _));
        Assert.IsFalse(AuroraField.TrySample(Profile, Radius, new(float.PositiveInfinity, 0, 0), out _));
        Assert.IsTrue(float.IsNaN(AuroraField.AnimationPhase(double.NaN)));
    }

    [TestMethod]
    public void PlanetScaleBoundsRemainFiniteAtSmallAndLargeRadii()
    {
        foreach (var radius in new[] { 1f, 1e9f })
        {
            var profile = Profile with { BaseAltitudeMeters = 0.02f * radius, ThicknessMeters = 0.03f * radius };
            var point = Vector3.Normalize(new(1, 1, 0)) * (radius + profile.BaseAltitudeMeters + profile.ThicknessMeters * 0.5f);
            Assert.IsTrue(AuroraField.TrySample(profile, radius, point, out var sample));
            Assert.IsTrue(sample.IsValid);
        }
    }

    [TestMethod]
    public void AuroraSourceCombinesWithExtinctionBeforeSharedOpticalIntegration()
    {
        Assert.IsTrue(AuroraField.TrySample(Profile, Radius, Point(0.7642801f, 0.4f, 0.45f), out var aurora));
        var fog = new OpticalMedium(new(0.001f, 0.002f, 0.003f), new(0.01f, 0.02f, 0.03f));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous([aurora, fog], 500, out var combined));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous([new(fog.ExtinctionPerMeter,
            fog.SourceRadiancePerMeter + aurora.SourceRadiancePerMeter)], 500, out var reference));
        Near(reference.Radiance, combined.Radiance, 1e-6f);
        Assert.AreEqual(reference.Transmittance, combined.Transmittance);
        Assert.IsTrue(combined.IsValid);
    }

    private static Vector3 Point(float latitudeSine, float longitude, float height)
    {
        var radial = MathF.Sqrt(MathF.Max(0, 1 - latitudeSine * latitudeSine));
        return new Vector3(radial * MathF.Cos(longitude), latitudeSine, radial * MathF.Sin(longitude)) *
            (Radius + Profile.BaseAltitudeMeters + Profile.ThicknessMeters * height);
    }

    private static void Near(Vector3 expected, Vector3 actual, float tolerance) =>
        Assert.IsLessThanOrEqualTo(tolerance, Vector3.Distance(expected, actual));
}
