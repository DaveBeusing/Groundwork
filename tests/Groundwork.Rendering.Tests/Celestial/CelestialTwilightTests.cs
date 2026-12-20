using System.Numerics;
using Groundwork.Rendering.Celestial;

namespace Groundwork.Rendering.Tests.Celestial;

[TestClass]
public sealed class CelestialTwilightTests
{
    private static readonly RenderCelestialSky Night = new(Quaternion.CreateFromYawPitchRoll(0.3f, -0.7f, 0.2f), 6, 1.5f);

    [TestMethod]
    public void BandEdgesAreDayAndFullNight()
    {
        var twilight = CelestialTwilight.Astronomical;
        Assert.IsTrue(twilight.IsValid);
        foreach (var degrees in new[] { 90f, 10, 0, -6 })
        {
            Assert.IsTrue(twilight.TryGain(Sine(degrees), out var day));
            Assert.AreEqual(0, day, 0.00001f, $"{degrees}°");
        }
        foreach (var degrees in new[] { -18f, -30, -90 })
        {
            Assert.IsTrue(twilight.TryGain(Sine(degrees), out var night));
            Assert.AreEqual(1, night, 0.00001f, $"{degrees}°");
        }
        Assert.IsTrue(twilight.TryGain(Sine(-12), out var middle));
        Assert.AreEqual(0.5f, middle, 0.0001f);
    }

    [TestMethod]
    public void GainIsMonotonicContinuousAndHasNoPopAtEdges()
    {
        var twilight = CelestialTwilight.Astronomical;
        const int steps = 20_000;
        const float step = MathF.PI / steps;
        var previous = 0f;
        var maximumJump = 0f;
        for (var i = 0; i <= steps; i++)
        {
            var elevation = MathF.PI / 2 - i * step;
            Assert.IsTrue(twilight.TryGain(MathF.Sin(elevation), out var gain));
            Assert.IsTrue(gain is >= 0 and <= 1);
            Assert.IsGreaterThanOrEqualTo(previous - 0.000001f, gain, $"Gain decreased at {elevation} rad.");
            maximumJump = MathF.Max(maximumJump, gain - previous);
            previous = gain;
        }
        // Smoothstep peaks at slope 1.5 / band width; anything larger would be a visible pop.
        var band = twilight.VisibleBelowRadians - twilight.FullBelowRadians;
        Assert.IsLessThanOrEqualTo(1.5f * step / band * 1.01f, maximumJump);
        // The first derivative vanishes at both edges: a small step past an edge changes almost nothing.
        var probe = 0.001f;
        Assert.IsTrue(twilight.TryGain(MathF.Sin(twilight.VisibleBelowRadians - probe), out var justBelowDay));
        Assert.IsTrue(twilight.TryGain(MathF.Sin(twilight.FullBelowRadians + probe), out var justAboveNight));
        Assert.IsLessThan(0.0001f, justBelowDay);
        Assert.IsGreaterThan(0.9999f, justAboveNight);
    }

    [TestMethod]
    public void ApplyPreservesRelativeBrightnessOrientationAndCatalogue()
    {
        var twilight = CelestialTwilight.Astronomical;
        Assert.IsTrue(twilight.TryApply(Night, Sine(-10), out var dusk));
        Assert.IsTrue(twilight.TryGain(Sine(-10), out var gain));
        Assert.IsTrue(gain is > 0 and < 1);
        Assert.AreEqual(Night.StarRadiance * gain, dusk.StarRadiance, 0.000001f);
        Assert.AreEqual(Night.StarRadiance / Night.BackgroundRadiance, dusk.StarRadiance / dusk.BackgroundRadiance, 0.0001f);
        Assert.AreEqual(Night.CelestialToPlanet, dusk.CelestialToPlanet);
        Assert.AreEqual(Night.Catalogue, dusk.Catalogue);
        Assert.IsTrue(twilight.TryApply(Night, 1, out var noon));
        Assert.IsTrue(noon is { StarRadiance: 0, BackgroundRadiance: 0 });
        Assert.AreEqual(Night with { StarRadiance = 0, BackgroundRadiance = 0 }, noon);
        Assert.IsTrue(twilight.TryApply(Night, -1, out var midnight));
        Assert.AreEqual(Night, midnight);
    }

    [TestMethod]
    public void InvalidBandsElevationsAndProfilesFailClosed()
    {
        var twilight = CelestialTwilight.Astronomical;
        foreach (var sine in new[] { float.NaN, float.PositiveInfinity, -1.001f, 1.001f })
        {
            Assert.IsFalse(twilight.TryGain(sine, out var gain));
            Assert.AreEqual(0, gain);
            Assert.IsFalse(twilight.TryApply(Night, sine, out var sky));
            Assert.AreEqual(default, sky);
        }
        Assert.IsTrue(twilight.TryGain(1.00005f, out _), "Rounding just past the unit range is clamped.");
        foreach (var band in new CelestialTwilight[] { default, new(-0.3f, -0.1f), new(float.NaN, -0.3f),
                     new(0, float.NegativeInfinity), new(2, -0.3f), new(-0.1f, -2) })
        {
            Assert.IsFalse(band.IsValid, band.ToString());
            Assert.IsFalse(band.TryGain(0, out _));
        }
        Assert.IsFalse(twilight.TryApply(Night with { StarRadiance = 17 }, -1, out _));
        Assert.IsFalse(twilight.TryApply(Night with { CelestialToPlanet = default }, -1, out _));
    }

    [TestMethod]
    public void EvaluationDoesNotAllocate()
    {
        var twilight = CelestialTwilight.Astronomical;
        _ = twilight.TryApply(Night, -0.1f, out _);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var sum = 0f;
        for (var i = 0; i < 10_000; i++)
            if (twilight.TryApply(Night, i / 5_000f - 1, out var sky))
                sum += sky.StarRadiance;
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.IsGreaterThan(0, sum);
    }

    private static float Sine(float degrees) => MathF.Sin(degrees * (MathF.PI / 180));
}
