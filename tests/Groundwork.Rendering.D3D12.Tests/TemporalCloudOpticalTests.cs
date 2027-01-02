using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static RenderSky WithTemporalClouds(RenderSky sky) =>
        sky with { Optical = sky.Optical!.Value with { Quality = RenderOpticalQuality.TemporalCloudLayers } };

    private static RenderSky LayeredForegroundSky(RenderSky natural) => natural with
    {
        CloudLayers = BrokenLayers, GroundFog = VisibleGroundFog,
        CloudLighting = new CloudIllumination(natural.SunDirection, Vector3.Zero, new(.2f, .3f, .4f), .9f, 64, 4),
        Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
    };

    // WARP compiles a pipeline at its first draw. The sky route shares the trace and resolve passes, so this frame compiles
    // them and the first temporal foreground frame has only its composite left. The frame leaves a history behind.
    private static async Task CompileTemporalCloudPasses(VolumeAuroraNativeRun run, VolumeCamera camera)
    {
        var sky = camera.Sky!.Value;
        var passes = await run.Draw(camera with
        {
            Sky = WithTemporalClouds(sky with { GroundFog = null, Optical = sky.Optical!.Value with { VolumeForeground = false } }),
        });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, passes.Snapshot.OpticalStatus, $"Refused: {passes.Snapshot.VolumeOpticalReason}.");
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputTemporalCloudsReachTheFullImageInAStillView()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        // The last block of two by two is incomplete in both directions.
        await run.Resize(321, 215);
        var camera = run.NaturalCamera(rise: .1f);
        var sky = LayeredForegroundSky(run.NaturalSky(rise: .1f));
        var full = await run.Draw(camera with { Sky = sky });
        await CompileTemporalCloudPasses(run, camera with { Sky = sky });
        await run.Draw(camera with { Sky = sky });
        var first = await run.Draw(camera with { Sky = WithTemporalClouds(sky) });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, first.Snapshot.OpticalStatus, $"Refused: {first.Snapshot.VolumeOpticalReason}.");
        Assert.AreEqual(1, run.Executions[first.Sequence]);
        Assert.IsFalse(run.Gpu.TemporalCloudHistoryUsedForTests, "A frame without the route must end the history.");
        var added = first.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes - full.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes;
        Assert.IsGreaterThan(0UL, added);
        Assert.IsLessThanOrEqualTo(GpuDevice.TemporalCloudMaximumAlignedBytes, added);

        var settled = first;
        for (var frame = 0; frame < 4; frame++)
        {
            settled = await run.Draw(camera with { Sky = WithTemporalClouds(sky) });
            Assert.IsTrue(run.Gpu.TemporalCloudHistoryUsedForTests);
        }
        SaveVolumeSeamEvidence(first.Pixels, settled.Pixels, "temporal-clouds-still");
        var soft = CompareTemporalClouds("first", full.Pixels, first.Pixels);
        var exact = CompareTemporalClouds("settled", full.Pixels, settled.Pixels);
        Assert.IsGreaterThan(exact.Mean, soft.Mean, "The first frame knows a quarter of the pixels.");
        Assert.IsLessThanOrEqualTo(.1, exact.Mean);
        Assert.IsLessThanOrEqualTo(4, exact.Percentile);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputTemporalCloudsFollowTheCameraAndDropACut()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await CompileTemporalCloudPasses(run, Camera(0));
        await run.Draw(Camera(0, temporal: false));
        var first = (Mean: 0.0, Percentile: 0);
        for (var frame = 0; frame < 6; frame++)
        {
            var moved = await run.Draw(Camera(frame));
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, moved.Snapshot.OpticalStatus);
            Assert.AreEqual(frame > 0, run.Gpu.TemporalCloudHistoryUsedForTests);
            if (frame is not (0 or 5)) continue;
            var full = await run.Draw(Camera(frame, temporal: false));
            var error = CompareTemporalClouds($"moving {frame}", full.Pixels, moved.Pixels);
            if (frame == 0)
            {
                first = error;
                // The comparison ended the history. Start it again.
                await run.Draw(Camera(frame));
            }
            else Assert.IsLessThan(first.Mean, error.Mean, "History must improve a slowly turning view.");
        }

        await run.Draw(Camera(6));
        var west = await run.Draw(run.NaturalCamera(west: true, rise: .1f) with
            { Sky = WithTemporalClouds(LayeredForegroundSky(run.NaturalSky(west: true, rise: .1f))) });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, west.Snapshot.OpticalStatus);
        Assert.IsFalse(run.Gpu.TemporalCloudHistoryUsedForTests, "A cut must not show the last view.");

        VolumeCamera Camera(int frame, bool temporal = true)
        {
            var rise = .1f + .0005f * frame;
            var sky = LayeredForegroundSky(run.NaturalSky(rise: rise));
            return run.NaturalCamera(rise: rise) with { Sky = temporal ? WithTemporalClouds(sky) : sky };
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputTemporalCloudFailureKeepsFullResolution()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, sceneColor: PlainSceneOutput);
        var plain = VolumeCloudSky() with { Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true } };
        var sky = WithCloudLayers(plain, BrokenLayers);
        var attempts = 0;
        run.Gpu.TemporalCloudFailureForTests = () =>
        {
            Interlocked.Increment(ref attempts);
            return unchecked((int)0x80070057);
        };
        var full = await run.Draw(run.Camera() with { Sky = sky });
        Assert.AreEqual(0, attempts, "The full-resolution profile must not prepare the temporal route.");
        var failed = await run.Draw(run.Camera() with { Sky = WithTemporalClouds(sky) });
        Assert.AreEqual(1, attempts);
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, failed.Snapshot.OpticalStatus);
        Assert.AreEqual(1, run.Executions[failed.Sequence]);
        AssertVolumeAuroraSame(full.Pixels, failed.Pixels);
        Assert.AreEqual(full.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes,
            failed.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes);
        run.Gpu.TemporalCloudFailureForTests = null;

        for (var frame = 0; frame < 5; frame++)
        {
            var ready = await run.Draw(run.Camera() with { Sky = WithTemporalClouds(sky) });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, ready.Snapshot.OpticalStatus);
            Assert.AreEqual(frame > 0, run.Gpu.TemporalCloudHistoryUsedForTests);
            if (frame < 4) continue;
            var error = CompareTemporalClouds("sky", full.Pixels, ready.Pixels);
            Assert.IsLessThanOrEqualTo(.1, error.Mean);
            Assert.IsLessThanOrEqualTo(4, error.Percentile);
        }

        // The level serves layers only.
        AssertVolumeAuroraSame((await run.Draw(run.Camera() with { Sky = plain })).Pixels,
            (await run.Draw(run.Camera() with { Sky = WithTemporalClouds(plain) })).Pixels);
    }

    /// <summary>Difference in steps of the displayed 8-bit image. Depth must be the same.</summary>
    private static (double Mean, int Percentile) CompareTemporalClouds(string name, OffscreenFrame full, OffscreenFrame actual,
        bool groundOnly = false)
    {
        var histogram = new long[256];
        long total = 0, sum = 0;
        for (var y = 0; y < full.Height; y++)
        for (var x = 0; x < full.Width; x++)
        {
            Assert.AreEqual(full.DepthAt(x, y), actual.DepthAt(x, y));
            if (groundOnly && full.DepthAt(x, y) == 1) continue;
            for (var channel = 0; channel < 3; channel++)
            {
                var error = Math.Abs(full.ColorAt(x, y)[channel] - actual.ColorAt(x, y)[channel]);
                histogram[error]++;
                sum += error;
                total++;
            }
        }
        long above = 0;
        var percentile = 255;
        while (percentile > 0 && (above += histogram[percentile]) * 1000 <= total) percentile--;
        var mean = (double)sum / total;
        Console.WriteLine($"TEMPORAL CLOUDS {name}: {full.Width}x{full.Height}; mean={mean:0.000}; p99.9={percentile}; " +
            $"max={Array.FindLastIndex(histogram, count => count > 0)}");
        return (mean, percentile);
    }
}
