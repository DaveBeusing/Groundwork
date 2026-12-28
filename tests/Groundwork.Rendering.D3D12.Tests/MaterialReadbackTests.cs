using System.Numerics;
using Groundwork.Core;
using Groundwork.Platform.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public async Task MaterialPublicReadbackBindsOnlyRequestedRetiredVolumeFrame(bool warp)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        using var run = new VolumeRun(openFloor: true);
        var runtime = run.Fixture.Runtime;
        var timing = new RuntimeTimingLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        var context = new EngineModuleContext(run.Fixture.Clock, timing, runtime.Reporter, runtime.StopControl);
        await using var window = new WindowsHostModule(new WindowsHostOptions($"Groundwork material readback {Guid.NewGuid():N}",
            TerrainWidth, TerrainHeight, 32), runtime.UiWake, runtime.RuntimeOwnership);
        var trace = new D3D12NativePresentTrace(64);
        var completion = new TaskCompletionSource<D3D12MaterialFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var renderer = new D3D12Renderer(window, runtime.RuntimeOwnership, run.Terrain, 1,
            QualificationDiagnostics with { EnableResourceSnapshots = true, NativePresentTrace = trace }, warp,
            TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(10), null);
        renderer.ConfigureMaterialPresentReadback(1, sequence => sequence == 2, frame => completion.SetResult(frame));
        Assert.ThrowsExactly<InvalidOperationException>(() => renderer.ConfigureMaterialPresentReadback(1, _ => true, _ => { }));
        try
        {
            await window.InitializeAsync(context, token);
            await window.StartAsync(token);
            await renderer.InitializeAsync(context, token);
            await renderer.StartAsync(token);
            Assert.AreEqual(RenderSubmissionResult.Accepted, renderer.TrySubmitVolumeMask(run.Terrain.View, 1, Vector4.Zero));
            await AwaitStatus(renderer, state => state.LastPresentedSequence == 1, token);
            Assert.IsFalse(completion.Task.IsCompleted);
            await run.Publish(1, cut: false, renderer);
            using var installed = run.Terrain.TryRead();
            Assert.IsNotNull(installed);
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted,
                renderer.TrySubmitVolumeTerrain(installed.Info.Generation, 2, VolumeCameraAt(run.Terrain.View, 32, 7)));
            var frame = await completion.Task.WaitAsync(token);
            Assert.AreEqual(2UL, frame.Sequence);
            Assert.AreEqual(frame.Width * frame.Height * 4, frame.Color.Length);
            Assert.AreEqual(frame.Width * frame.Height, frame.Depth.Length);
            Assert.IsGreaterThan(0L, frame.RendererOwner);
            Assert.IsGreaterThan(0L, frame.SwapChainLifetime);
            Assert.IsGreaterThan(frame.DrawFence, frame.PresentFence);
            Assert.IsGreaterThan(0UL, frame.DrawFence);
            Assert.IsTrue(frame.Depth.ToArray().Any(value => value < 1));
            await renderer.StopAsync(token);
            AssertPlanetAdapter(renderer.ReadDiagnostics().Adapter, warp);
            AssertCleanDiagnostics(renderer.ReadDiagnostics(), diagnosticsRequested: true);
            var calls = trace.Read(out var dropped);
            Assert.AreEqual(0L, dropped);
            var call = calls.Single(item => item.SwapChainLifetime == frame.SwapChainLifetime && item.QueueFence == frame.PresentFence);
            Assert.AreEqual(0, call.HResult);
            Assert.AreEqual(Environment.ProcessId, call.ProcessId);
            Assert.IsGreaterThan(0UL, call.WindowHandle);
            // Managed pixels remain owned and readable after the native resource shutdown.
            Assert.AreEqual(frame.Width * frame.Height, frame.Depth.Length);
        }
        finally { runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation); }
    }
}
