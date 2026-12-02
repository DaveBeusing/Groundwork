using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SkyRateGraphicsTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(0)]
    [DataRow(unchecked((int)0x8007000E))]
    [DataRow(unchecked((int)0x887A0004))]
    public void NvidiaFusedOwnerAcquiresRateGraphicsOnlyForStandalone(int failure)
    {
        const int width = 160, height = 96;
        var sky = new RenderSky(new(0, 4097, 0), -Vector3.UnitZ, Vector3.UnitY, 1f,
            4096, 4208, 40, 14, new(.0012f, .0026f, .005f), new(.002f),
            new(.0014f, .003f, .006f), new(.0024f), Vector3.Normalize(new(0, -.02f, -1)), 16, .009f, 42);
        using var session = new D3D12DeviceSession(new(true, true), useWarp: false);
        using (var upload = new GpuDevice(warp: false, enableDebugLayer: true, enableDred: true,
            session: session, twilightPreview: true, skyLookupPrototype: false,
            skySolarTable: true, skyAtlasPrefilter: false, fuseTerrainSky: false))
            for (ulong sequence = 1; sequence <= 7; sequence++)
                _ = Read(upload, new(sequence, Vector4.Zero) { Sky = sky });

        OffscreenFrame fullRate;
        using (var reference = new GpuDevice(warp: false, enableDebugLayer: true, enableDred: true,
            session: session, twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
            skyAtlasPrefilter: true, fuseTerrainSky: false,
            retirementHooks: new() { DisableSkyAdaptiveRates = true }))
            fullRate = Read(reference, new(1, Vector4.Zero) { Sky = sky });

        var mesh = RenderMesh.CreateWithTerrainNormals(
            [new(-1f, -.9f, -3), new(.3f, -.9f, -3), new(-.35f, .9f, -3)],
            [0, 1, 2], [0xff28be50, 0xff505ae8, 0xffbad04a], [0, 0, 0]);
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 20);
        var attempts = 0;
        ulong rejected = 0;
        var hooks = new GpuRetirementTestHooks(RejectRecordedPlan: sequence => sequence == rejected)
        {
            SkyRateGraphicsCreationFailure = exterior =>
            {
                attempts++;
                return exterior && failure != 0 ? failure : null;
            },
        };
        using var gpu = new GpuDevice(warp: false, enableDebugLayer: true, enableDred: true,
            session: session, region: new([new(mesh, Vector3.Zero)]), retirementHooks: hooks,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
            skyAtlasPrefilter: true, fuseTerrainSky: true);
        RenderFrame frame = new(1, Vector4.Zero, scene) { Sky = sky };
        var fused = Read(gpu, frame);
        Assert.AreEqual(1UL, gpu.SkyFusedTerrainDrawsForTests);
        Assert.AreEqual(0, attempts);
        Assert.AreEqual((nint)0, gpu.SkyPrefilterGraphicsRootForTests);
        Assert.AreEqual(((nint)0, (nint)0), gpu.SkyRateGraphicsForTests);
        var classifier = gpu.SkyClassifierForTests;
        Assert.AreNotEqual((nint)0, classifier.Root);
        Assert.AreNotEqual((nint)0, classifier.Compute);
        Assert.AreNotEqual((nint)0, classifier.Image);

        var standalone = Read(gpu, frame with { Sequence = 2, Scene = null });
        Compare(fullRate, standalone, tolerance: 1);
        Assert.AreEqual(2, attempts);
        Assert.AreNotEqual((nint)0, gpu.SkyPrefilterGraphicsRootForTests);
        Assert.AreEqual(classifier, gpu.SkyClassifierForTests);
        Assert.AreEqual(failure != 0, gpu.SkyRateGraphicsForTests.Interior == 0);
        Assert.AreEqual(failure != 0, gpu.SkyRateGraphicsForTests.Exterior == 0);
        Assert.AreEqual(failure == 0 ? 1UL : 0UL, gpu.SkyAdaptiveSingleDrawsForTests);
        if (failure != 0)
            Assert.AreNotEqual((nint)0, gpu.SkyPrefilterGraphicsForTests.Interior);

        // A rejected changed view cannot publish classifier/chart cache state.
        rejected = 3;
        var changed = sky with { SunDirection = Vector3.Normalize(new(0, -.03f, -1)) };
        Assert.Throws<InvalidOperationException>(() => Read(gpu,
            frame with { Sequence = 3, Scene = null, Sky = changed }));
        Compare(fused, Read(gpu, frame with { Sequence = 4 }), tolerance: 0);
        Compare(standalone, Read(gpu, frame with { Sequence = 5, Scene = null }), tolerance: 0);
        Assert.AreEqual(classifier, gpu.SkyClassifierForTests);
        Assert.AreEqual(2, attempts, "Reuse successful pairs; do not retry failed optional graphics.");
        session.Dispose();
        Assert.IsTrue(gpu.DebugLayerEnabled);
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        Assert.IsNotNull(gpu.FinalDebugSummary);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Errors);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Corruption);
        Assert.AreEqual(0, gpu.FinalDebugSummary.LiveChildObjects);
        Assert.AreEqual(0, gpu.FinalDebugSummary.RetainedSessionPreviewObjects);

        static OffscreenFrame Read(GpuDevice owner, RenderFrame input) =>
            GpuDevice.RenderOffscreen(owner, width, height, input);
        static void Compare(OffscreenFrame expected, OffscreenFrame actual, int tolerance)
        {
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                for (var channel = 0; channel < 3; channel++)
                    Assert.IsLessThanOrEqualTo(tolerance,
                        Math.Abs(expected.ColorAt(x, y)[channel] - actual.ColorAt(x, y)[channel]));
                Assert.AreEqual(expected.ColorAt(x, y)[3], actual.ColorAt(x, y)[3]);
                Assert.AreEqual(expected.DepthAt(x, y), actual.DepthAt(x, y));
            }
        }
    }
}
