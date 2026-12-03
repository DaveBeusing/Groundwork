using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropMeasurementNativeTests
{
    [TestMethod]
    public void WarpMeasurementsPreservePixelsAndRetireCoherentBoundedSamples()
    {
        var baseline = Render(false);
        var instrumented = Render(true);
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                Assert.IsTrue(baseline.ColorAt(x, y).SequenceEqual(instrumented.ColorAt(x, y)));
                Assert.AreEqual(baseline.DepthAt(x, y), instrumented.DepthAt(x, y));
            }
    }

    private static OffscreenFrame Render(bool enabled)
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        props.Publish(new(new Guid("4601ac86-e628-46f1-8b7d-e458ce31618a"), 1, 1, 1), [default]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
        OffscreenFrame image;
        using (gpu)
        {
            if (enabled) gpu.EnablePropMeasurements(17);
            Assert.IsFalse(gpu.TryCollectPropMeasurement(out _));
            gpu.PropStream = props;
            var view = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, 0.1f, 100, new(0.8f, 0.8f, 0.8f, 0.6f), Vector4.Zero);
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            image = GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
            for (ulong sequence = 2; sequence <= 9; sequence++)
                image = GpuDevice.RenderOffscreen(gpu, 64, 64, frame with { Sequence = sequence });
            if (enabled)
            {
                ulong previousFence = 0;
                for (ulong sequence = 1; sequence <= 8; sequence++)
                {
                    Assert.IsTrue(gpu.TryCollectPropMeasurement(out var sample));
                    Assert.AreEqual(17UL, sample.Epoch);
                    Assert.AreEqual(sequence, sample.Sequence);
                    Assert.AreEqual(D3D12PropMeasurementStatus.Retired, sample.Status);
                    Assert.IsGreaterThan(previousFence, sample.CompletedFence);
                    previousFence = sample.CompletedFence;
                    Assert.IsGreaterThan(0UL, sample.TimestampFrequency);
                    Assert.IsNotNull(sample.FrameGpuMicroseconds);
                    Assert.IsNotNull(sample.PropGpuMicroseconds);
                    Assert.IsGreaterThanOrEqualTo(0d, sample.PropGpuMicroseconds.Value);
                    Assert.IsGreaterThanOrEqualTo(sample.PropGpuMicroseconds.Value, sample.FrameGpuMicroseconds.Value);
                    Assert.AreEqual(48L, sample.SourceCpuBytes);
                    Assert.IsGreaterThan(0L, sample.ScratchCpuBytes);
                    Assert.IsGreaterThan(sample.SourceCpuBytes + sample.ResidentCpuBytes + sample.PendingCpuBytes + sample.ScratchCpuBytes,
                        sample.RetainedCpuUpperBoundBytes);
                    Assert.IsGreaterThan(0L, sample.MeasurementCpuUpperBoundBytes);
                    Assert.AreEqual(384, sample.MeasurementReadbackBytes);
                    if (sequence > 1) Assert.AreEqual(0L, sample.RenderOwnerAllocatedBytes);
                }
                Assert.IsTrue(gpu.TryCollectPropMeasurement(out var dropped));
                Assert.AreEqual(9UL, dropped.Sequence);
                Assert.AreEqual(1UL, dropped.DroppedSamples);
                Assert.AreEqual(D3D12PropMeasurementStatus.Unavailable, dropped.Status);
                Assert.IsNull(dropped.FrameGpuMicroseconds);
                Assert.IsNull(dropped.PropGpuMicroseconds);
                Assert.IsFalse(gpu.TryCollectPropMeasurement(out _));
                GpuDevice.RenderOffscreen(gpu, 64, 64, frame with { Sequence = 10 });
                Assert.IsTrue(gpu.TryCollectPropMeasurement(out var resumed));
                Assert.AreEqual(10UL, resumed.Sequence);
                Assert.AreEqual(1UL, resumed.DroppedSamples);
                Assert.AreEqual(D3D12PropMeasurementStatus.Retired, resumed.Status);
            }
            else Assert.IsFalse(gpu.TryCollectPropMeasurement(out _));
        }
        Assert.IsNotNull(gpu.FinalDebugSummary);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Errors);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Corruption);
        return image;
    }
}
