using System.Numerics;
using System.Reflection;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly bool[] ExpectedSunlitPipelineReuse = [false, false, true, true, true, true];
    [TestMethod]
    public void WarpDirectSunlitPipelinesSwitchAndSurviveSessionHandoff()
    {
        using var session = new D3D12DeviceSession(new(true, true), useWarp: true);
        var reuse = new List<bool>();
        byte[]? day = null, night = null;
        var basis = SkyFixture() with { EyeMeters = new(0, 4097, 0) };
        for (var owner = 0; owner < 3; owner++)
        {
            using var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
                session: session, twilightPreview: true, skyLookupPrototype: false, skySolarTable: false,
                retirementHooks: new(AfterSkyPipelineReady: (_, _, hit) => reuse.Add(hit)));
            ulong sequence = 0;
            for (var round = 0; round < 2; round++)
            {
                var dark = GpuDevice.RenderOffscreen(gpu, 96, 64, new RenderFrame(++sequence, Vector4.Zero)
                    { Sky = basis with { SunDirection = -Vector3.UnitY } });
                Assert.IsFalse(gpu.SkySunlitSelectedForTests);
                var darkPixels = SkyLookupPixels(dark, 96, 64);
                night ??= darkPixels;
                CollectionAssert.AreEqual(night, darkPixels);
                var lit = GpuDevice.RenderOffscreen(gpu, 96, 64, new RenderFrame(++sequence, Vector4.Zero) { Sky = basis });
                Assert.IsTrue(gpu.SkySunlitSelectedForTests);
                var litPixels = SkyLookupPixels(lit, 96, 64);
                day ??= litPixels;
                CollectionAssert.AreEqual(day, litPixels);
                GpuDevice.RenderOffscreen(gpu, 96, 64, new RenderFrame(++sequence, Vector4.Zero));
                Assert.IsFalse(gpu.SkySunlitSelectedForTests, "A sky-off recording must clear the diagnostic selection.");
                if (owner == 2 && round == 0)
                    session.Dispose(); // The attached owner keeps both independent COM pairs.
            }
            gpu.Dispose();
            if (owner == 2)
                AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
            else
                AssertSkyLookupSharedOwnerDiagnostics(gpu);
        }
        CollectionAssert.AreEqual(ExpectedSunlitPipelineReuse, reuse);
    }

    [TestMethod]
    public void WarpDirectSunlitUnexpectedFailureReleasesRootBeforeRetry()
    {
        var attempts = 0;
        using var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: false,
            retirementHooks: new() { SkySunlitPipelineCreationFailure = () => ++attempts == 1 ? unchecked((int)0x80070057) : null });
        var prepare = typeof(GpuDevice).GetMethod("TryPrepareSunlitSkyPipeline", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<bool>>(gpu);
        Assert.Throws<GpuNativeException>(() => prepare());
        Assert.IsTrue(prepare());
        Assert.AreEqual(2, attempts);
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }

    [TestMethod]
    [DataRow(unchecked((int)0x8007000E))]
    [DataRow(unchecked((int)0x887A0004))]
    public void WarpDirectSunlitUnavailableKeepsOriginalFallback(int failure)
    {
        var attempts = 0;
        using var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: false,
            retirementHooks: new() { SkySunlitPipelineCreationFailure = () => { attempts++; return failure; } });
        var frame = GpuDevice.RenderOffscreen(gpu, 96, 64, new RenderFrame(1, Vector4.Zero)
            { Sky = SkyFixture() with { EyeMeters = new(0, 4097, 0) } });
        Assert.IsFalse(gpu.SkySunlitSelectedForTests);
        Assert.AreNotEqual((nint)0, gpu.SkyLookupPipelineHandlesForTests.Graphics);
        Assert.AreEqual(1f, frame.DepthAt(48, 32));
        GpuDevice.RenderOffscreen(gpu, 96, 64, new RenderFrame(2, Vector4.Zero)
            { Sky = SkyFixture() with { EyeMeters = new(0, 4097, 0) } });
        Assert.AreEqual(1, attempts, "A failed specialization must not retry on every frame.");
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }
}
