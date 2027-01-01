using System.Numerics;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task WarpHeldTerrainImageLeavesNoEmptyFrameBetweenViews(bool hold)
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
            await AwaitScreen(0x0000ff);
            Assert.IsFalse(volume.TryHoldTerrainImage(view, 3), "The view has not changed.");

            // The camera frame may still wait or be in flight when the view changes.
            var generation = Generation();
            Assert.AreEqual(RenderSubmissionResult.Accepted, volume.TrySubmitVolumeCamera(generation, 3,
                VolumeCameraAt(view, 32, 4) with { ClearColor = new(1, 0, 0, 1) }));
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
                Assert.IsFalse(volume.TryHoldTerrainImage(next, 5), "The mask already confirmed this view.");
            }

            await run.Publish(2, cut: false, volume);
            Assert.IsTrue(run.Terrain.Statistics.MovementHeld);
            Assert.AreEqual(RenderSubmissionResult.InvalidFrame,
                volume.TrySubmitVolumeCamera(generation, 6, VolumeCameraAt(view, 32, 4)), "The old view cannot return.");
            await AwaitScreen(hold ? 0x0000ffu : 0xff0000u);
            var before = presents.Read(out _).Length;
            await ShowTerrain(next, 7, new(0, 1, 0, 1));
            await AwaitScreen(0x00ff00);
            Assert.HasCount(before + 1, presents.Read(out _));

            // A further change still accepts the ordinary mask.
            var last = run.Terrain.ChangeView(view.Frame, view.RendererEpoch);
            Assert.AreEqual(RenderSubmissionResult.Accepted, volume.TrySubmitVolumeMask(last, 8, maskColor));
            await AwaitStatus(volume, state => state.LastPresentedSequence == 8, token);
            await volume.StopAsync(token);
            AssertCleanDiagnostics(volume.ReadDiagnostics(), diagnosticsRequested: true);

            ulong Generation() => ((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Terrain.Generation;

            async Task ShowTerrain(VolumeViewIdentity current, ulong sequence, Vector4 clear)
            {
                Assert.AreEqual(MeshReplacementSubmissionResult.Accepted, volume.TrySubmitVolumeTerrain(Generation(), sequence,
                    VolumeCameraAt(current, 32, 4) with { ClearColor = clear }));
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
