using System.Numerics;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    public async Task WarpHeldTerrainImageLeavesNoEmptyFrameBetweenViews(bool hold, bool minimizedEdit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = timeout.Token;
        using var run = new VolumeRun();
        var runtime = run.Fixture.Runtime;
        var timing = new RuntimeTimingLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        var context = new EngineModuleContext(run.Fixture.Clock, timing, runtime.Reporter, runtime.StopControl);
        var presents = new D3D12NativePresentTrace(16);
        using var session = new D3D12DeviceSession(QualificationDiagnostics with { NativePresentTrace = presents },
            useWarp: true, reuseDirectQueue: true);
        var title = $"Groundwork held terrain {Guid.NewGuid():N}";
        await using var window = new WindowsHostModule(new WindowsHostOptions(title, 360, 280, 32),
            runtime.UiWake, runtime.RuntimeOwnership);
        var view = run.Terrain.ChangeView(PlanetLocalFrame.Create(default), 1);
        // The fixture wall fills the window. Its color 0x5a9050 is tinted red, then green. Only the mask is pure blue.
        var maskColor = new Vector4(0, 0, 1, 1);
        try
        {
            await window.InitializeAsync(context, token);
            await window.StartAsync(token);
            var hwnd = FindWindow(null, title);
            Assert.AreNotEqual(nint.Zero, hwnd);
            Assert.IsTrue(SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x0013)); // Topmost, unchanged extent and focus.
            await using var volume = D3D12Renderer.CreateWithSessionVolumeTerrain(window, runtime.RuntimeOwnership,
                run.Terrain, view.RendererEpoch, session);
            Assert.IsFalse(volume.TryHoldTerrainImage(view, 1), "The renderer is not running yet.");
            await volume.InitializeAsync(context, token);
            await volume.StartAsync(token);
            Assert.IsFalse(volume.TryHoldTerrainImage(view, 1), "No terrain is in the window.");
            Assert.AreEqual(RenderSubmissionResult.Accepted, volume.TrySubmitVolumeMask(view, 1, maskColor));
            await AwaitStatus(volume, state => state.LastPresentedSequence == 1, token);
            await run.Publish(1, cut: false, volume);
            await ShowTerrain(view, 2, new(1, 0, 0, 1));
            await AwaitScreen(0x00005a);
            Assert.IsFalse(volume.TryHoldTerrainImage(view, 3), "The view has not changed.");

            // The camera frame may still wait or be in flight when the view changes.
            var generation = Generation();
            Assert.AreEqual(RenderSubmissionResult.Accepted, volume.TrySubmitVolumeCamera(generation, 3,
                VolumeCameraAt(view, 32, 4) with { Tint = new(1, 0, 0, 1) }));
            var next = run.Terrain.ChangeView(view.Frame, view.RendererEpoch);
            Assert.IsFalse(volume.TryHoldTerrainImage(view, 4), "The old view is revoked.");
            Assert.IsFalse(volume.TryHoldTerrainImage(next, 3), "The sequence is used.");
            if (hold)
            {
                Assert.IsTrue(volume.TryHoldTerrainImage(next, 4));
                Assert.IsFalse(volume.TryHoldTerrainImage(next, 5), "One hold confirms one view.");
            }
            else
            {
                Assert.IsTrue(volume.TrySubmitVolumeMask(next, 4, maskColor) is
                    RenderSubmissionResult.Accepted or RenderSubmissionResult.Replaced);
                await AwaitStatus(volume, state => state.LastPresentedSequence == 4, token);
                Assert.IsFalse(volume.TryHoldTerrainImage(next, 5), "The mask is the last image.");
            }

            if (minimizedEdit)
            {
                var width = volume.Read().AppliedWidth;
                Assert.IsTrue(SetWindowPos(hwnd, 0, 0, 0, 480, 340, 0x0016));
                await AwaitStatus(volume, state => state.AppliedWidth != width, token);
                Assert.IsTrue(ShowWindowAsync(hwnd, 6)); // SW_MINIMIZE
                await AwaitStatus(volume, state => state.Surface != RenderSurfaceState.Drawable, token);
            }
            await run.Publish(2, cut: minimizedEdit, volume);
            Assert.IsTrue(run.Terrain.Statistics.MovementHeld);
            Assert.AreEqual(MeshReplacementSubmissionResult.StaleGeneration, volume.TrySubmitVolumeTerrain(Generation(), 4,
                VolumeCameraAt(next, 32, 4)), "The sequence belongs to the hold or the mask.");
            Assert.AreEqual(RenderSubmissionResult.InvalidFrame,
                volume.TrySubmitVolumeCamera(generation, 6, VolumeCameraAt(view, 32, 4)), "The old view cannot return.");
            if (minimizedEdit)
            {
                Assert.IsTrue(ShowWindowAsync(hwnd, 9)); // SW_RESTORE
                await AwaitStatus(volume, state => state.Surface == RenderSurfaceState.Drawable, token);
            }
            else
                await AwaitScreen(hold ? 0x00005au : 0xff0000u);
            var before = presents.Read(out _).Length;
            await ShowTerrain(next, 7, new(0, 1, 0, 1));
            await AwaitScreen(0x009000);
            if (!minimizedEdit) // A restored window may be probed with test presents.
                Assert.HasCount(before + 1, presents.Read(out _));

            if (minimizedEdit)
            {
                // Stopping settles a hold whose terrain never arrives.
                Assert.IsTrue(volume.TryHoldTerrainImage(run.Terrain.ChangeView(view.Frame, view.RendererEpoch), 8));
                await volume.StopAsync(token);
                AssertCleanDiagnostics(volume.ReadDiagnostics(), diagnosticsRequested: true);
                return;
            }

            // A further change still accepts the ordinary mask, and a mask is not held as terrain.
            var last = run.Terrain.ChangeView(view.Frame, view.RendererEpoch);
            Assert.AreEqual(RenderSubmissionResult.Accepted, volume.TrySubmitVolumeMask(last, 8, maskColor));
            await AwaitStatus(volume, state => state.LastPresentedSequence == 8, token);
            Assert.IsFalse(volume.TryHoldTerrainImage(run.Terrain.ChangeView(view.Frame, view.RendererEpoch), 9));
            await volume.StopAsync(token);
            AssertCleanDiagnostics(volume.ReadDiagnostics(), diagnosticsRequested: true);

            ulong Generation() => ((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Terrain.Generation;

            async Task ShowTerrain(VolumeViewIdentity current, ulong sequence, Vector4 tint)
            {
                Assert.AreEqual(MeshReplacementSubmissionResult.Accepted, volume.TrySubmitVolumeTerrain(Generation(), sequence,
                    VolumeCameraAt(current, 32, 4) with { Tint = tint }));
                await AwaitStatus(volume, state => state.LastPresentedSequence == sequence, token);
            }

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
            runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        }
    }
}
