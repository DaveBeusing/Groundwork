using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void WarpFrameSkyPreparationKeepsFramesExtentsAndMasksFresh(bool preview, bool lookup)
    {
        var preparations = 0;
        var reject = false;
        var hooks = new GpuRetirementTestHooks(RejectRecordedPlan: _ => reject)
        { AfterSkyConstantsPrepared = () => preparations++ };
        using var gpu = Create(hooks);
        var sky = SkyFixture();
        ulong sequence = 0;
        Verify(sky, 64, 48, false);
        Verify(sky with { SunDirection = Vector3.UnitY, StarSeed = 20261111 }, 64, 48, false);
        Verify(sky with { SunRadiance = 3 }, 97, 63, lookup);
        Verify(sky, 97, 63, false);

        var before = preparations;
        GpuDevice.RenderOffscreen(gpu, 97, 63, new RenderFrame(++sequence, Vector4.Zero));
        Assert.AreEqual(before, preparations, "A sky-disabled frame must not prepare constants.");
        reject = true;
        Assert.ThrowsExactly<InvalidOperationException>(() => GpuDevice.RenderOffscreen(gpu, 97, 63,
            new RenderFrame(++sequence, Vector4.Zero) { Sky = sky }));
        Assert.AreEqual(before + 1, preparations);
        reject = false;
        Verify(sky, 97, 63, false);
        Assert.IsNull(gpu.CaptureDred());

        GpuDevice Create(GpuRetirementTestHooks? observed = null) =>
            new(warp: true, enableDebugLayer: true, enableDred: true, retirementHooks: observed,
                twilightPreview: preview, skyLookupPrototype: lookup, skySolarTable: false);

        void Verify(RenderSky input, int width, int height, bool mask)
        {
            if (lookup) gpu.SetSkyLookupFallbackMaskForTests(mask);
            var before = preparations;
            var frame = new RenderFrame(++sequence, Vector4.Zero) { Sky = input };
            var actual = GpuDevice.RenderOffscreen(gpu, width, height, frame);
            Assert.AreEqual(before + 1, preparations, "Each new frame prepares its own sky exactly once.");
            using var reference = Create();
            if (lookup) reference.SetSkyLookupFallbackMaskForTests(mask);
            var expected = GpuDevice.RenderOffscreen(reference, width, height, frame);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.IsTrue(actual.ColorAt(x, y).SequenceEqual(expected.ColorAt(x, y)));
                Assert.AreEqual(expected.DepthAt(x, y), actual.DepthAt(x, y));
            }
        }
    }
}
