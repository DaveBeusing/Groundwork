using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    // The edge filter mixes neighbours. Exact comparisons need the plain encode.
    private static readonly D3D12SceneColorOutput PlainSceneOutput = new(1, SmoothEdges: false);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputDrawsAuroraAndCloudsBeforeTheEncode()
    {
        var skies = new[] { VolumeAuroraNativeRun.Sky(), VolumeCloudSky(),
            VolumeCloudSky() with { Aurora = VolumeAuroraNativeRun.Sky().Aurora } };
        string[] names = ["aurora", "clouds", "aurora-clouds"];
        var display = new OffscreenFrame[skies.Length];
        // A D3D12 device is a singleton per adapter. Close the display route before the linear one opens.
        await using (var run = await VolumeAuroraNativeRun.Start(true))
        {
            for (var index = 0; index < skies.Length; index++)
                display[index] = (await run.Draw(run.Camera() with { Sky = skies[index] })).Pixels;
        }

        await using var linear = await VolumeAuroraNativeRun.Start(true, sceneColor: PlainSceneOutput);
        linear.CaptureOpticalTiles = true;
        var baseline = linear.FirstPixels;
        for (var index = 0; index < skies.Length; index++)
        {
            var camera = linear.Camera() with { Sky = skies[index] };
            var actual = await linear.Draw(camera);
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, actual.Snapshot.OpticalStatus,
                $"{names[index]} refused: {actual.Snapshot.VolumeOpticalReason}.");
            Assert.IsTrue(actual.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            Assert.IsTrue(actual.Snapshot.TryGetPass(GpuPassPlan.SceneOutput, out _));
            Assert.IsLessThanOrEqualTo(65536UL, actual.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes,
                "The linear target must not need a second color.");
            var changed = CompareSceneOutputMedia(names[index], baseline, display[index], actual.Pixels,
                linear.OpticalTileWords[actual.Sequence], opaqueMediaAllowed: false);
            Assert.IsGreaterThan(0, changed.Sky);
            SaveVolumeSeamEvidence(display[index], actual.Pixels, "scene-output-" + names[index]);
            AssertVolumeAuroraSame(actual.Pixels, (await linear.Draw(camera)).Pixels);
        }

        linear.RejectNextOpticalRecording = true;
        var rejected = await linear.Draw(linear.Camera() with { Sky = VolumeCloudSky() });
        Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, rejected.Snapshot.OpticalStatus);
        AssertVolumeAuroraSame(baseline, rejected.Pixels);
        Assert.AreEqual(1, linear.Executions[rejected.Sequence]);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputDrawsForegroundCloudsAcrossResize()
    {
        OffscreenFrame display;
        await using (var run = await VolumeAuroraNativeRun.Start(true, foregroundPreview: true))
        {
            await run.Resize(337, 220);
            display = (await run.Draw(run.Camera() with { Sky = WorldForegroundSky() })).Pixels;
        }

        await using var linear = await VolumeAuroraNativeRun.Start(true, foregroundPreview: true, sceneColor: PlainSceneOutput);
        linear.CaptureOpticalTiles = true;
        // Draw at the first extent, so the resize must replace the retained targets.
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground,
            (await linear.Draw(linear.Camera() with { Sky = WorldForegroundSky() })).Snapshot.OpticalStatus);
        await linear.Resize(337, 220);
        var baseline = (await linear.Draw(linear.Camera())).Pixels;
        var actual = await linear.Draw(linear.Camera() with { Sky = WorldForegroundSky() });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, actual.Snapshot.OpticalStatus,
            $"Foreground refused: {actual.Snapshot.VolumeOpticalReason}.");
        var changed = CompareSceneOutputMedia("foreground-clouds", baseline, display, actual.Pixels,
            linear.OpticalTileWords[actual.Sequence], opaqueMediaAllowed: true);
        Assert.IsGreaterThan(0, changed.Sky);
        Assert.IsGreaterThan(0, changed.Opaque);
        SaveVolumeSeamEvidence(display, actual.Pixels, "scene-output-foreground-clouds");
        linear.RejectNextOpticalRecording = true;
        var rejected = await linear.Draw(linear.Camera() with { Sky = WorldForegroundSky() });
        AssertVolumeAuroraSame(baseline, rejected.Pixels);
    }

    // The globe of a flight needs the foreground pipeline in its first image. The ground must have compiled it before.
    // The ground can draw reduced clouds although the globe draws them at full resolution.
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task WarpVolumeAuroraSceneOutputSkyFramePreparesTheForegroundPipelineForTheSession(bool dormantAurora, bool reducedClouds)
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, foregroundPreview: true, sceneColor: PlainSceneOutput);
        Assert.IsTrue(VolumeForegroundPipelineIsAbsent(run.Gpu));
        var active = VolumeAuroraNativeRun.Sky();
        var request = dormantAurora ? active with { Aurora = active.Aurora!.Value with { Activity = 0 } } : VolumeCloudSky();
        if (reducedClouds) request = WithReducedClouds(request);
        var sky = await run.Draw(run.Camera() with { Sky = request });
        Assert.AreEqual(dormantAurora ? D3D12OpticalStatus.Disabled : D3D12OpticalStatus.ReadyRasterSky, sky.Snapshot.OpticalStatus,
            $"Sky refused: {sky.Snapshot.VolumeOpticalReason}.");
        Assert.IsFalse(VolumeForegroundPipelineIsAbsent(run.Gpu));
    }

    private static unsafe bool VolumeForegroundPipelineIsAbsent(GpuDevice gpu) =>
        System.Reflection.Pointer.Unbox(typeof(GpuDevice).GetField("_volumeForegroundOpticalPipeline",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(gpu)!) == null;

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputDrawsGroundFogOverTerrain()
    {
        OffscreenFrame display;
        await using (var run = await StartGroundFogRun())
        {
            var (camera, sky) = GroundFogView(run);
            display = (await run.Draw(camera with { Sky = sky with { GroundFog = VisibleGroundFog } })).Pixels;
        }

        await using var linear = await StartGroundFogRun(PlainSceneOutput);
        linear.CaptureOpticalTiles = true;
        var (view, clearSky) = GroundFogView(linear);
        var clear = await linear.Draw(view with { Sky = clearSky });
        var fog = await linear.Draw(view with { Sky = clearSky with { GroundFog = VisibleGroundFog } });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, fog.Snapshot.OpticalStatus,
            $"Ground fog refused: {fog.Snapshot.VolumeOpticalReason}.");
        var changed = CompareSceneOutputMedia("ground-fog", clear.Pixels, display, fog.Pixels,
            linear.OpticalTileWords[fog.Sequence], opaqueMediaAllowed: true, fogBeforeUnprovedSky: true);
        Assert.IsGreaterThan(0, changed.Opaque);
        SaveVolumeSeamEvidence(display, fog.Pixels, "scene-output-ground-fog");
    }

    // Close to the horizon neither the sky proof nor the opaque proof holds. The fog is still known there.
    // Without it, the fog ends in a clear band between the near ground and the sky.
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeGroundFogSceneOutputCoversPixelsWithoutOtherMedia()
    {
        var footprint = new NorthGroundFogFootprint(-4.875 / 1024, 13.125 / 1024, -4.875 / 1024, 13.125 / 1024, 4112);
        await using var run = await VolumeAuroraNativeRun.Start(true, naturalProfile: true, foregroundPreview: true,
            naturalWidth: 4, naturalSelectionCenter: new(16, 4136.744680851064, 16), preparedGroundFog: footprint,
            sceneColor: PlainSceneOutput);
        var camera = run.NaturalCamera(rise: .1f);
        var sky = run.NaturalSky(rise: .1f) with
        {
            Aurora = null, Clouds = VolumeCloudSky().Clouds,
            Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
        };
        var plain = (await run.Draw(camera)).Pixels;
        var clear = await run.Draw(camera with { Sky = sky });
        var fog = await run.Draw(camera with { Sky = sky with { GroundFog = VisibleGroundFog } });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, clear.Snapshot.OpticalStatus,
            $"Refused: {clear.Snapshot.VolumeOpticalReason}.");
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, fog.Snapshot.OpticalStatus,
            $"Refused: {fog.Snapshot.VolumeOpticalReason}.");
        int unproved = 0, covered = 0, changed = 0;
        for (int y = 0; y < plain.Height; y++)
        for (int x = 0; x < plain.Width; x++)
        {
            bool foggy = !clear.Pixels.ColorAt(x, y).SequenceEqual(fog.Pixels.ColorAt(x, y));
            if (foggy) changed++;
            // The clouds and the atmosphere left this pixel alone, so it has no proof for them.
            if (!plain.ColorAt(x, y).SequenceEqual(clear.Pixels.ColorAt(x, y))) continue;
            unproved++;
            if (foggy) covered++;
        }
        Console.WriteLine($"Ground fog changed {changed} pixels, {covered} of {unproved} without a proof for other media.");
        SaveVolumeSeamEvidence(clear.Pixels, fog.Pixels, "scene-output-ground-fog-horizon");
        Assert.IsGreaterThan(0, unproved, "The view must contain pixels without a proof.");
        Assert.IsGreaterThan(unproved / 2, covered, "Fog must reach the pixels that keep their scene color otherwise.");
    }

    /// <summary>
    /// Compares the linear route with its own media-free baseline and with the display route.
    /// Pixels at full weight must hold the same radiance: undo the display mapping, then encode once.
    /// </summary>
    private static (int Sky, int Opaque) CompareSceneOutputMedia(string name, OffscreenFrame baseline, OffscreenFrame display,
        OffscreenFrame actual, uint[] words, bool opaqueMediaAllowed, bool fogBeforeUnprovedSky = false)
    {
        int width = actual.Width, height = actual.Height;
        Assert.AreEqual(display.Width, width);
        Assert.AreEqual(display.Height, height);
        int sky = 0, opaque = 0, kept = 0, matched = 0, opaqueMatched = 0, opaqueCompared = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var depth = actual.DepthAt(x, y);
            Assert.AreEqual(baseline.DepthAt(x, y), depth);
            Assert.AreEqual(display.DepthAt(x, y), depth);
            Assert.AreEqual(baseline.ColorAt(x, y)[3], actual.ColorAt(x, y)[3], $"{name} changed alpha at {x},{y}.");
            var same = baseline.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y));
            if (depth < 1)
            {
                if (!opaqueMediaAllowed)
                    Assert.IsTrue(same, $"{name} changed opaque pixel {x},{y}.");
                if (same)
                    continue;
                opaque++;
                // The foreground support fade is not observable here, so count instead of requiring each pixel.
                if (!IsBelowShoulder(x, y))
                    continue;
                opaqueCompared++;
                if (HoldsDisplayRadiance(x, y))
                    opaqueMatched++;
                continue;
            }
            var weight = VolumeSeamWeight(words, width, height, x, y);
            if (weight == 0)
            {
                if (same) kept++;
                Assert.IsTrue(same || fogBeforeUnprovedSky, $"{name} changed unproved sky pixel {x},{y}.");
                continue;
            }
            if (!same)
                sky++;
            if (weight < 1 || !IsBelowShoulder(x, y))
                continue;
            Assert.IsTrue(HoldsDisplayRadiance(x, y), $"{name} radiance differs at {x},{y}: display " +
                $"{string.Join(',', display.ColorAt(x, y).ToArray())}, linear {string.Join(',', actual.ColorAt(x, y).ToArray())}.");
            matched++;
        }
        Console.WriteLine($"SCENE OUTPUT MEDIA {name}: {width}x{height}; sky={sky}; opaque={opaque}; kept={kept}; " +
            $"matched={matched}; opaqueMatched={opaqueMatched}/{opaqueCompared}");
        Assert.IsGreaterThan(0, matched + opaqueMatched, "Compare at least some radiance with the display route.");
        Assert.IsGreaterThanOrEqualTo(opaqueCompared, 2 * opaqueMatched, "Most foreground pixels have full support.");
        return (sky, opaque);

        // 0.8 linear is display value 113. Below it every channel is independent of the shoulder.
        bool IsBelowShoulder(int x, int y)
        {
            var source = display.ColorAt(x, y);
            return Math.Max(source[0], Math.Max(source[1], source[2])) <= 110;
        }

        bool HoldsDisplayRadiance(int x, int y)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                float source = display.ColorAt(x, y)[channel], value = actual.ColorAt(x, y)[channel];
                if (value < Encode(source - 0.6f) - 1 || value > Encode(source + 0.6f) + 1)
                    return false;
            }
            return true;
        }

        static float Encode(float source) =>
            255 * GpuDevice.EncodeSceneColor(GpuDevice.SceneLinear(new(source / 255)), 1).X;
    }
}
