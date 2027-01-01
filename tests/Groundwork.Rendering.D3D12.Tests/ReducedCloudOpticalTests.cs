using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static RenderSky WithReducedClouds(RenderSky sky) =>
        sky with { Optical = sky.Optical!.Value with { Quality = RenderOpticalQuality.ReducedClouds } };

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputReducedCloudsHoldTheFullResolutionImage()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, sceneColor: PlainSceneOutput);
        // At least one texel row and column covers less than four pixels.
        await run.Resize(577, 386);
        run.CaptureOpticalTiles = true;
        var baseline = (await run.Draw(run.Camera())).Pixels;
        var skies = new[] { VolumeCloudSky(), VolumeCloudSky() with { Aurora = VolumeAuroraNativeRun.Sky().Aurora } };
        string[] names = ["clouds", "aurora-clouds"];
        for (var index = 0; index < skies.Length; index++)
        {
            var full = await run.Draw(run.Camera() with { Sky = skies[index] });
            var reduced = await run.Draw(run.Camera() with { Sky = WithReducedClouds(skies[index]) });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, reduced.Snapshot.OpticalStatus,
                $"{names[index]} refused: {reduced.Snapshot.VolumeOpticalReason}.");
            Assert.IsTrue(reduced.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            Assert.AreEqual(1, run.Executions[reduced.Sequence]);
            var words = run.OpticalTileWords[reduced.Sequence];
            AssertReducedClouds(names[index], full.Pixels, reduced.Pixels, (x, y) => baseline.DepthAt(x, y) < 1 ||
                VolumeSeamWeight(words, baseline.Width, baseline.Height, x, y) == 0);
            SaveVolumeSeamEvidence(full.Pixels, reduced.Pixels, "reduced-" + names[index]);
            AssertVolumeAuroraSame(reduced.Pixels, (await run.Draw(run.Camera() with { Sky = WithReducedClouds(skies[index]) })).Pixels);
            if (index == 0)
                AssertReducedCloudBytes(full.Snapshot, reduced.Snapshot);
        }

        // Without clouds the profile is the unchanged full-resolution route.
        var aurora = VolumeAuroraNativeRun.Sky();
        AssertVolumeAuroraSame((await run.Draw(run.Camera() with { Sky = aurora })).Pixels,
            (await run.Draw(run.Camera() with { Sky = WithReducedClouds(aurora) })).Pixels);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputReducedCloudsKeepOpaqueForegroundAndFog()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(577, 386);
        // Level enough to see the horizon and terrain edges against the sky.
        var camera = run.NaturalCamera(rise: .1f);
        var sky = run.NaturalSky(rise: .1f) with
        {
            Clouds = VolumeCloudSky().Clouds, GroundFog = VisibleGroundFog,
            Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
        };
        var full = await run.Draw(camera with { Sky = sky });
        var reduced = await run.Draw(camera with { Sky = WithReducedClouds(sky) });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, full.Snapshot.OpticalStatus,
            $"Refused: {full.Snapshot.VolumeOpticalReason}.");
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, reduced.Snapshot.OpticalStatus,
            $"Refused: {reduced.Snapshot.VolumeOpticalReason}.");
        SaveVolumeSeamEvidence(full.Pixels, reduced.Pixels, "reduced-foreground");
        AssertReducedClouds("foreground", full.Pixels, reduced.Pixels, (x, y) => full.Pixels.DepthAt(x, y) < 1);
        AssertReducedCloudBytes(full.Snapshot, reduced.Snapshot);
    }

    /// <summary>Terrain below the clouds takes few samples through air. They must show what all samples show.</summary>
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputReducedCloudsKeepTheAirInFrontOfTerrain()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(577, 386);
        var camera = run.NaturalCamera(rise: .1f);
        var natural = run.NaturalSky(rise: .1f);
        var up = Vector3.Normalize(natural.EyeMeters);
        var side = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitZ));
        foreach (var height in new[] { .8f, .25f, .05f, -.11f, -.5f })
        {
            var sun = Vector3.Normalize(up * height + side * MathF.Sqrt(1 - height * height));
            var sky = natural with
            {
                Aurora = null, GroundFog = null, SunDirection = sun, Clouds = VolumeCloudSky().Clouds,
                CloudLighting = new CloudIllumination(sun, new(8), new(.2f, .3f, .4f), .9f, 64, 4),
                Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
            };
            var full = await run.Draw(camera with { Sky = sky });
            var reduced = await run.Draw(camera with { Sky = WithReducedClouds(sky) });
            foreach (var frame in new[] { full, reduced })
                Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, frame.Snapshot.OpticalStatus,
                    $"Refused: {frame.Snapshot.VolumeOpticalReason}.");
            int opaque = 0, changed = 0, highest = 0;
            for (var y = 0; y < full.Pixels.Height; y++)
            for (var x = 0; x < full.Pixels.Width; x++)
            {
                Assert.AreEqual(full.Pixels.DepthAt(x, y), reduced.Pixels.DepthAt(x, y));
                if (full.Pixels.DepthAt(x, y) == 1) continue;
                opaque++;
                var expected = full.Pixels.ColorAt(x, y);
                var actual = reduced.Pixels.ColorAt(x, y);
                var error = 0;
                for (var channel = 0; channel < 3; channel++)
                    error = Math.Max(error, Math.Abs(expected[channel] - actual[channel]));
                if (error > 0) changed++;
                highest = Math.Max(highest, error);
            }
            Console.WriteLine($"REDUCED AIR sun={height}: opaque={opaque}; changed={changed}; max={highest}");
            Assert.IsGreaterThan(0, opaque);
            Assert.IsLessThanOrEqualTo(1, highest, $"The air in front of terrain changed with the sun at {height}.");
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputReducedCloudFailureKeepsFullResolution()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, foregroundPreview: true, sceneColor: PlainSceneOutput);
        foreach (var sky in new[] { VolumeCloudSky(), WorldForegroundSky() })
        {
            var attempts = 0;
            run.Gpu.ReducedCloudFailureForTests = () =>
            {
                Interlocked.Increment(ref attempts);
                return unchecked((int)0x80070057);
            };
            var full = await run.Draw(run.Camera() with { Sky = sky });
            Assert.AreEqual(0, attempts, "The full-resolution profile must not prepare the reduced route.");
            var failed = await run.Draw(run.Camera() with { Sky = WithReducedClouds(sky) });
            Assert.AreEqual(1, attempts);
            Assert.AreEqual(full.Snapshot.OpticalStatus, failed.Snapshot.OpticalStatus);
            Assert.AreEqual(1, run.Executions[failed.Sequence]);
            AssertVolumeAuroraSame(full.Pixels, failed.Pixels);
            run.Gpu.ReducedCloudFailureForTests = null;
            var ready = await run.Draw(run.Camera() with { Sky = WithReducedClouds(sky) });
            Assert.AreEqual(full.Snapshot.OpticalStatus, ready.Snapshot.OpticalStatus);
            Assert.IsTrue(Enumerable.Range(0, full.Pixels.Width * full.Pixels.Height).Any(index =>
                !full.Pixels.ColorAt(index % full.Pixels.Width, index / full.Pixels.Width).SequenceEqual(
                    ready.Pixels.ColorAt(index % full.Pixels.Width, index / full.Pixels.Width))), "The reduced route must draw after a retry.");
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraReducedCloudsWithoutSceneOutputUseFullResolution()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        var full = await run.Draw(run.Camera() with { Sky = VolumeCloudSky() });
        var reduced = await run.Draw(run.Camera() with { Sky = WithReducedClouds(VolumeCloudSky()) });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, reduced.Snapshot.OpticalStatus);
        AssertVolumeAuroraSame(full.Pixels, reduced.Pixels);
        Assert.AreEqual(full.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes,
            reduced.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes);
    }

    /// <summary>The limits of issue 191, in steps of the displayed 8-bit image: mean 0.5, 99.9th percentile 4.</summary>
    private static void AssertReducedClouds(string name, OffscreenFrame full, OffscreenFrame reduced, Func<int, int, bool> mustMatch)
    {
        var histogram = new long[256];
        long total = 0, sum = 0, kept = 0;
        for (var y = 0; y < full.Height; y++)
        for (var x = 0; x < full.Width; x++)
        {
            Assert.AreEqual(full.DepthAt(x, y), reduced.DepthAt(x, y));
            var expected = full.ColorAt(x, y);
            var actual = reduced.ColorAt(x, y);
            if (mustMatch(x, y))
            {
                kept++;
                Assert.IsTrue(expected.SequenceEqual(actual), $"{name} changed a pixel without reduced clouds at {x},{y}.");
                continue;
            }
            for (var channel = 0; channel < 3; channel++)
            {
                var error = Math.Abs(expected[channel] - actual[channel]);
                histogram[error]++;
                sum += error;
                total++;
            }
        }
        Assert.IsGreaterThan(0L, kept);
        Assert.IsGreaterThan(0L, total);
        long above = 0;
        var percentile = 255;
        while (percentile > 0 && (above += histogram[percentile]) * 1000 <= total) percentile--;
        var mean = (double)sum / total;
        Console.WriteLine($"REDUCED CLOUDS {name}: {full.Width}x{full.Height}; mean={mean:0.000}; p99.9={percentile}; " +
            $"max={Array.FindLastIndex(histogram, count => count > 0)}; values={total}; kept={kept}");
        Assert.IsGreaterThan(0L, sum, "The reduced route must draw.");
        Assert.IsLessThanOrEqualTo(0.5, mean);
        Assert.IsLessThanOrEqualTo(4, percentile);
    }

    private static void AssertReducedCloudBytes(D3D12ResourceSnapshot full, D3D12ResourceSnapshot reduced)
    {
        var added = reduced.GetBalance(D3D12ResourceOwner.Optical).LiveBytes - full.GetBalance(D3D12ResourceOwner.Optical).LiveBytes;
        Assert.IsGreaterThan(0UL, added);
        Assert.IsLessThanOrEqualTo(GpuDevice.ReducedCloudMaximumAlignedBytes, added);
    }
}
