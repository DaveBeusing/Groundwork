using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Rendering.Passes;
using Groundwork.Rendering.UserInterface;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static InterfaceList InterfacePanel(Vector3 color)
    {
        Assert.IsTrue(InterfaceList.TryCreate([InterfaceQuad.Rectangle(new(0, 0, 64, 32), InterfaceQuad.Premultiply(color, 1))], null, out var list));
        return list!;
    }

    [TestMethod]
    public void InterfaceScheduleLetsTheNextSceneBringAChange()
    {
        var delay = (long)(InterfaceSchedule.SceneDelay.TotalSeconds * Stopwatch.Frequency);
        InterfaceList red = InterfacePanel(Vector3.UnitX), sameRed = InterfacePanel(Vector3.UnitX), green = InterfacePanel(Vector3.UnitY);
        Assert.IsTrue(InterfaceList.TryCreate([], null, out var empty));
        var schedule = new InterfaceSchedule();
        Assert.IsNull(schedule.Remaining(null, 1));
        Assert.IsNull(schedule.Remaining(empty, 1));

        // A host with a new list for every scene never gets an extra frame.
        long now = 1;
        for (var frame = 0; frame < 10; frame++, now += delay)
        {
            var list = frame % 2 == 0 ? red : green;
            Assert.IsFalse(schedule.IsDue(list, now));
            schedule.Show(list);
            Assert.IsNull(schedule.Remaining(list, now + delay / 2));
        }

        // Without a scene the first change sets the time, and further changes do not move it.
        Assert.AreEqual(InterfaceSchedule.SceneDelay, schedule.Remaining(red, now));
        Assert.IsFalse(schedule.IsDue(null, now + delay - 1));
        Assert.IsTrue(schedule.IsDue(red, now + delay));
        Assert.AreEqual(TimeSpan.Zero, schedule.Remaining(red, now + 5 * delay));
        schedule.Show(red);

        // The same picture in another list costs no frame.
        now += 10 * delay;
        Assert.IsFalse(schedule.IsDue(sameRed, now));
        Assert.IsFalse(schedule.IsDue(sameRed, now + delay));
        Assert.IsNull(schedule.Remaining(sameRed, now + 2 * delay));
        // Removing the interface is a change.
        now += 10 * delay;
        Assert.IsFalse(schedule.IsDue(empty, now));
        Assert.IsTrue(schedule.IsDue(null, now + delay));
        // A change that is taken back in time leaves nothing to draw.
        Assert.IsNull(schedule.Remaining(sameRed, now + delay));

        // Nobody knows the interface of a preceding renderer. Removing it takes one frame as well.
        schedule = new();
        schedule.Inherit();
        Assert.IsFalse(schedule.IsDue(null, now));
        Assert.IsTrue(schedule.IsDue(null, now + delay));
        schedule.Show(null);
        Assert.IsNull(schedule.Remaining(empty, now + 2 * delay));
    }

    [TestMethod]
    public void SceneOutputInterfacePlanRepeatsAPresentedSceneWithoutItsPasses()
    {
        var shape = new GpuPassShape(163, 97, 0, Scene: false, Sky: false, Props: false, FollowOn: false,
            ShadowPassKind.Disabled, ShadowPassKind.Disabled, Readback: false, Present: true, SceneColor: true,
            OutputWidth: 326, OutputHeight: 194, UserInterface: true, PresentedScene: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plan));
        RenderPassId[] passes = [.. plan!.Passes.Select(pass => pass.Id)];
        CollectionAssert.AreEqual(new[] { GpuPassPlan.SceneOutput, GpuPassPlan.UserInterface, GpuPassPlan.Present }, passes);
        Assert.HasCount(2, plan.Resources);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { UserInterface = false }, out plan));
        Assert.HasCount(2, plan!.Passes);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Readback = true, Present = false }, out plan));
        Assert.AreEqual(GpuPassPlan.Copy, plan!.Passes[2].Id);
        // The output reads the exposure and the glow of that scene, and nothing writes them again.
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { ImageExposure = true, ImageGlow = true }, out plan));
        passes = [.. plan!.Passes.Select(pass => pass.Id)];
        CollectionAssert.AreEqual(new[] { GpuPassPlan.SceneOutput, GpuPassPlan.UserInterface, GpuPassPlan.Present }, passes);
        Assert.HasCount(4, plan.Resources);
        Assert.HasCount(3, plan.Passes[0].Inputs);
        // Only the linear target outlives its frame, and a scene would replace it.
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { SceneColor = false, OutputWidth = 0, OutputHeight = 0 }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Scene = true }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Sky = true }, out _));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpSceneOutputInterfaceRepeatsThePresentedSceneExactly(bool limited)
    {
        const int width = 192, height = 96;
        var diagnostics = new ResourceDiagnostics();
        using var gpu = SceneOutputDevice(new(2, SmoothEdges: true, MaximumScenePixels: limited ? width * height / 4 : null), diagnostics);
        ulong sequence = 0;
        InterfaceAtlas atlas = InterfaceTestAtlas(), other = InterfaceTestAtlas(radius: 3);
        foreach (var frame in new RenderFrame[] { new(1, Vector4.UnitW, SceneOutputScene() with { Fog = null }), new(1, new(.5f, .25f, .75f, 1)) })
        {
            gpu.CurrentInterface = null;
            var plain = GpuDevice.RenderOffscreen(gpu, width, height, frame with { Sequence = ++sequence });
            // A frame that never reached the window is no source.
            Assert.IsFalse(gpu.HasPresentedSceneImage);
            Assert.ThrowsExactly<InvalidOperationException>(() => GpuDevice.RenderInterfaceOffscreen(gpu, width, height));
            gpu.KeepPresentedSceneImage();
            foreach (var list in new[] { InterfaceTestList(atlas), InterfaceTestList(atlas), InterfaceTestList(other), null, InterfaceTestList(atlas) })
            {
                gpu.CurrentInterface = list;
                var drawn = GpuDevice.RenderInterfaceOffscreen(gpu, width, height);
                if (list is null) AssertSameImage(plain, drawn);
                else AssertReference(plain, drawn, list);
                Assert.IsTrue(diagnostics.TryRead(out var snapshot));
                Assert.AreEqual(sequence, snapshot.FrameSequence);
                Assert.AreEqual(list is not null, snapshot.TryGetPass(GpuPassPlan.UserInterface, out _));
                Assert.IsTrue(snapshot.TryGetPass(GpuPassPlan.SceneOutput, out _));
                Assert.IsFalse(snapshot.TryGetPass(GpuPassPlan.Clear, out _));
                Assert.IsFalse(snapshot.TryGetPass(GpuPassPlan.Terrain, out _));
            }
        }
        // Another window size replaces the target of the scene.
        gpu.CurrentInterface = null;
        GpuDevice.RenderOffscreen(gpu, 2 * width, 3 * height, new(++sequence, Vector4.UnitW));
        gpu.KeepPresentedSceneImage();
        Assert.IsTrue(gpu.HasPresentedSceneImage);
        Assert.ThrowsExactly<InvalidOperationException>(() => GpuDevice.RenderInterfaceOffscreen(gpu, width, height));
        Assert.IsFalse(gpu.HasPresentedSceneImage);
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);
    }

    [TestMethod]
    [DataRow(true, 0f)]
    [DataRow(false, 0.5f)]
    [DataRow(true, 0.5f)]
    public void WarpSceneOutputInterfaceRepeatsTheImageEffectsExactly(bool adapts, float glow)
    {
        const int width = 192, height = 96;
        var diagnostics = new ResourceDiagnostics();
        var atlas = InterfaceTestAtlas();
        var scene = SceneOutputScene() with { Fog = null };
        // Both devices would share one native device, so the first one closes before the second one counts its objects.
        var expected = new OffscreenFrame[4];
        using (var reference = SceneOutputDevice(new(2, SmoothEdges: true)))
        {
            for (ulong sequence = 1; sequence <= 4; sequence++)
                expected[sequence - 1] = GpuDevice.RenderOffscreen(reference, width, height, Frame(sequence));
            CloseFilteringDevice(reference);
        }
        using var gpu = SceneOutputDevice(new(2, SmoothEdges: true), diagnostics);
        for (ulong sequence = 1; sequence <= 4; sequence++)
        {
            gpu.CurrentInterface = null;
            var drawn = GpuDevice.RenderOffscreen(gpu, width, height, Frame(sequence));
            // The images between two scenes change nothing for the second one.
            AssertSameImage(expected[sequence - 1], drawn);
            gpu.KeepPresentedSceneImage();
            foreach (var list in new[] { null, InterfaceTestList(atlas), null })
            {
                gpu.CurrentInterface = list;
                var repeated = GpuDevice.RenderInterfaceOffscreen(gpu, width, height);
                if (list is null) AssertSameImage(drawn, repeated);
                Assert.IsTrue(diagnostics.TryRead(out var snapshot));
                Assert.IsFalse(snapshot.TryGetPass(GpuPassPlan.ImageExposure, out _));
                Assert.IsFalse(snapshot.TryGetPass(GpuPassPlan.ImageGlow, out _));
            }
        }
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        // Every frame stops halfway, so one more step would show. The last one has no effects again.
        RenderFrame Frame(ulong sequence) => new(sequence, new(.02f, .05f, .01f, 1), scene)
        {
            Image = sequence == 4 ? null : new()
            {
                AutoExposure = adapts ? WholeExposure with { BiasStops = sequence % 2 * 3, Seconds = 0.1 * sequence } : null,
                Glow = glow, Dither = true,
            },
        };
    }

    [TestMethod]
    public void WarpSceneOutputInterfaceContinuesOverTheImageOfAnOrbitalPredecessor()
    {
        const int width = 192, height = 96; // The size of InterfaceTestList.
        var output = new D3D12SceneColorOutput(2, SmoothEdges: true);
        using var session = new D3D12DeviceSession(QualificationDiagnostics, useWarp: true);
        var list = InterfaceTestList(InterfaceTestAtlas());
        var ledger = new ResourceDiagnostics();
        var plain = Leave(confirm: true, ledger);
        Assert.IsTrue(ledger.TryRead(out var left));
        var balance = left.GetBalance(D3D12ResourceOwner.SceneColor);
        Assert.AreEqual(0UL, balance.LiveBytes + balance.RetainedBytes + balance.ReleasedBytes, "The image moved without a release.");
        ledger = new();
        using (var next = Open(output, ledger))
        {
            // The device has the image, but only the hold makes it the one in the window.
            Assert.ThrowsExactly<InvalidOperationException>(() => GpuDevice.RenderInterfaceOffscreen(next, width, height));
            Assert.IsFalse(next.HasPresentedSceneImage);
            Assert.IsTrue(ledger.TryRead(out var taken));
            Assert.IsGreaterThan(0UL, taken.GetBalance(D3D12ResourceOwner.SceneColor).LiveBytes + taken.GetBalance(D3D12ResourceOwner.SceneColor).RetainedBytes);
            next.KeepInheritedSceneImage();
            // Only the color moved. The depth of the new device has no scene yet.
            var kept = GpuDevice.RenderInterfaceOffscreen(next, width, height);
            AssertSameImage(plain, kept);
            next.CurrentInterface = list;
            AssertReference(kept, GpuDevice.RenderInterfaceOffscreen(next, width, height), list);
            // A scene of the new renderer ends it.
            GpuDevice.RenderOffscreen(next, width, height, new(1, Vector4.UnitW));
            next.KeepInheritedSceneImage();
            Assert.IsFalse(next.HasPresentedSceneImage);
        }

        // Another size, another output, an unconfirmed stop or a renderer in between leave no image.
        Leave(confirm: true);
        AssertNoImage(output, 2 * width);
        Leave(confirm: true);
        AssertNoImage(output with { Exposure = 1 }, width);
        Leave(confirm: false);
        AssertNoImage(output, width);
        Leave(confirm: true);
        using (Open(null)) { }
        AssertNoImage(output, width);
        Leave(confirm: true);
        using (Open(output)) { } // Never had a surface.
        AssertNoImage(output, width);

        // The next renderer could not repeat the steps after the scene.
        Leave(confirm: true, image: new() { Dither = true });
        AssertNoImage(output, width);

        // The session releases an image that no renderer takes.
        Leave(confirm: true);
        using var last = Open(output);
        session.Dispose();
        CloseFilteringDevice(last);

        GpuDevice Open(D3D12SceneColorOutput? scene, ResourceDiagnostics? diagnostics = null) => new(warp: true, enableDebugLayer: true,
            enableDred: true, session: session, resourceDiagnostics: diagnostics, twilightPreview: false, skyLookupPrototype: false,
            skySolarTable: false, sceneColorOutput: scene);

        OffscreenFrame Leave(bool confirm, ResourceDiagnostics? diagnostics = null, RenderImage? image = null)
        {
            using var gpu = Open(output, diagnostics);
            var drawn = GpuDevice.RenderOffscreen(gpu, width, height, new(1, new(.5f, .25f, .75f, 1)) { Image = image });
            gpu.KeepPresentedSceneImage();
            var stamp = session.CurrentAttachmentStamp;
            gpu.ParkOrbitalSceneImage();
            Assert.AreEqual(image.HasValue, gpu.HasPresentedSceneImage, "Only an image without effects leaves the renderer.");
            gpu.Dispose();
            if (confirm)
                session.ConfirmRetiredOrbitalPresent(stamp);
            return drawn;
        }

        void AssertNoImage(D3D12SceneColorOutput scene, int expectedWidth)
        {
            using var gpu = Open(scene);
            Assert.ThrowsExactly<InvalidOperationException>(() => GpuDevice.RenderInterfaceOffscreen(gpu, expectedWidth, height));
            gpu.KeepInheritedSceneImage();
            Assert.IsFalse(gpu.HasPresentedSceneImage);
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputInterfaceMovesWithoutANewScene()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        var hwnd = FindWindow(null, run.Title);
        Assert.AreNotEqual(nint.Zero, hwnd);
        Assert.IsTrue(SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x0013)); // Topmost, unchanged extent and focus.
        var camera = run.NaturalCamera();
        var drawn = await run.Draw(camera);
        var scene = Screen(drawn.Pixels.ColorAt(4, 4));
        await AwaitScreen(scene);

        // The last scene stays below while the host sends nothing.
        await Show(Vector3.UnitX, 0x0000ff);
        await Show(Vector3.UnitY, 0x00ff00);
        var fence = Snapshot().DrawFence;
        run.Renderer.SetUserInterface(InterfacePanel(Vector3.UnitY));
        await Task.Delay(200, run.Token);
        Assert.AreEqual(fence, Snapshot().DrawFence, "An unchanged interface needs no frame.");
        await Remove(scene);

        // A held image keeps its confirmation and its sequence.
        Assert.IsTrue(camera.View.Frame.TryRebase(new PlanetVector(32, 4137, 32), out var shifted));
        var next = run.Terrain.ChangeView(shifted, camera.View.RendererEpoch);
        Assert.IsTrue(run.Renderer.TryHoldTerrainImage(next, drawn.Sequence + 1));
        await Show(Vector3.UnitZ, 0xff0000);
        await Remove(scene);
        Assert.IsTrue(run.Terrain.Statistics.MovementHeld);
        Assert.IsFalse(run.Terrain.CanRequestMask(next), "The hold is confirmed.");
        Assert.AreEqual(drawn.Sequence, run.Renderer.Read().LastPresentedSequence);

        // A mask replaces the scene, also below later interfaces.
        var last = run.Terrain.ChangeView(shifted, camera.View.RendererEpoch);
        var mask = drawn.Sequence + 2;
        Assert.AreEqual(RenderSubmissionResult.Accepted, run.Renderer.TrySubmitVolumeMask(last, mask, Vector4.UnitW));
        await AwaitStatus(run.Renderer, state => state.LastPresentedSequence == mask, run.Token);
        await AwaitScreen(0);
        await Show(Vector3.UnitX, 0x0000ff);
        await Remove(0);
        Assert.AreEqual(mask, run.Renderer.Read().LastPresentedSequence);
        Assert.IsFalse(run.Renderer.UserInterfaceUnavailable);

        async Task Show(Vector3 color, uint expected)
        {
            await Change(InterfacePanel(color), present: true);
            await AwaitScreen(expected);
        }

        async Task Remove(uint expected)
        {
            await Change(null, present: false);
            await AwaitScreen(expected);
        }

        async Task Change(InterfaceList? list, bool present)
        {
            var before = Snapshot();
            var started = Stopwatch.GetTimestamp();
            run.Renderer.SetUserInterface(list);
            D3D12ResourceSnapshot after;
            while ((after = Snapshot()).PresentFence <= before.PresentFence)
                await Task.Delay(1, run.Token);
            Console.WriteLine($"INTERFACE without a scene after {Stopwatch.GetElapsedTime(started, after.PresentTimestamp).TotalMilliseconds:0.0} ms");
            Assert.AreEqual(before.FrameSequence, after.FrameSequence);
            Assert.AreEqual(present, after.TryGetPass(GpuPassPlan.UserInterface, out _));
            Assert.IsTrue(after.TryGetPass(GpuPassPlan.SceneOutput, out _));
            Assert.IsFalse(after.TryGetPass(GpuPassPlan.Clear, out _));
        }

        D3D12ResourceSnapshot Snapshot()
        {
            D3D12ResourceSnapshot snapshot;
            while (!run.Renderer.TryReadResourceDiagnostics(out snapshot))
                run.Token.ThrowIfCancellationRequested();
            return snapshot;
        }

        async Task AwaitScreen(uint expected)
        {
            uint color;
            while ((color = ScreenColor(hwnd)) != expected)
            {
                if (run.Token.IsCancellationRequested)
                    Assert.Fail($"The window shows {color:x6} instead of {expected:x6}.");
                await Task.Delay(10, CancellationToken.None);
            }
        }

        static uint Screen(ReadOnlySpan<byte> rgba) => rgba[0] | (uint)rgba[1] << 8 | (uint)rgba[2] << 16;
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpChangingInterfaceNeitherSpendsNorDelaysTheRetryOfAFirstScene()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = deadline.Token;
        using var run = new VolumeRun();
        var runtime = run.Fixture.Runtime;
        var timing = new RuntimeTimingLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        var context = new EngineModuleContext(run.Fixture.Clock, timing, runtime.Reporter, runtime.StopControl);
        var rejected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0, signals = 0;
        var hooks = new GpuRetirementTestHooks(
            SignalFailure: (_, _) =>
            {
                Interlocked.Increment(ref signals);
                return null;
            },
            RejectPreparedPlan: sequence =>
            {
                if (sequence != 2 || Interlocked.Increment(ref attempts) != 1)
                    return false;
                rejected.TrySetResult();
                return true;
            });
        var title = $"Groundwork interface retry {Guid.NewGuid():N}";
        await using var window = new WindowsHostModule(new WindowsHostOptions(title, 361, 281, 32),
            runtime.UiWake, runtime.RuntimeOwnership);
        await using var renderer = new D3D12Renderer(window, runtime.RuntimeOwnership, run.Terrain, 1,
            QualificationDiagnostics with { SceneColorOutput = PlainSceneOutput }, true, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(10), hooks)
        {
            FirstContentTimestampForTests = () => 0, // The retry itself never expires.
        };
        try
        {
            await window.InitializeAsync(context, token);
            await window.StartAsync(token);
            await renderer.InitializeAsync(context, token);
            await renderer.StartAsync(token);
            var view = run.Terrain.View;
            Assert.AreEqual(RenderSubmissionResult.Accepted, renderer.TrySubmitVolumeMask(view, 1, Vector4.Zero));
            await AwaitStatus(renderer, state => state.LastPresentedSequence == 1, token);
            await run.Publish(1, cut: false, renderer);
            var generation = ((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Terrain.Generation;
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted,
                renderer.TrySubmitVolumeTerrain(generation, 2, VolumeCameraAt(view, 32, 4)));
            await rejected.Task.WaitAsync(token);

            // Draw and present signal once each. Six signals are three frames of the interface.
            var before = Volatile.Read(ref signals);
            for (var step = 0; Volatile.Read(ref signals) < before + 6; step++)
            {
                renderer.SetUserInterface(InterfacePanel(new(step % 2, 1, 0)));
                await Task.Delay(5, token);
            }
            Assert.AreEqual(1, Volatile.Read(ref attempts), "The interface must not repeat a rejected scene.");
            Assert.AreEqual(1UL, renderer.Read().LastPresentedSequence);

            // A wake for the scene wins although the interface goes on changing.
            typeof(D3D12Renderer).GetMethod("Wake", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(renderer, null);
            for (var step = 0; renderer.Read().LastPresentedSequence != 2; step++)
            {
                renderer.SetUserInterface(InterfacePanel(new(step % 2, 1, 0)));
                await Task.Delay(5, token);
            }
            Assert.AreEqual(2, Volatile.Read(ref attempts));
            await renderer.StopAsync(token);
            AssertCleanDiagnostics(renderer.ReadDiagnostics(), diagnosticsRequested: true);
        }
        finally
        {
            runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        }
    }
}
