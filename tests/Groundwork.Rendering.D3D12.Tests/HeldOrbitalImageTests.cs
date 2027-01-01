using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public unsafe void HeldOrbitalImageBelongsToTheWindowOfTheImmediatePredecessor()
    {
        using var session = new D3D12DeviceSession();
        object window = new(), other = new();
        session.Attach(out _, out _);
        Assert.IsFalse(session.FollowsRetiredOrbitalPresent(window));
        var finished = session.CurrentAttachmentStamp;
        session.Detach();
        session.ConfirmRetiredOrbitalPresent(finished, window);
        session.Attach(out _, out _);
        Assert.IsTrue(session.FollowsRetiredOrbitalPresent(window));
        Assert.IsFalse(session.FollowsRetiredOrbitalPresent(other));
        session.Detach();
        session.Attach(out _, out _);
        Assert.IsFalse(session.FollowsRetiredOrbitalPresent(window));
        session.Detach();
    }

    [TestMethod]
    [DataRow(true, true, false)]
    [DataRow(true, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, true, true)]
    public async Task WarpHeldOrbitalImageLeavesNoFrameWithoutGround(bool presentScene, bool hold, bool changeInterface)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = timeout.Token;
        using var run = new VolumeRun();
        var runtime = run.Fixture.Runtime;
        var timing = new RuntimeTimingLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        var context = new EngineModuleContext(run.Fixture.Clock, timing, runtime.Reporter, runtime.StopControl);
        var orbitRuntime = CreateRuntime(timing);
        var orbitContext = new EngineModuleContext(TimeProvider.System, timing, orbitRuntime.Reporter, orbitRuntime.StopControl);
        var presents = new D3D12NativePresentTrace(16);
        var diagnostics = QualificationDiagnostics with
        {
            NativePresentTrace = presents,
            SceneColorOutput = changeInterface ? PlainSceneOutput : null,
        };
        using var session = new D3D12DeviceSession(diagnostics, useWarp: true, reuseDirectQueue: true);
        var title = $"Groundwork held image {Guid.NewGuid():N}";
        await using var window = new WindowsHostModule(new WindowsHostOptions(title, 360, 280, 32),
            runtime.UiWake, runtime.RuntimeOwnership);
        var view = run.Terrain.ChangeView(PlanetLocalFrame.Create(default), 2);
        try
        {
            await window.InitializeAsync(context, token);
            await window.StartAsync(token);
            var hwnd = FindWindow(null, title);
            Assert.AreNotEqual(nint.Zero, hwnd);
            Assert.IsTrue(SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x0013)); // Topmost, unchanged extent and focus.
            var orbitColor = new Vector4(1, 0, 0, 1);
            var orbitPixel = 0x0000ffu;
            if (changeInterface)
            {
                // The tone curve of the output stays out of this color.
                orbitColor = new(0.25f, 0, 0, 1);
                orbitPixel = (uint)MathF.Round(GpuDevice.EncodeSceneColor(new(0.25f, 0, 0), 1).X * 255);
            }
            var mesh = new RenderMeshInstance(RenderMesh.Create(
                [new(-2, -2, 8), new(2, -2, 8), new(0, 2, 8)], [0, 1, 2]), Vector3.Zero);
            var empty = new RenderMeshInstance(RenderMesh.Create([], []), Vector3.Zero);
            await using (var orbit = D3D12Renderer.CreateWithSessionMeshes(window, orbitRuntime.RuntimeOwnership,
                new(mesh, empty), session))
            {
                await orbit.InitializeAsync(orbitContext, token);
                await orbit.StartAsync(token);
                RenderScene? scene = presentScene
                    ? new(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, MathF.PI / 3, 0.1f, 100) : null;
                Assert.AreEqual(RenderSubmissionResult.Accepted, orbit.TrySubmit(new RenderFrame(1, orbitColor, scene)));
                await AwaitStatus(orbit, state => state.LastPresentedSequence == 1, token);
                await AwaitScreen(orbitPixel);
                if (changeInterface)
                {
                    orbit.SetUserInterface(InterfacePanel(Vector3.UnitZ));
                    await AwaitScreen(0xff0000);
                }
                await orbit.StopAsync(token);
            }

            await using var volume = D3D12Renderer.CreateWithSessionVolumeTerrain(window, runtime.RuntimeOwnership,
                run.Terrain, view.RendererEpoch, session);
            Assert.IsFalse(volume.TryHoldOrbitalImage(view, 2), "The renderer is not running yet.");
            await volume.InitializeAsync(context, token);
            await volume.StartAsync(token);
            var orbitPresents = presents.Read(out _).Length;
            Assert.IsFalse(volume.TryHoldOrbitalImage(view, 0));
            Assert.IsFalse(volume.TryHoldOrbitalImage(view with { RendererEpoch = view.RendererEpoch + 1 }, 2));
            var maskColor = new Vector4(0, 0, 1, 1);
            if (hold && presentScene)
            {
                Assert.IsTrue(volume.TryHoldOrbitalImage(view, 2));
                Assert.IsFalse(volume.TryHoldOrbitalImage(view, 3), "One hold confirms one view.");
            }
            else
            {
                if (hold)
                    Assert.IsFalse(volume.TryHoldOrbitalImage(view, 2), "No orbital scene is in the window.");
                Assert.AreEqual(RenderSubmissionResult.Accepted, volume.TrySubmitVolumeMask(view, 2, maskColor));
                await AwaitStatus(volume, state => state.LastPresentedSequence == 2, token);
                Assert.IsFalse(volume.TryHoldOrbitalImage(view, 3), "This renderer has already presented.");
            }

            if (changeInterface)
            {
                // The interface of the preceding renderer stays until this one gets its own or none.
                await AwaitScreen(0xff0000);
                volume.SetUserInterface(null);
                await AwaitScreen(orbitPixel);
                // The image of the preceding renderer stays below an interface of this one. Nothing else is drawn.
                volume.SetUserInterface(InterfacePanel(Vector3.UnitY));
                await AwaitScreen(0x00ff00);
                volume.SetUserInterface(InterfacePanel(Vector3.UnitZ));
                await AwaitScreen(0xff0000);
                volume.SetUserInterface(null);
                await AwaitScreen(orbitPixel);
                var drawn = presents.Read(out _).Length;
                Assert.AreEqual(orbitPresents + 4, drawn);
                orbitPresents = drawn;
                Assert.AreEqual(0UL, volume.Read().LastAcceptedSequence);
                Assert.IsFalse(run.Terrain.CanRequestMask(view), "The hold stays confirmed.");
            }

            await run.Publish(1, cut: false, volume);
            Assert.IsTrue(run.Terrain.Statistics.MovementHeld);
            var held = hold && presentScene;
            Assert.AreEqual(held ? 0UL : 2UL, volume.Read().LastPresentedSequence);
            Assert.HasCount(orbitPresents + (held ? 0 : 1), presents.Read(out _));
            // The window shows the globe until the ground arrives. The mask replaces it with a frame without ground.
            await AwaitScreen(held ? orbitPixel : 0xff0000u);

            var generation = ((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Terrain.Generation;
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted, volume.TrySubmitVolumeTerrain(generation, 4,
                VolumeCameraAt(view, 32, 4) with { ClearColor = new(0, 1, 0, 1) }));
            await AwaitStatus(volume, state => state.LastPresentedSequence == 4, token);
            Assert.HasCount(orbitPresents + (held ? 1 : 2), presents.Read(out _));
            Assert.IsFalse(volume.TryHoldOrbitalImage(view, 5));

            // Later view changes use the ordinary mask again.
            var next = run.Terrain.ChangeView(view.Frame, view.RendererEpoch);
            Assert.IsFalse(volume.TryHoldOrbitalImage(next, 5));
            Assert.AreEqual(RenderSubmissionResult.Accepted, volume.TrySubmitVolumeMask(next, 5, maskColor));
            await AwaitStatus(volume, state => state.LastPresentedSequence == 5, token);
            // The session retains its queue between renderers. End it first, so the last renderer leaves no object.
            session.Dispose();
            await volume.StopAsync(token);
            AssertCleanDiagnostics(volume.ReadDiagnostics(), diagnosticsRequested: true);

            async Task AwaitScreen(uint expected)
            {
                uint color;
                while ((color = ScreenColor(hwnd)) != expected)
                {
                    if (token.IsCancellationRequested)
                        Assert.Fail($"The window shows {color:x6} instead of {expected:x6}.");
                    await Task.Delay(10, CancellationToken.None);
                }
                // The composed image must also stay.
                await Task.Delay(100, token);
                Assert.AreEqual(expected, ScreenColor(hwnd));
            }
        }
        finally
        {
            orbitRuntime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
            runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        }
    }

    // Reads one composed pixel near the corner of the client area as 0x00bbggrr. No fixture mesh covers it.
    private static uint ScreenColor(nint hwnd)
    {
        var point = new ScreenPoint { X = 4, Y = 4 };
        Assert.IsTrue(ClientToScreen(hwnd, ref point));
        var screen = GetDC(0);
        Assert.AreNotEqual(nint.Zero, screen);
        try { return GetPixel(screen, point.X, point.Y); }
        finally { _ = ReleaseDC(0, screen); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint
    {
        internal int X;
        internal int Y;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint hwnd, ref ScreenPoint point);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint hwnd, nint context);

    [LibraryImport("gdi32.dll")]
    private static partial uint GetPixel(nint context, int x, int y);
}
