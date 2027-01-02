using System.Numerics;
using Groundwork.Rendering.Passes;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly D3D12SceneColorOutput TemporalSceneOutput = new(1, SmoothEdges: false) { TemporalAntialiasing = true };

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SceneOutputPlanResolvesTheImageBeforeRain(bool foreground)
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true,
            Optical: foreground, ForegroundReplay: foreground, ForegroundWorld: foreground, Rain: true, Water: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var open));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { TemporalAntialiasing = true }, out var plan));
        var order = plan!.Passes.Select(pass => pass.Id).ToArray();
        RenderPassId[] added = [GpuPassPlan.TemporalResolve, GpuPassPlan.TemporalCopy];
        Assert.IsTrue(open!.Passes.Select(pass => pass.Id).SequenceEqual(order.Except(added)));
        Assert.IsTrue(order.AsSpan().EndsWith([GpuPassPlan.TemporalResolve, GpuPassPlan.TemporalCopy, GpuPassPlan.Rain,
            GpuPassPlan.SceneOutput, GpuPassPlan.Copy, GpuPassPlan.Present, GpuPassPlan.Readback]));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { TemporalAntialiasing = true, SceneColor = false, Water = false, Rain = false }, out _));
        // A second scene has a camera of its own.
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { TemporalAntialiasing = true, FollowOn = true }, out _));
    }

    [TestMethod]
    public void WarpSceneOutputTemporalResolveMatchesTheReference()
    {
        const int width = 160, height = 96, frames = 12;
        // Sideways, forward and turning at once.
        var requests = Enumerable.Range(0, frames).Select(frame => new RenderFrame((ulong)frame + 1, Vector4.UnitW, SceneOutputScene(tilted: true) with
        {
            View = Matrix4x4.CreateLookTo(new(.03f * frame, .01f * frame, -.05f * frame), new(-.01f * frame, .004f * frame, -1), Vector3.UnitY),
        })).ToArray();
        // Renderers on WARP share one native device, so the first one closes before the next starts.
        var sources = new OffscreenFrame[frames];
        using (var single = SceneOutputDevice(TemporalSceneOutput, tilted: true))
        {
            single.DropsTemporalHistoryForTests = true;
            for (var frame = 0; frame < frames; frame++)
            {
                sources[frame] = GpuDevice.RenderOffscreen(single, width, height, requests[frame]);
                Assert.IsFalse(single.TemporalHistoryUsedForTests);
            }
            CloseFilteringDevice(single);
        }
        using var gpu = SceneOutputDevice(TemporalSceneOutput, tilted: true);
        var history = new Vector4[width * height];
        TemporalCamera last = default;
        int different = 0, blended = 0;
        for (var frame = 0; frame < frames; frame++)
        {
            var drawn = GpuDevice.RenderOffscreen(gpu, width, height, requests[frame]);
            var source = sources[frame];
            Assert.AreEqual(frame > 0, gpu.TemporalHistoryUsedForTests);
            var camera = TemporalCamera.Create(requests[frame].Scene!.Value, width, height);
            if (frame == 0 || !camera.TryContinue(last, 1, out var constants))
            {
                Assert.AreEqual(0, frame);
                constants = camera.WithoutHistory(1);
            }
            last = camera;
            var old = history;
            history = new Vector4[width * height];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.AreEqual(source.DepthAt(x, y), drawn.DepthAt(x, y));
                var value = TemporalAntialiasing.Resolve(constants, (px, py) => Linear(source.ColorAt(px, py)), source.DepthAt,
                    (px, py) => old[py * width + px], x, y);
                history[y * width + x] = value;
                var expected = 255 * GpuDevice.EncodeSceneColor(new(value.X, value.Y, value.Z), 1);
                var actual = drawn.ColorAt(x, y);
                if (Vector3.Abs(expected - new Vector3(actual[0], actual[1], actual[2])) is var error &&
                    MathF.Max(error.X, MathF.Max(error.Y, error.Z)) > 4)
                    different++;
                if (Math.Abs(actual[0] - source.ColorAt(x, y)[0]) > 12)
                    blended++;
            }
        }
        // The reference starts from display values, so single pixels at edges can round differently.
        Assert.IsLessThan(width * height * frames / 500, different);
        Assert.IsGreaterThan(100, blended);
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        static Vector4 Linear(ReadOnlySpan<byte> color)
        {
            return new(Channel(color[0]), Channel(color[1]), Channel(color[2]), 1);

            static float Channel(byte value)
            {
                var display = value / 255f;
                return display <= .04045f ? display / 12.92f : MathF.Pow((display + .055f) / 1.055f, 2.4f);
            }
        }
    }

    [TestMethod]
    public void WarpSceneOutputTemporalAntialiasingSettlesAndEndsWithItsFrames()
    {
        const int width = 160, height = 96;
        var diagnostics = new ResourceDiagnostics();
        using var gpu = SceneOutputDevice(TemporalSceneOutput, diagnostics, tilted: true);
        var scene = SceneOutputScene(tilted: true);
        ulong sequence = 0;
        gpu.TemporalAntialiasingEnabledForTests = false;
        var plain = Render();
        AssertPasses(false);
        gpu.TemporalAntialiasingEnabledForTests = true;
        for (var frame = 0; frame < 32; frame++) Render();
        AssertPasses(true);
        Assert.IsTrue(gpu.TemporalHistoryUsedForTests);
        var settled = Render();
        int edges = 0;
        for (var frame = 0; frame < TemporalAntialiasing.Phases; frame++)
        {
            var next = Render();
            edges = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                // One sample per pixel changes an edge by the whole contrast, more than 100 steps.
                Assert.IsLessThan(48, Math.Abs(next.ColorAt(x, y)[0] - settled.ColorAt(x, y)[0]), $"Pixel {x},{y}.");
                if (Math.Abs(next.ColorAt(x, y)[0] - plain.ColorAt(x, y)[0]) > 12) edges++;
            }
        }
        Assert.IsGreaterThan(40, edges);

        // A frame without the effect is exact again and leaves no history.
        gpu.TemporalAntialiasingEnabledForTests = false;
        AssertSameImage(plain, Render());
        AssertPasses(false);
        gpu.TemporalAntialiasingEnabledForTests = true;
        Render();
        Assert.IsFalse(gpu.TemporalHistoryUsedForTests);
        Render();
        Assert.IsTrue(gpu.TemporalHistoryUsedForTests);
        // Another extent needs other images.
        GpuDevice.RenderOffscreen(gpu, 96, 64, new(++sequence, Vector4.UnitW, scene));
        Assert.IsFalse(gpu.TemporalHistoryUsedForTests);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render() => GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene));

        void AssertPasses(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.TemporalResolve, out _));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.TemporalCopy, out _));
        }
    }

    [TestMethod]
    public void WarpSceneOutputInterfaceRepeatsATemporalImageExactly()
    {
        const int width = 160, height = 96;
        using var gpu = SceneOutputDevice(TemporalSceneOutput with { SmoothEdges = true }, tilted: true);
        var scene = SceneOutputScene(tilted: true);
        for (ulong sequence = 1; sequence <= 4; sequence++)
        {
            var drawn = GpuDevice.RenderOffscreen(gpu, width, height, new(sequence, Vector4.UnitW, scene));
            Assert.AreEqual(sequence > 1, gpu.TemporalHistoryUsedForTests);
            gpu.KeepPresentedSceneImage();
            // The first image has the edge filter and the later ones do not. A frame without a scene keeps that choice.
            AssertSameImage(drawn, GpuDevice.RenderInterfaceOffscreen(gpu, width, height));
            AssertSameImage(drawn, GpuDevice.RenderInterfaceOffscreen(gpu, width, height));
        }
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(4)]
    public void WarpSceneOutputInterfaceRepeatsATemporalImageOfAnOrbitalPredecessorExactly(int frames)
    {
        const int width = 160, height = 96;
        var output = TemporalSceneOutput with { SmoothEdges = true };
        using var session = new D3D12DeviceSession(QualificationDiagnostics, useWarp: true);
        OffscreenFrame drawn = default!;
        using (var orbit = SceneOutputDevice(output, tilted: true, session: session))
        {
            for (ulong sequence = 1; sequence <= (ulong)frames; sequence++)
                drawn = GpuDevice.RenderOffscreen(orbit, width, height, new(sequence, Vector4.UnitW, SceneOutputScene(tilted: true)));
            Assert.AreEqual(frames > 1, orbit.TemporalHistoryUsedForTests);
            orbit.KeepPresentedSceneImage();
            var stamp = session.CurrentAttachmentStamp;
            orbit.ParkOrbitalSceneImage();
            orbit.Dispose();
            Assert.AreEqual(0UL, orbit.FinalDebugSummary!.Warnings);
            session.ConfirmRetiredOrbitalPresent(stamp);
        }
        using var next = SceneOutputDevice(output, tilted: true, session: session);
        // The first call creates the target and takes the image. Only the hold lets an interface use it.
        Assert.ThrowsExactly<InvalidOperationException>(() => GpuDevice.RenderInterfaceOffscreen(next, width, height));
        Assert.IsTrue(next.KeepInheritedSceneImage());
        // The choice of the edge filter moved with the image.
        AssertSameImage(drawn, GpuDevice.RenderInterfaceOffscreen(next, width, height));
        session.Dispose();
        CloseFilteringDevice(next);
        // The report of live objects from the first device stays in the message queue of the session.
        foreach (var warning in next.FinalDebugSummary!.Details)
            Assert.IsTrue((D3D12_MESSAGE_ID)warning.Id is D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_OBJECT_SUMMARY or
                D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_DEVICE or D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_RESOURCE or
                D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_ROOTSIGNATURE or D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_PIPELINESTATE,
                $"{warning.Name}: {warning.Description}");
    }

    [TestMethod]
    public void WarpSceneOutputContinuesWithoutTemporalAntialiasingAfterAFailure()
    {
        OffscreenFrame expected;
        using (var reference = SceneOutputDevice(new(1, SmoothEdges: false), tilted: true))
        {
            expected = GpuDevice.RenderOffscreen(reference, 96, 64, new(1, Vector4.UnitW, SceneOutputScene(tilted: true)));
            CloseFilteringDevice(reference);
        }
        using var gpu = SceneOutputDevice(TemporalSceneOutput, tilted: true);
        var attempts = 0;
        gpu.TemporalAntialiasingFailureForTests = () => { attempts++; return unchecked((int)0x8007000E); };
        for (ulong sequence = 1; sequence <= 2; sequence++)
            AssertSameImage(expected, GpuDevice.RenderOffscreen(gpu, 96, 64, new(sequence, Vector4.UnitW, SceneOutputScene(tilted: true))));
        Assert.AreEqual(1, attempts);
        CloseFilteringDevice(gpu);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputTemporalAntialiasingNeedsADeclaredSky()
    {
        await using var run = await StartGroundFogRun(TemporalSceneOutput);
        await run.Resize(640, 360);
        var sky = LayeredForegroundSky(run.NaturalSky(rise: -.15f));
        var camera = run.NaturalCamera(rise: -.15f) with { Sky = sky };
        var proven = await run.Draw(camera);
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, proven.Snapshot.OpticalStatus);
        Assert.IsFalse(proven.Snapshot.TryGetPass(GpuPassPlan.TemporalResolve, out _));
        var declared = camera with { Sky = sky with { Optical = sky.Optical!.Value with { ClearDepthIsSky = true } } };
        for (var frame = 0; frame < 3; frame++)
        {
            var drawn = await run.Draw(declared);
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, drawn.Snapshot.OpticalStatus);
            Assert.IsTrue(drawn.Snapshot.TryGetPass(GpuPassPlan.TemporalResolve, out _));
            Assert.AreEqual(frame > 0, run.Gpu.TemporalHistoryUsedForTests);
        }
    }
}
