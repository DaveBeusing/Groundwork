using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Passes;
using Groundwork.Rendering.UserInterface;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private const int InterfaceCell = 16;
    private static readonly InterfaceRegion InterfaceGlyph = new(1, 1, InterfaceCell, InterfaceCell);
    private static readonly InterfaceRegion InterfaceMask = new(InterfaceCell + 2, 1, InterfaceCell, InterfaceCell);

    // A ring as a distance field with a different value in each channel, and a coverage beside it. Full texels surround both.
    private static InterfaceAtlas InterfaceTestAtlas(float radius = 5)
    {
        const int width = 2 * InterfaceCell + 3, height = InterfaceCell + 2;
        const float range = 4;
        var texels = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
        for (var y = 0; y < InterfaceCell; y++)
        for (var x = 0; x < InterfaceCell; x++)
        {
            var distance = 1.5f - MathF.Abs(radius - Vector2.Distance(new(x + .5f, y + .5f), new(InterfaceCell / 2f)));
            var field = (byte)(Math.Clamp(distance / range + .5f, 0, 1) * 255 + .5f);
            var glyph = texels.AsSpan(((y + 1) * width + x + 1) * 4, 4);
            (glyph[0], glyph[1], glyph[2], glyph[3]) = (field, (byte)Math.Max(0, field - 40), (byte)Math.Min(255, field + 40), 9);
            var mask = texels.AsSpan(((y + 1) * width + x + InterfaceCell + 2) * 4, 4);
            (mask[0], mask[1], mask[2], mask[3]) = (9, 9, 9, (byte)((x * 16 + y * 5) % 256));
        }
        return new(width, height, texels, range);
    }

    private static InterfaceList InterfaceTestList(InterfaceAtlas atlas)
    {
        var ink = InterfaceQuad.Premultiply(new(.055f, .078f, .086f), .86f);
        var signal = InterfaceQuad.Premultiply(new(.95f, .64f, .23f), 1);
        InterfaceQuad[] quads =
        [
            InterfaceQuad.Rectangle(new(8, 8, 120, 72), ink),
            InterfaceQuad.Rectangle(new(8, 8, 120, 72), signal) with { Border = 1 },
            InterfaceQuad.Rectangle(new(20.25f, 20.5f, 60.75f, 24.25f), signal) with { EndColor = ink },
            InterfaceQuad.Rectangle(new(132, 10, 180, 50), ink) with { CornerRadius = 9, EndColor = signal, Vertical = true },
            InterfaceQuad.Rectangle(new(132.5f, 60.5f, 183.5f, 91.5f), signal) with { CornerRadius = 12, Border = 2.5f },
            InterfaceQuad.Glyph(new(20, 30, 20 + InterfaceCell, 30 + InterfaceCell), InterfaceGlyph, signal),
            InterfaceQuad.Glyph(new(40.5f, 28.25f, 84.5f, 72.25f), InterfaceGlyph, signal) with { Clip = new(44, 0, 78.5f, 66) },
            InterfaceQuad.Mask(new(90, 30, 90 + InterfaceCell, 30 + InterfaceCell), InterfaceMask, signal),
            // The window ends here at 192 x 96, and the last quad lies outside of it.
            InterfaceQuad.Rectangle(new(-20, 84, 400, 300), InterfaceQuad.Premultiply(new(.2f, .5f, 1), .3f)),
            InterfaceQuad.Rectangle(new(500, 500, 600, 600), signal),
        ];
        Assert.IsTrue(InterfaceList.TryCreate(quads, atlas, out var list));
        return list!;
    }

    [TestMethod]
    public void SceneOutputInterfacePlanDrawsLastAndOnlyOnRequest()
    {
        Assert.AreEqual(InterfaceInstance.Bytes, Unsafe.SizeOf<InterfaceInstance>());
        Assert.AreEqual(InterfaceInstance.Bytes, Marshal.SizeOf<InterfaceInstance>());
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true,
            OutputWidth: 326, OutputHeight: 194);
        var mask = new GpuPassShape(163, 97, 0, Scene: false, Sky: false, Props: false, FollowOn: false,
            ShadowPassKind.Disabled, ShadowPassKind.Disabled, Readback: false, Present: true);
        foreach (var (route, previous) in new[] { (shape, GpuPassPlan.SceneOutput), (mask, GpuPassPlan.Clear),
            (shape with { ImageExposure = true, ImageGlow = true }, GpuPassPlan.SceneOutput),
            (shape with { SceneColor = false, OutputWidth = 0, OutputHeight = 0 }, GpuPassPlan.Sky) })
        {
            Assert.IsTrue(GpuPassPlan.TryCreate(route, out var plain));
            Assert.IsTrue(GpuPassPlan.TryCreate(route with { UserInterface = true }, out var drawn));
            Assert.IsFalse(plain!.Passes.Any(pass => pass.Id == GpuPassPlan.UserInterface));
            Assert.HasCount(plain.Passes.Length + 1, drawn!.Passes);
            var index = drawn.Passes.IndexOf(drawn.Passes.Single(pass => pass.Id == GpuPassPlan.UserInterface));
            Assert.AreEqual(previous, drawn.Passes[index - 1].Id);
            Assert.AreEqual(route.Readback ? GpuPassPlan.Copy : GpuPassPlan.Present, drawn.Passes[index + 1].Id);
            var output = drawn.Passes[index].Outputs.Single();
            Assert.AreEqual(RenderLoadAction.Load, output.Load);
            var target = drawn.Resources.Single(resource => resource.Id == output.Resource);
            Assert.AreEqual(RenderResourceFormat.Rgba8Unorm, target.Format);
            Assert.AreEqual(route.OutputWidth == 0 ? route.Width : route.OutputWidth, target.Extent.Width);
        }
        // A preserved buffer would already contain the interface.
        Assert.IsFalse(GpuPassPlan.TryCreate(new GpuPassShape(163, 97, 4096, Scene: true, Sky: false, Props: false, FollowOn: false,
            ShadowPassKind.Disabled, ShadowPassKind.Disabled, Readback: false, Present: true, PreserveColor: true, UserInterface: true), out _));
    }

    [TestMethod]
    [DataRow("default")]
    [DataRow("linear")]
    [DataRow("limited")]
    public void WarpSceneOutputInterfaceMatchesTheReference(string route)
    {
        const int width = 192, height = 96;
        var diagnostics = new ResourceDiagnostics();
        var scene = SceneOutputScene() with { Fog = null };
        // Exposure and edge filter must not reach the interface.
        using var gpu = SceneOutputDevice(route switch
        {
            "linear" => new(2, SmoothEdges: true),
            "limited" => new(2, SmoothEdges: true, MaximumScenePixels: width * height / 4),
            _ => null
        }, diagnostics);
        ulong sequence = 0;
        var list = InterfaceTestList(InterfaceTestAtlas());
        foreach (var frame in new RenderFrame[] { new(1, Vector4.UnitW, scene), new(1, new(.5f, .25f, .75f, 1)) })
        {
            gpu.CurrentInterface = null;
            var plain = Render(frame);
            AssertPass(false);
            Assert.IsTrue(InterfaceList.TryCreate([], null, out var empty));
            gpu.CurrentInterface = empty;
            AssertSameImage(plain, Render(frame));
            AssertPass(false);
            gpu.CurrentInterface = list;
            for (var repeat = 0; repeat < 3; repeat++)
            {
                AssertReference(plain, Render(frame), list);
                AssertPass(true);
            }
            gpu.CurrentInterface = null;
            AssertSameImage(plain, Render(frame));
        }
        Assert.IsFalse(gpu.InterfaceUnavailable);
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(in RenderFrame frame) =>
            GpuDevice.RenderOffscreen(gpu, width, height, frame with { Sequence = ++sequence });

        void AssertPass(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.UserInterface, out _));
        }
    }

    [TestMethod]
    public void WarpSceneOutputInterfaceKeepsOneAtlasAcrossListsAndSizes()
    {
        var diagnostics = new ResourceDiagnostics();
        var scene = SceneOutputScene() with { Fog = null };
        InterfaceAtlas first = InterfaceTestAtlas(), second = InterfaceTestAtlas(radius: 3);
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        ulong sequence = 0;
        foreach (var (atlas, width, height) in new[] { (first, 192, 96), (first, 320, 192), (first, 192, 96), (second, 192, 96), (first, 192, 96), (second, 320, 192) })
        {
            gpu.CurrentInterface = null;
            var plain = Render(width, height);
            // A new list with the same atlas uploads only its quads.
            for (var repeat = 0; repeat < 2; repeat++)
            {
                var list = InterfaceTestList(atlas);
                gpu.CurrentInterface = list;
                AssertReference(plain, Render(width, height), list);
            }
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            // The quads and the texture. The staging buffer is gone after the first frame.
            Assert.AreEqual(2, snapshot.GetBalance(D3D12ResourceOwner.UserInterface).Live);
        }
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.UserInterface).Live);
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.UserInterface).Retained);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(int width, int height) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene));
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputInterfaceCoversFramesAndMasks()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(640, 360);
        var camera = run.NaturalCamera(rise: .1f) with { Sky = LayeredForegroundSky(run.NaturalSky(rise: .1f)) };
        var plain = await run.Draw(camera);
        var list = InterfaceTestList(InterfaceTestAtlas());
        run.Renderer.SetUserInterface(list);
        var drawn = await run.Draw(camera);
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, drawn.Snapshot.OpticalStatus);
        Assert.IsTrue(drawn.Snapshot.TryGetPass(GpuPassPlan.UserInterface, out _));
        AssertReference(plain.Pixels, drawn.Pixels, list);
        Assert.IsFalse(run.Renderer.UserInterfaceUnavailable);

        Assert.IsTrue(camera.View.Frame.TryRebase(new PlanetVector(32, 4137, 32), out var shifted));
        var next = run.Terrain.ChangeView(shifted, camera.View.RendererEpoch);
        var sequence = checked(drawn.Sequence + 1);
        Assert.AreEqual(RenderSubmissionResult.Accepted, run.Renderer.TrySubmitVolumeMask(next, sequence, Vector4.Zero));
        await AwaitStatus(run.Renderer, state => state.LastPresentedSequence == sequence, run.Token);
        await run.AwaitIdle();
        Assert.IsTrue(run.Renderer.TryReadResourceDiagnostics(out var masked));
        Assert.AreEqual(sequence, masked.FrameSequence);
        Assert.IsTrue(masked.TryGetPass(GpuPassPlan.UserInterface, out _));
    }

    [TestMethod]
    public void InterfaceGpuTimings()
    {
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_INTERFACE_TIMING_OUTPUT");
        if (string.IsNullOrEmpty(output))
        {
            Assert.Inconclusive("Set GROUNDWORK_INTERFACE_TIMING_OUTPUT to a file to collect an observation.");
            return;
        }
        MeasureInterface(output, warp: false, frames: 200, (1920, 1080), (5120, 2160));
    }

    [TestMethod]
    public void WarpSceneOutputInterfaceTimingReportsEveryRow()
    {
        var output = Path.GetTempFileName();
        try
        {
            MeasureInterface(output, warp: true, frames: 2, (192, 108));
            Assert.HasCount(3, File.ReadAllLines(output));
        }
        finally { File.Delete(output); }
    }

    /// <summary>GPU time of the interface pass for an ordinary heads-up display and for a menu with every quad allowed.</summary>
    private static void MeasureInterface(string output, bool warp, int frames, params (int Width, int Height)[] sizes)
    {
        var atlas = InterfaceTestAtlas();
        using var gpu = new GpuDevice(warp, sceneColorOutput: new());
        gpu.EnableSkyTimingForTests();
        List<string> rows = [$"adapter,width,height,case,quads,medianUs,p95Us"];
        ulong sequence = 0;
        foreach (var (width, height) in sizes)
        foreach (var (name, glyphs, panel) in new[] { ("hud", 400, .15f), ("menu", InterfaceList.MaximumQuads - 1, 1f) })
        {
            var quads = new List<InterfaceQuad> { InterfaceQuad.Rectangle(new(0, 0, width, height * panel), InterfaceQuad.Premultiply(new(.06f), .86f)) };
            var size = height / 54f;
            for (var index = 0; index < glyphs; index++)
            {
                var column = index % 96;
                var left = column * size;
                var top = index / 96 * size;
                quads.Add(InterfaceQuad.Glyph(new(left, top, left + size, top + size), InterfaceGlyph, Vector4.One));
            }
            Assert.IsTrue(InterfaceList.TryCreate(CollectionsMarshal.AsSpan(quads), atlas, out var list));
            gpu.CurrentInterface = list;
            var samples = new double[frames];
            for (var frame = -2; frame < frames; frame++)
            {
                GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW));
                var time = gpu.ReadSkyTimingForTests(sequence).InterfaceMicroseconds;
                Assert.IsGreaterThan(0, time);
                if (frame >= 0) samples[frame] = time;
            }
            Array.Sort(samples);
            rows.Add(string.Create(CultureInfo.InvariantCulture,
                $"{gpu.Adapter.Description},{width},{height},{name},{list!.Count},{samples[frames / 2]:0.0},{samples[(int)Math.Ceiling(.95 * frames) - 1]:0.0}"));
        }
        File.WriteAllLines(output, rows);
    }

    private static void AssertReference(OffscreenFrame plain, OffscreenFrame drawn, InterfaceList list)
    {
        Assert.AreEqual((plain.Width, plain.Height), (drawn.Width, drawn.Height));
        var expected = new byte[plain.Width * plain.Height * 4];
        for (var y = 0; y < plain.Height; y++)
        for (var x = 0; x < plain.Width; x++)
            plain.ColorAt(x, y).CopyTo(expected.AsSpan((y * plain.Width + x) * 4));
        InterfaceRasterizer.Draw(list, expected, plain.Width, plain.Height);
        var changed = 0;
        for (var y = 0; y < plain.Height; y++)
        for (var x = 0; x < plain.Width; x++)
        {
            Assert.AreEqual(plain.DepthAt(x, y), drawn.DepthAt(x, y));
            var actual = drawn.ColorAt(x, y);
            if (!plain.ColorAt(x, y).SequenceEqual(actual)) changed++;
            Assert.AreEqual(plain.ColorAt(x, y)[3], actual[3]);
            // The hardware filter has eight bits between two texels, and every blended layer rounds once.
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual((double)expected[(y * plain.Width + x) * 4 + channel], actual[channel], 3, $"{x},{y} channel {channel}");
        }
        Assert.IsGreaterThan(5000, changed);
    }
}
