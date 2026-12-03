using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpFrameTerrainPreparationKeepsFollowOnAndNewFramesSeparate()
    {
        var preparations = new List<bool>();
        var hooks = new GpuRetirementTestHooks { AfterTerrainConstantsPrepared = preparations.Add };
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            retirementHooks: hooks, twilightPreview: false);
        AssertPlanetAdapter(gpu.Adapter, true);

        var primary = new RenderScene(Matrix4x4.CreateTranslation(0, 0, -4), new(1, 0, 0, 1),
            Matrix4x4.Identity, 1, .1f, 20);
        var followOn = primary with
        {
            World = Matrix4x4.CreateTranslation(0, 0, -2),
            Tint = new(0, 1, 0, 1),
        };
        var frame = new RenderFrame(1, Vector4.Zero, primary);
        var single = GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
        Assert.HasCount(1, preparations);
        Assert.IsTrue(preparations[0]);
        Assert.IsTrue(single.ColorAt(32, 32).SequenceEqual(new byte[] { 255, 0, 0, 255 }));

        preparations.Clear();
        var combined = GpuDevice.RenderOffscreen(gpu, 64, 64, frame with { Sequence = 2 }, followOn);
        Assert.HasCount(2, preparations);
        Assert.IsTrue(preparations[0]);
        Assert.IsFalse(preparations[1]);
        Assert.IsTrue(combined.ColorAt(32, 32).SequenceEqual(new byte[] { 0, 255, 0, 255 }));
        Assert.IsLessThan(single.DepthAt(32, 32), combined.DepthAt(32, 32));

        preparations.Clear();
        var resized = GpuDevice.RenderOffscreen(gpu, 97, 63, frame with
        {
            Sequence = 3,
            Scene = primary with { Tint = new(0, 0, 1, 1) },
        });
        Assert.HasCount(1, preparations);
        Assert.IsTrue(preparations[0]);
        Assert.IsTrue(resized.ColorAt(48, 31).SequenceEqual(new byte[] { 0, 0, 255, 255 }));

        preparations.Clear();
        GpuDevice.RenderOffscreen(gpu, 97, 63, frame with { Sequence = 4, Scene = null });
        Assert.IsEmpty(preparations);
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }
}
