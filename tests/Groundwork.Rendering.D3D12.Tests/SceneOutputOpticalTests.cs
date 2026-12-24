using System.Numerics;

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
            linear.OpticalTileWords[fog.Sequence], opaqueMediaAllowed: true);
        Assert.IsGreaterThan(0, changed.Opaque);
        SaveVolumeSeamEvidence(display, fog.Pixels, "scene-output-ground-fog");
    }

    /// <summary>
    /// Compares the linear route with its own media-free baseline and with the display route.
    /// Pixels at full weight must hold the same radiance: undo the display mapping, then encode once.
    /// </summary>
    private static (int Sky, int Opaque) CompareSceneOutputMedia(string name, OffscreenFrame baseline, OffscreenFrame display,
        OffscreenFrame actual, uint[] words, bool opaqueMediaAllowed)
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
                kept++;
                Assert.IsTrue(same, $"{name} changed unproved sky pixel {x},{y}.");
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
