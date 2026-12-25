using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraForegroundPrefixPlanesRefineActualFineBoundary()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, naturalProfile: true,
            foregroundPreview: true, naturalWidth: 4,
            naturalSelectionCenter: new(16, 4136.744680851064, 16));
        run.CaptureOpticalTiles = true;
        // At 45 degrees every ray leaves the drawn terrain inside the fine box. This lower view
        // still crosses the box edge, so certified, blended and refused pixels are all present.
        const float rise = .6f;
        var camera = run.NaturalCamera(rise: rise);
        var sky = run.NaturalSky(rise: rise) with { Aurora = null, Clouds = VolumeCloudSky().Clouds };
        sky = sky with { Optical = sky.Optical!.Value with { VolumeForeground = true } };
        var baseline = await run.Draw(camera with { Sky = sky with { Optical = null, Clouds = null } });
        var actual = await run.Draw(camera with { Sky = sky });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, actual.Snapshot.OpticalStatus);
        var planes = run.OpticalPrefixPlanes[actual.Sequence];
        Assert.IsTrue(planes.IsValid, "This real fine-prefix fixture must exercise the supplementary certificate.");
        var words = run.OpticalTileWords[actual.Sequence];
        var rays = run.OpticalRays[actual.Sequence];
        int refined = 0, refinedChanged = 0, fallback = 0, fractional = 0;
        for (int y = 0; y < actual.Pixels.Height; y++)
        for (int x = 0; x < actual.Pixels.Width; x++)
        {
            Assert.AreEqual(baseline.Pixels.DepthAt(x, y), actual.Pixels.DepthAt(x, y),
                "Optical prefix refinement must never write or reinterpret opaque depth.");
            if (actual.Pixels.DepthAt(x, y) != 1) continue;
            double oldWeight = VolumeSeamWeight(words, actual.Pixels.Width, actual.Pixels.Height, x, y);
            float supplementary = PrefixPlaneWeight(planes, rays, actual.Pixels.Width, actual.Pixels.Height, x, y);
            double weight = Math.Max(oldWeight, supplementary);
            bool same = baseline.Pixels.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y));
            if (weight == 0)
            {
                fallback++;
                Assert.IsTrue(same, $"Uncertified clear pixel changed at({x},{y}).");
            }
            if (oldWeight == 0 && supplementary > 0)
            {
                refined++;
                if (!same) refinedChanged++;
            }
            if (weight is > 0 and < 1)
            {
                fractional++;
                for (int c = 0; c < 4; c++)
                {
                    double legacy = baseline.Pixels.ColorAt(x, y)[c];
                    double value = actual.Pixels.ColorAt(x, y)[c];
                    Assert.IsTrue(value >= (1 - weight) * legacy - .502 &&
                        value <= (1 - weight) * legacy + weight * 255 + .502,
                        $"Prefix transition exceeded convex byte bounds at({x},{y}) channel{c}.");
                }
            }
        }
        Console.WriteLine($"PREFIX NATIVE refined={refined}; changed={refinedChanged}; fallback={fallback}; fractional={fractional}");
        Assert.IsGreaterThan(0, refined);
        Assert.IsGreaterThan(0, refinedChanged);
        Assert.IsGreaterThan(0, fallback);
        Assert.IsGreaterThan(0, fractional);
        SaveVolumeSeamEvidence(baseline.Pixels, actual.Pixels, "foreground-prefix-planes");
        var paused = await run.Draw(camera with { Sky = sky });
        AssertVolumeAuroraSame(actual.Pixels, paused.Pixels);
        Assert.AreEqual(planes, run.OpticalPrefixPlanes[paused.Sequence]);
    }

    // Independent replay of the small native expression; the CPU producer's
    // coverage predicate is deliberately not called by this pixel oracle.
    private static float PrefixPlaneWeight(OpticalRasterPrefixPlanes planes, OpticalRasterRays rays,
        int width, int height, int x, int y)
    {
        Span<Vector4> values = stackalloc Vector4[6] {
            planes.UpperX, planes.LowerX, planes.UpperY, planes.LowerY, planes.UpperZ, planes.LowerZ };
        float sx = (x + .5f) * rays.ScreenScale.X + rays.ScreenBias.X;
        float sy = (y + .5f) * rays.ScreenScale.Y + rays.ScreenBias.Y;
        int radius = Math.Min(16, (Math.Min(width / 32, height / 18) - 1) / 2);
        float weight = 1;
        foreach (var plane in values)
        {
            float value = (plane.X * sx + plane.Y * sy) + plane.Z;
            if (!float.IsFinite(value) || !(plane.W > 0) || !(value > plane.W)) return 0;
            float gradient = MathF.Abs(plane.X * rays.ScreenScale.X) + MathF.Abs(plane.Y * rays.ScreenScale.Y);
            if (gradient > 0 && radius > 0)
            {
                float t = Math.Clamp((value - plane.W) / gradient / radius, 0, 1);
                weight = Math.Min(weight, t * t * (3 - 2 * t));
            }
        }
        return weight;
    }
}
