using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class AuroraRayIntegrationTests
{
    private const float Radius = 1_000_000;
    private static readonly RenderAurora Profile = new(Quaternion.Identity, 123, 42, 0.8f, 20_000, 30_000, 3);
    // Centre of the main sheet at longitude zero for the fixed seed/time recipe.
    private static readonly float Centre = (float)AuroraField.OvalCentreSine(Profile, 0);
    private static readonly Vector3 Radial = Vector3.Normalize(new(MathF.Sqrt(1 - Centre * Centre), Centre, 0));

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void SurfaceAndOrbitIntegrateEmissionInFrontOfTheOpaqueSurface()
    {
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, Radial * (Radius + 1000), Radial,
            100_000, 64, default, out var surface, out var surfaceWork));
        Assert.IsGreaterThan(0f, surface.Radiance.Length());
        Assert.AreEqual(1, surfaceWork.IntervalCount);
        Assert.AreEqual(64, surfaceWork.SampleCount);
        Assert.IsFalse(surfaceWork.PlanetClipped);

        var orbitEye = Radial * (Radius * 1.2f);
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, orbitEye, -Radial,
            170_000, 64, default, out var foreground, out var foregroundWork));
        Assert.IsGreaterThan(0f, foreground.Radiance.Length());
        Assert.AreEqual(1, foregroundWork.IntervalCount);
        Assert.IsFalse(foregroundWork.PlanetClipped);
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, orbitEye, -Radial,
            100_000, 64, default, out var hidden, out var hiddenWork));
        Assert.AreEqual(OpticalSegment.Identity, hidden);
        Assert.AreEqual(0, hiddenWork.SampleCount);
    }

    [TestMethod]
    public void PlanetClipsTheFarShellInsteadOfEmittingThroughThePlanet()
    {
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, Radial * (Radius * 1.2f), -Radial,
            1_000_000, 64, default, out var segment, out var work));
        Assert.IsTrue(work.PlanetClipped);
        Assert.AreEqual(1, work.IntervalCount);
        Assert.AreEqual(64, work.SampleCount);
        Assert.AreEqual(200_000d, work.ClippedDistanceMeters, 0.1);
        Assert.IsGreaterThan(0f, segment.Radiance.Length());
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, Vector3.UnitY * Radius, -Vector3.UnitY,
            1_000_000, 64, default, out var blocked, out var blockedWork));
        Assert.AreEqual(OpticalSegment.Identity, blocked);
        Assert.AreEqual(0d, blockedWork.ClippedDistanceMeters);
        Assert.IsTrue(blockedWork.PlanetClipped);
    }

    [TestMethod]
    public void TwoShellIntervalsShareTheTotalBudgetIncludingTheMinimumBudget()
    {
        var sine = 1.01f / 1.2f;
        var ray = new Vector3(-MathF.Sqrt(1 - sine * sine), sine, 0);
        foreach (var budget in new[] { 2, 17, AuroraRayIntegration.MaximumSteps })
        {
            Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, Vector3.UnitX * (Radius * 1.2f), ray,
                2_000_000, budget, default, out var segment, out var work));
            Assert.AreEqual(2, work.IntervalCount);
            Assert.AreEqual(budget, work.SampleCount);
            Assert.IsFalse(work.PlanetClipped);
            Assert.IsTrue(segment.IsValid);
        }
    }

    [TestMethod]
    public void NoAuroraIntervalStillIntegratesTheFiniteConstantMedium()
    {
        var medium = new OpticalMedium(new(0.001f, 0.002f, 0.003f), new(0.01f, 0.02f, 0.03f));
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, Radial * (Radius * 1.2f), Radial,
            100, 64, medium, out var actual, out var work));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous([medium], 100, out var expected));
        Assert.AreEqual(expected, actual);
        Assert.AreEqual(0, work.IntervalCount);
        Assert.AreEqual(0, work.SampleCount);
        Assert.AreEqual(100d, work.ClippedDistanceMeters);
    }

    [TestMethod]
    public void ConstantExtinctionAttenuatesThePrefixBeforeAnyAuroraEmission()
    {
        var eye = Radial * (Radius * 1.2f);
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, eye, -Radial,
            1_000_000, 128, default, out var bare, out _));
        var extinction = new OpticalMedium(new(0.00001f), Vector3.Zero);
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, eye, -Radial,
            1_000_000, 128, extinction, out var attenuated, out var work));
        // Every emission sample is behind at least 150 km of this same medium.
        var upperTransmission = MathF.Exp(-0.00001f * 149_999);
        Assert.IsLessThanOrEqualTo(bare.Radiance.Length() * upperTransmission, attenuated.Radiance.Length());
        Assert.AreEqual(Math.Exp(-0.00001f * work.ClippedDistanceMeters), attenuated.Transmittance.X, 1e-6);
    }

    [TestMethod]
    public void ZeroActivityRetainsTheConstantMediumAndRequiresNoFieldSamples()
    {
        var medium = new OpticalMedium(new(0.001f), new(0.002f));
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile with { Activity = 0 }, Radius,
            Radial * (Radius + 1000), Radial, 100_000, 128, medium, out var actual, out var work));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous([medium], 100_000, out var expected));
        Assert.AreEqual(expected, actual);
        Assert.AreEqual(0, work.SampleCount);
    }

    [TestMethod]
    public void PausedInputsReproduceTheRayWhileSimulationTimeEvolvesIt()
    {
        var eye = Radial * (Radius + 1000);
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, eye, Radial, 100_000, 64, default, out var first, out var firstWork));
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, eye, Radial, 100_000, 64, default, out var paused, out var pausedWork));
        Assert.AreEqual(first, paused);
        Assert.AreEqual(firstWork, pausedWork);
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile with { SimulationTimeSeconds = 130 }, Radius,
            eye, Radial, 100_000, 64, default, out var advanced, out _));
        Assert.IsGreaterThan(0.0001f, Vector3.Distance(first.Radiance, advanced.Radiance));
    }

    [TestMethod]
    public void QuadratureQualityIsMeasuredAgainstAnIndependentFineSum()
    {
        var eye = Radial * (Radius + 1000);
        var reference = FineRadialSum(4096);
        var single = FineRadialSum(1);
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, eye, Radial, 100_000, 64, default, out var sixtyFour, out var work64));
        Assert.IsTrue(AuroraRayIntegration.TryIntegrate(Profile, Radius, eye, Radial, 100_000, 128, default, out var oneTwentyEight, out var work128));
        var error1 = Vector3.Distance(single, reference);
        var error64 = Vector3.Distance(sixtyFour.Radiance, reference);
        var error128 = Vector3.Distance(oneTwentyEight.Radiance, reference);
        TestContext.WriteLine($"Aurora radial quadrature L2 error: one={error1:R};64={error64:R};128={error128:R};reference={reference}; steps={work64.SampleCount}/{work128.SampleCount}. Not a performance measurement.");
        Assert.IsLessThan(error1, error64);
        // Both sums can already sit at the single-precision floor of a position a million metres from the origin.
        Assert.IsLessThanOrEqualTo(MathF.Max(error64 * 1.1f, reference.Length() * 0.00002f), error128);
        Assert.IsLessThan(reference.Length() * 0.002f, error64);
        Assert.IsLessThan(reference.Length() * 0.0006f, error128);
    }

    [TestMethod]
    public void InvalidRayAndProfileBoundsFailWithoutPartialResults()
    {
        foreach (var budget in new[] { 0, 1, 129 })
            Assert.IsFalse(AuroraRayIntegration.TryIntegrate(Profile, Radius, Vector3.UnitY * Radius,
                Vector3.UnitY, 100, budget, default, out _, out _));
        foreach (var distance in new[] { -1d, double.NaN, double.PositiveInfinity, 129d * Radius })
            Assert.IsFalse(AuroraRayIntegration.TryIntegrate(Profile, Radius, Vector3.UnitY * Radius,
                Vector3.UnitY, distance, 64, default, out _, out _));
        Assert.IsFalse(AuroraRayIntegration.TryIntegrate(Profile, Radius, Vector3.UnitY * (Radius - 1), Vector3.UnitY,
            100, 64, default, out var rejected, out var rejectedWork));
        Assert.AreEqual(OpticalSegment.Identity, rejected);
        Assert.AreEqual(default, rejectedWork);
        Assert.IsFalse(AuroraRayIntegration.TryIntegrate(Profile, Radius, Vector3.UnitY * Radius,
            Vector3.UnitY * 2, 100, 64, default, out _, out _));
        Assert.IsFalse(AuroraRayIntegration.TryIntegrate(Profile, Radius, Vector3.UnitY * Radius,
            Vector3.UnitY, 100, 64, new(new(-1), Vector3.Zero), out _, out _));
    }

    private static Vector3 FineRadialSum(int steps)
    {
        double x = 0, y = 0, z = 0;
        var length = (double)Profile.ThicknessMeters / steps;
        for (var index = 0; index < steps; index++)
        {
            var radius = Radius + Profile.BaseAltitudeMeters + (index + 0.5) * length;
            Assert.IsTrue(AuroraField.TrySample(Profile, Radius, Radial * (float)radius, out var sample));
            x += sample.SourceRadiancePerMeter.X * length;
            y += sample.SourceRadiancePerMeter.Y * length;
            z += sample.SourceRadiancePerMeter.Z * length;
        }
        return new((float)x, (float)y, (float)z);
    }
}
