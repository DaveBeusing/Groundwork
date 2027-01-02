using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly RenderAutoExposure WholeExposure = new(0) { Strength = 1, MinimumStops = -8, MaximumStops = 8 };

    [TestMethod]
    public void WarpSceneOutputImageExposureAdaptsLikeTheReference()
    {
        const int width = 160, height = 96;
        const float gray = 0.03f, startup = 2;
        using var gpu = SceneOutputDevice(new(startup, SmoothEdges: false));
        var image = new ImageEffects.Image(width, height, Enumerable.Repeat(new Vector3(gray), width * height).ToArray());
        ulong sequence = 0;
        var stops = 0f;
        var seconds = 50d;
        RenderAutoExposure? last = null;
        // The first frame starts with the exposure that it measures. Then the limits pull it up, down and free again.
        foreach (var (part, elapsed, frames) in new[]
        {
            (WholeExposure, 0.1, 2), (WholeExposure with { MinimumStops = 3 }, 0.1, 4), (WholeExposure with { MaximumStops = -2 }, 0.1, 6),
            (WholeExposure, 0.1, 30), (WholeExposure with { BiasStops = 2 }, 0, 2),
            (WholeExposure with { BiasStops = 1, Cuts = 1 }, 0, 1), (WholeExposure with { BiasStops = -1, Cuts = 1 }, 0.1, 3),
        })
        for (var frame = 0; frame < frames; frame++)
        {
            var settings = part with { Seconds = seconds += elapsed };
            var constants = ImageExposureConstants.Create(width, height, startup, settings, last);
            last = settings;
            stops = ImageEffects.Adapt(stops, ImageEffects.Measure(ImageEffects.Histogram(image, constants)), constants);
            AssertGray(Render(new() { AutoExposure = settings }), startup * MathF.Pow(2, stops));
        }
        // Without the exposure the history ends, and the next frame takes its own exposure at once.
        AssertGray(Render(null), startup);
        AssertGray(Render(new() { AutoExposure = WholeExposure with { Seconds = seconds, Cuts = 1 } }), 0.18f / gray);
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderImage? effects) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, new(gray, gray, gray, 1)) { Image = effects });

        void AssertGray(OffscreenFrame actual, float exposure)
        {
            var expected = 255 * GpuDevice.EncodeSceneColor(new(gray), exposure).X;
            foreach (var (x, y) in new[] { (0, 0), (80, 48), (159, 95) })
                Assert.AreEqual(expected, actual.ColorAt(x, y)[1], 1.5f, $"frame {sequence} at {x},{y}");
        }
    }

    [TestMethod]
    [DataRow(false, 0.5f)]
    [DataRow(true, 0f)]
    [DataRow(true, 0.5f)]
    public void WarpSceneOutputImageMatchesTheReferenceAcrossResize(bool adapts, float glow)
    {
        var diagnostics = new ResourceDiagnostics();
        var scene = SceneOutputScene() with { Fog = null };
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        Vector3 clear = new(0.02f, 0.05f, 0.01f);
        ulong sequence = 0;
        var stops = 0f;
        // Every level of the glow halves these extents exactly, so the filters of both sides read the same places.
        foreach (var (width, height) in new[] { (160, 96), (96, 64), (160, 96) })
        {
            var plain = Render(null);
            var source = new ImageEffects.Image(width, height, new Vector3[width * height]);
            var exact = new HashSet<Vector3>();
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                // The image has three colors, and the plain output tells which one a pixel shows.
                var color = new[] { clear, new(0.8f), new(0.2f) }.MinBy(candidate =>
                    MathF.Abs(255 * GpuDevice.EncodeSceneColor(candidate, 1).X - plain.ColorAt(x, y)[0]));
                source.Pixels[y * width + x] = color;
                exact.Add(color);
            }
            Assert.HasCount(3, exact);

            // The plain frame before ended the history.
            RenderAutoExposure? last = null;
            for (var frame = 0; frame < 3; frame++)
            {
                var settings = WholeExposure with { BiasStops = frame, Seconds = 0.1 * frame };
                var exposure = 1f;
                if (adapts)
                {
                    var constants = ImageExposureConstants.Create(width, height, 1, settings, last);
                    last = settings;
                    stops = ImageEffects.Adapt(stops, ImageEffects.Measure(ImageEffects.Histogram(source, constants)), constants);
                    exposure = MathF.Pow(2, stops);
                }
                var actual = Render(new() { AutoExposure = adapts ? settings : null, Glow = glow });
                ImageEffects.Image? spread = glow > 0 ? ImageEffects.Glow(source, exposure) : null;
                var changed = 0;
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var expected = 255 * ImageEffects.Display(source, spread, glow, x, y, exposure);
                    for (var channel = 0; channel < 3; channel++)
                        Assert.AreEqual(expected[channel], actual.ColorAt(x, y)[channel], 1.6f, $"{width} frame {frame} at {x},{y} channel {channel}");
                    Assert.AreEqual(plain.DepthAt(x, y), actual.DepthAt(x, y));
                    if (!plain.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y))) changed++;
                }
                Assert.IsGreaterThan(width * height / 4, changed);
            }

            OffscreenFrame Render(RenderImage? effects) =>
                GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, new(clear, 1), scene) { Image = effects });
        }
        Assert.IsTrue(diagnostics.TryRead(out var submitted));
        Assert.AreEqual(adapts, submitted.TryGetPass(GpuPassPlan.ImageExposure, out _));
        Assert.AreEqual(glow > 0, submitted.TryGetPass(GpuPassPlan.ImageGlow, out _));
        Assert.AreEqual(glow > 0 ? 3 : 2, submitted.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);
    }

    [TestMethod]
    public void WarpSceneOutputImageWithoutEffectsIsBitIdentical()
    {
        const int width = 320, height = 180;
        var (region, scene, sky) = SceneOutputLandscape();
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: region,
            twilightPreview: true, sceneColorOutput: new());
        var before = Render(1, null);
        var all = Render(2, new() { AutoExposure = WholeExposure, Glow = 0.2f, Dither = true });
        SaveVolumeSeamEvidence(before, all, "scene-output-image");
        var empty = Render(3, new());
        // The resources of the effects exist now, but this frame does not ask for them.
        var after = Render(4, null);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.IsTrue(before.ColorAt(x, y).SequenceEqual(empty.ColorAt(x, y)), $"{x},{y}");
            Assert.IsTrue(before.ColorAt(x, y).SequenceEqual(after.ColorAt(x, y)), $"{x},{y}");
        }
        CloseFilteringDevice(gpu);

        OffscreenFrame Render(ulong sequence, RenderImage? effects) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(sequence, Vector4.UnitW, scene) { Sky = sky, Image = effects });
    }

    [TestMethod]
    public void WarpSceneOutputImageKeepsTheFixedExposureWithoutItsResources()
    {
        using var gpu = SceneOutputDevice(new(2, SmoothEdges: false));
        var attempts = 0;
        gpu.ImageEffectsFailureForTests = () => { attempts++; return unchecked((int)0x8007000E); };
        for (ulong sequence = 1; sequence <= 2; sequence++)
        {
            var actual = GpuDevice.RenderOffscreen(gpu, 96, 64, new(sequence, new(0.1f, 0.1f, 0.1f, 1))
            { Image = new() { AutoExposure = WholeExposure, Glow = 0.5f, Dither = true } });
            Assert.AreEqual(255 * GpuDevice.EncodeSceneColor(new(0.1f), 2).X, actual.ColorAt(3, 3)[0], 1.01f);
        }
        Assert.AreEqual(1, attempts);
        CloseFilteringDevice(gpu);
    }

    [TestMethod]
    public void WarpSceneOutputImageDitherShowsValuesBetweenTwoSteps()
    {
        const int width = 160, height = 96;
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false));
        ulong sequence = 0;
        foreach (var step in new[] { 0f, 40f, 40.25f, 40.5f, 40.8f })
        {
            var display = step / 255;
            var linear = display <= 0.04045f ? display / 12.92f : MathF.Pow((display + 0.055f) / 1.055f, 2.4f);
            var actual = GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, new(linear, linear, linear, 1))
            { Image = new() { Dither = true } });
            var sum = new double[3];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            for (var channel = 0; channel < 3; channel++)
            {
                Assert.IsLessThanOrEqualTo(1f, MathF.Abs(actual.ColorAt(x, y)[channel] - step));
                sum[channel] += actual.ColorAt(x, y)[channel];
            }
            // The half-float target holds 40 steps of 255 only to about a fiftieth of a step.
            foreach (var total in sum) Assert.AreEqual(step, total / (width * height), step == 0 ? 0 : 0.06, $"step {step}");
        }
        CloseFilteringDevice(gpu);
    }
}
