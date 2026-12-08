using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class AuroraRayFilterTests
{
    [TestMethod]
    public void ResolvedPowerIsExactAndUnresolvedPowerHasTheAnalyticPhaseMean()
    {
        foreach (var power in new[] { 0f, .001f, .25f, .75f, 1f })
        {
            Assert.AreEqual(power, AuroraRayFilter.FilterPower(power, 0));
            Assert.AreEqual(power, AuroraRayFilter.FilterPower(power, .5f));
            Assert.AreEqual(AuroraRayFilter.MeanPower, AuroraRayFilter.FilterPower(power, MathF.Tau));
            Assert.AreEqual(AuroraRayFilter.MeanPower, AuroraRayFilter.FilterPower(power, float.MaxValue));
        }
    }

    [TestMethod]
    public void EveryFixedFootprintPreservesPhaseAverageEmission()
    {
        const int samples = 32768;
        foreach (var span in new[] { 0f, .5f, 1f, 3f, MathF.Tau, 10f })
        {
            double sum = 0;
            for (var index = 0; index < samples; index++)
            {
                var ray = .5 + .5 * Math.Sin((index + .5) * Math.Tau / samples);
                var power = (float)Math.Pow(ray, 8);
                sum += .03 + .97 * AuroraRayFilter.FilterPower(power, span);
            }
            var expected = .03 + .97 * (12870d / 65536);
            Assert.AreEqual(expected, sum / samples, 0.0000003);
        }
    }

    [TestMethod]
    public void FilteringIsFiniteBoundedAndContinuousWithoutBrighteningItsMean()
    {
        foreach (var power in new[] { 0f, .1f, .8f, 1f })
        {
            var previous = AuroraRayFilter.FilterPower(power, 0);
            for (var step = 1; step <= 256; step++)
            {
                var value = AuroraRayFilter.FilterPower(power, step * MathF.Tau / 256);
                Assert.IsTrue(float.IsFinite(value) && value >= 0 && value <= 1);
                Assert.IsLessThan(.01f, MathF.Abs(value - previous));
                Assert.IsTrue(power >= AuroraRayFilter.MeanPower ? value <= previous : value >= previous);
                previous = value;
            }
            Assert.IsLessThan(.000001f, MathF.Abs(AuroraRayFilter.FilterPower(power, .499f) -
                AuroraRayFilter.FilterPower(power, .501f)));
            Assert.IsLessThan(.000001f, MathF.Abs(AuroraRayFilter.FilterPower(power, MathF.Tau - .001f) -
                AuroraRayFilter.FilterPower(power, MathF.Tau + .001f)));
        }
    }

    [TestMethod]
    public void DirectionalStepPreservesSurfaceMeridianDetailAndFiltersUnresolvedPixels()
    {
        var position = new Vector3(1.1f, .8f, 0);
        var meridional = AuroraRayFilter.PhaseSpanBound(position, Vector3.UnitY, .004f, 0, .1f, 1);
        var azimuthal = AuroraRayFilter.PhaseSpanBound(position, Vector3.UnitZ, .004f, 0, .1f, 1);
        Assert.IsLessThan(.5f, meridional);
        Assert.IsGreaterThan(meridional * 10, azimuthal);
        Assert.AreEqual(1f, AuroraRayFilter.FilterPower(1, meridional));
        var distantPixel = AuroraRayFilter.PhaseSpanBound(position, Vector3.UnitY, .004f, .02f, .1f, 1);
        Assert.AreEqual(MathF.Tau, distantPixel);
        Assert.AreEqual(AuroraRayFilter.MeanPower, AuroraRayFilter.FilterPower(1, distantPixel));
        Assert.AreEqual(0, AuroraRayFilter.PhaseSpanBound(Vector3.UnitY, Vector3.UnitZ, 0, 0, .1f, 1));
    }

    [TestMethod]
    public void FootprintBoundIsScaleInvariantAndHandlesAxisCrossingConservatively()
    {
        var position = new Vector3(1.1f, .8f, .2f);
        var ray = Vector3.Normalize(new Vector3(.3f, .2f, .5f));
        var baseline = AuroraRayFilter.PhaseSpanBound(position, ray, .0005f, .0001f, .1f, .8f);
        foreach (var scale in new[] { .001f, 1000f, 1e9f })
            Assert.AreEqual(baseline, AuroraRayFilter.PhaseSpanBound(position * scale, ray,
                .0005f * scale, .0001f * scale, .1f * scale, .8f), .00001f);
        Assert.AreEqual(MathF.Tau, AuroraRayFilter.PhaseSpanBound(new(.001f, 1, 0),
            Vector3.UnitX, .01f, 0, .1f, 1));
    }

    [TestMethod]
    public void InvalidPowerAndFootprintInputsAreRejected()
    {
        foreach (var power in new[] { float.NaN, float.PositiveInfinity, -.01f, 1.01f })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AuroraRayFilter.FilterPower(power, 1));
        foreach (var span in new[] { float.NaN, float.PositiveInfinity, -.01f })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AuroraRayFilter.FilterPower(.5f, span));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AuroraRayFilter.PhaseSpanBound(
            Vector3.Zero, Vector3.UnitX, .1f, .1f, .1f, 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AuroraRayFilter.PhaseSpanBound(
            Vector3.UnitY, Vector3.Zero, .1f, .1f, .1f, 1));
        foreach (var invalid in new[] { float.NaN, float.PositiveInfinity, -.01f })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AuroraRayFilter.PhaseSpanBound(
                Vector3.UnitY, Vector3.UnitX, invalid, .1f, .1f, 1));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AuroraRayFilter.PhaseSpanBound(
                Vector3.UnitY, Vector3.UnitX, .1f, invalid, .1f, 1));
        }
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AuroraRayFilter.PhaseSpanBound(
            Vector3.UnitY, Vector3.UnitX, .1f, .1f, 0, 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AuroraRayFilter.PhaseSpanBound(
            Vector3.UnitY, Vector3.UnitX, .1f, .1f, .1f, float.NaN));
    }
}
