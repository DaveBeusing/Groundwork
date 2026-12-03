using System.Numerics;
using Groundwork.Core;
using Groundwork.Platform.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public async Task WarpPropMeasurementPublishesLastFrameWithoutAnotherSubmission()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        using var run = new VolumeRun(editable: true, openFloor: true);
        var runtime = run.Fixture.Runtime;
        var limit = TimeSpan.FromSeconds(10);
        var context = new EngineModuleContext(run.Fixture.Clock, new RuntimeTimingLimits(limit, limit, limit),
            runtime.Reporter, runtime.StopControl);
        await using var window = new WindowsHostModule(new WindowsHostOptions($"Groundwork prop measurement {Guid.NewGuid():N}",
            TerrainWidth, TerrainHeight, 32), runtime.UiWake, runtime.RuntimeOwnership);
        await using var renderer = new D3D12Renderer(window, runtime.RuntimeOwnership, run.Terrain, 1,
            QualificationDiagnostics with { EnablePropMeasurements = true }, true, TimeSpan.FromSeconds(15), null, null);
        Assert.IsFalse(renderer.TryReadPropMeasurement(out _));
        try
        {
            await window.InitializeAsync(context, token);
            await window.StartAsync(token);
            await renderer.InitializeAsync(context, token);
            await renderer.StartAsync(token);
            Assert.AreEqual(RenderSubmissionResult.Accepted, renderer.TrySubmitVolumeMask(run.Terrain.View, 1, Vector4.Zero));
            await AwaitStatus(renderer, state => state.LastPresentedSequence == 1, token);
            D3D12PropMeasurement sample;
            while (!renderer.TryReadPropMeasurement(out sample)) await Task.Delay(10, token);
            Assert.AreEqual(1UL, sample.Epoch);
            Assert.AreEqual(1UL, sample.Sequence);
            Assert.AreEqual(D3D12PropMeasurementStatus.Retired, sample.Status);
            Assert.IsGreaterThan(0UL, sample.CompletedFence);
            Assert.IsNotNull(sample.FrameGpuMicroseconds);
            Assert.AreEqual(0d, sample.PropGpuMicroseconds);
            await renderer.StopAsync(token);
            Assert.IsTrue(renderer.TryReadPropMeasurement(out var stopped));
            Assert.AreEqual(sample, stopped);
        }
        finally { runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation); }
    }
}
