using System.Numerics;
using System.Text.Json;
using Groundwork.Core;
using Groundwork.Platform.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(false)]
    [DataRow(true)]
    public async Task WarpFrameMeasurementPublishesLastFrameWithSharedPropQueries(bool props)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        using var run = new VolumeRun(editable: true, openFloor: true);
        var runtime = run.Fixture.Runtime;
        var limit = TimeSpan.FromSeconds(10);
        var context = new EngineModuleContext(run.Fixture.Clock, new RuntimeTimingLimits(limit, limit, limit), runtime.Reporter, runtime.StopControl);
        var frames = new D3D12FrameMeasurementTrace(16);
        var native = new GpuOrbitalCaptureTrace(16);
        await using var window = new WindowsHostModule(new WindowsHostOptions($"Groundwork frame measurement {Guid.NewGuid():N}", TerrainWidth, TerrainHeight, 32), runtime.UiWake, runtime.RuntimeOwnership);
        await using var renderer = new D3D12Renderer(window, runtime.RuntimeOwnership, run.Terrain, 1,
            QualificationDiagnostics with { EnablePropMeasurements = props, FrameMeasurements = frames,
                OrbitalCapture = native, NativePresentTrace = new(16) }, true, TimeSpan.FromSeconds(15), null, null);
        try
        {
            await window.InitializeAsync(context, token); await window.StartAsync(token);
            await renderer.InitializeAsync(context, token); await renderer.StartAsync(token);
            Assert.AreEqual(RenderSubmissionResult.Accepted, renderer.TrySubmitVolumeMask(run.Terrain.View, 1, Vector4.Zero));
            await AwaitStatus(renderer, state => state.LastPresentedSequence == 1, token);
            D3D12FrameMeasurement sample;
            while (!frames.TryRead(out sample)) await Task.Delay(10, token);
            Assert.AreEqual(1UL, sample.Sequence);
            Assert.IsTrue(sample.IsComplete);
            Assert.IsGreaterThan(0L, sample.OwnerLifetime); Assert.IsGreaterThan(0L, sample.SwapChainLifetime);
            Assert.IsFalse(sample.ReadbackRecorded);
            Assert.IsFalse(sample.OrbitalCaptureBound, "The volume mask does not request orbital recording.");
            Console.WriteLine("FRAME MEASUREMENT " + JsonSerializer.Serialize(sample));
            Assert.AreEqual(props, renderer.TryReadPropMeasurement(out var prop));
            if (props)
            {
                Assert.AreEqual(sample.DrawFence, prop.CompletedFence);
                Assert.AreEqual(384, prop.MeasurementReadbackBytes, "Both options share the original eight six-query slots.");
            }
            await renderer.StopAsync(token);
            Assert.IsFalse(frames.TryRead(out _), "The last retired sample is published once without another frame.");
            Assert.AreEqual(0L, frames.DroppedCount);
        }
        finally { runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation); }
    }
}
