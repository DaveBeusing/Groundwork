using System.Numerics;
using Groundwork.Core;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void SceneOutputExtentKeepsSmallWindowsAndLimitsLargeOnes()
    {
        Assert.AreEqual((5119, 2053), new D3D12SceneColorOutput().SceneExtent(5119, 2053));
        var limited = new D3D12SceneColorOutput(MaximumScenePixels: 1920 * 1080);
        Assert.IsTrue(limited.IsValid);
        Assert.AreEqual((1920, 1080), limited.SceneExtent(1920, 1080));
        Assert.AreEqual((1280, 1620), limited.SceneExtent(1280, 1620));
        foreach (var (width, height) in new[] { (1921, 1080), (2560, 1440), (3840, 2160), (5119, 2053), (2053, 5119), (16384, 200) })
        {
            var scene = limited.SceneExtent(width, height);
            Assert.IsLessThanOrEqualTo(1920 * 1080, scene.Width * scene.Height);
            Assert.IsGreaterThan(1920 * 1080 * 98 / 100, scene.Width * scene.Height);
            Assert.IsLessThanOrEqualTo(width, scene.Width);
            Assert.IsLessThanOrEqualTo(height, scene.Height);
            Assert.AreEqual((double)width / height, (double)scene.Width / scene.Height, .01 * width / height);
        }
        var narrow = new D3D12SceneColorOutput(MaximumScenePixels: 4096).SceneExtent(16384, 1);
        Assert.AreEqual((4096, 1), narrow);
        foreach (var pixels in new[] { 0, -1, D3D12SceneColorOutput.MinimumScenePixels - 1 })
            Assert.IsFalse(new D3D12SceneColorOutput(MaximumScenePixels: pixels).IsValid);
    }

    [TestMethod]
    public void SceneOutputExtentAllowsWindowsOnUltrawideDisplays()
    {
        Assert.IsTrue(Drawable(5120, 2160));
        Assert.IsTrue(Drawable(8192, 8192));
        Assert.IsFalse(Drawable(8193, 1080));
        Assert.IsFalse(Drawable(1920, 0));

        static bool Drawable(int width, int height) =>
            D3D12Renderer.IsDrawable(new(HostWindowPhase.Open, width, height, Focused: true, Revision: 1));
    }

    [TestMethod]
    public void SceneOutputExtentPlanEnlargesOnlyTheLinearScene()
    {
        var shape = new GpuPassShape(1920, 770, 4096, Scene: true, Sky: true, Props: false, FollowOn: false,
            ShadowPassKind.Disabled, ShadowPassKind.Disabled, Readback: true, Present: true, SkyAfterOpaque: true,
            Optical: true, VolumeOptical: true, SceneColor: true, OutputWidth: 5119, OutputHeight: 2053);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plan));
        foreach (var resource in plan!.Resources)
        {
            if (resource.Format == RenderResourceFormat.Rgba8Unorm)
                Assert.AreEqual(new RenderExtent(RenderExtentClass.FrameTexture, 5119, 2053), resource.Extent);
            else if (resource.Format is RenderResourceFormat.Rgba16Float or RenderResourceFormat.Depth32Float)
                Assert.AreEqual((1920, 770), (resource.Extent.Width, resource.Extent.Height));
            else if (resource.Usage.HasFlag(RenderResourceUsage.Readback))
                Assert.AreEqual(5119 * 2053 * 4 + 1920 * 770 * 4, resource.Extent.Width);
        }
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Optical = false, VolumeOptical = false, SceneColor = false }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { OutputWidth = 16385 }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Width = 5119, Height = 2053 }, out _), "The optical limit applies to the scene.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpSceneOutputExtentEnlargesWithoutRingingAndKeepsSmallWindowsExact(bool smooth)
    {
        const int width = 320, height = 192;
        var scene = SceneOutputScene(tilted: true) with { Fog = null };
        var frame = new RenderFrame(1, new(0.2158605f, 0.1f, 0, 1), scene);
        OffscreenFrame exact;
        using (var full = SceneOutputDevice(new(1, smooth), tilted: true))
        {
            exact = GpuDevice.RenderOffscreen(full, width / 2, height / 2, frame);
            CloseFilteringDevice(full);
        }
        using var gpu = SceneOutputDevice(new(1, smooth, width * height / 4), tilted: true);
        var small = GpuDevice.RenderOffscreen(gpu, width / 2, height / 2, frame);
        var large = GpuDevice.RenderOffscreen(gpu, width, height, frame with { Sequence = 2 });
        // The scene keeps its extent, while the window has another one.
        var other = GpuDevice.RenderOffscreen(gpu, 400, 240, frame with { Sequence = 3 });
        var again = GpuDevice.RenderOffscreen(gpu, width / 2, height / 2, frame with { Sequence = 4 });
        for (var y = 0; y < height / 2; y++)
        for (var x = 0; x < width / 2; x++)
        {
            Assert.IsTrue(exact.ColorAt(x, y).SequenceEqual(small.ColorAt(x, y)), $"{x},{y}");
            Assert.IsTrue(exact.ColorAt(x, y).SequenceEqual(again.ColorAt(x, y)), $"{x},{y}");
            Assert.AreEqual(exact.DepthAt(x, y), small.DepthAt(x, y));
            Assert.AreEqual(exact.DepthAt(x, y), large.DepthAt(2 * x, 2 * y));
        }
        int flat = 0, mixed = 0;
        Span<byte> low = stackalloc byte[3], high = stackalloc byte[3];
        foreach (var (image, w, h) in new[] { (large, width, height), (other, 400, 240) })
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            low.Fill(255);
            high.Clear();
            // The edge filter reaches four texels along an edge, the plain filter one.
            var reach = smooth ? 5 : 1;
            var (sx, sy) = ((int)((x + .5f) * (width / 2) / w), (int)((y + .5f) * (height / 2) / h));
            for (var dy = -reach; dy <= reach; dy++)
            for (var dx = -reach; dx <= reach; dx++)
            {
                var source = exact.ColorAt(Math.Clamp(sx + dx, 0, width / 2 - 1), Math.Clamp(sy + dy, 0, height / 2 - 1));
                for (var channel = 0; channel < 3; channel++)
                {
                    low[channel] = Math.Min(low[channel], source[channel]);
                    high[channel] = Math.Max(high[channel], source[channel]);
                }
            }
            var actual = image.ColorAt(x, y);
            for (var channel = 0; channel < 3; channel++)
            {
                Assert.IsGreaterThanOrEqualTo(low[channel] - 1, (int)actual[channel], $"{x},{y} channel {channel}");
                Assert.IsLessThanOrEqualTo(high[channel] + 1, (int)actual[channel], $"{x},{y} channel {channel}");
            }
            if (low.SequenceEqual(high)) flat++;
            else mixed++;
        }
        Assert.IsGreaterThan(width * height / 2, flat);
        Assert.IsGreaterThan(200, mixed);
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneExtentKeepsCloudsAndFogInALargerWindow()
    {
        const int width = 320, height = 214;
        OffscreenFrame native;
        await using (var full = await StartGroundFogRun(PlainSceneOutput))
        {
            await full.ResizeClient(width, height);
            await CompileTemporalCloudPasses(full, Camera(full));
            await full.Draw(full.NaturalCamera(rise: .1f));
            native = (await full.Draw(Camera(full))).Pixels;
        }

        await using var run = await StartGroundFogRun(PlainSceneOutput with { MaximumScenePixels = width * height / 4 });
        await run.ResizeClient(width, height);
        await CompileTemporalCloudPasses(run, Camera(run));
        var clear = await run.Draw(run.NaturalCamera(rise: .1f));
        var clouds = await run.Draw(Camera(run));
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, clouds.Snapshot.OpticalStatus,
            $"Refused: {clouds.Snapshot.VolumeOpticalReason}.");
        Assert.AreEqual((width, height), (clouds.Pixels.Width, clouds.Pixels.Height));
        SaveVolumeSeamEvidence(native, clouds.Pixels, "scene-extent-clouds");
        double sum = 0;
        var changed = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var actual = clouds.Pixels.ColorAt(x, y);
            var expected = native.ColorAt(x, y);
            for (var channel = 0; channel < 3; channel++) sum += Math.Abs(actual[channel] - expected[channel]);
            if (!actual.SequenceEqual(clear.Pixels.ColorAt(x, y))) changed++;
        }
        var mean = sum / (3 * width * height);
        Console.WriteLine($"Half extent: mean difference {mean:F2} steps, {changed} pixels with clouds or fog.");
        Assert.IsGreaterThan(width * height / 4, changed);
        Assert.IsLessThan(6, mean);

        static VolumeCamera Camera(VolumeAuroraNativeRun run) =>
            run.NaturalCamera(rise: .1f) with { Sky = WithTemporalClouds(LayeredForegroundSky(run.NaturalSky(rise: .1f))) };
    }
}
