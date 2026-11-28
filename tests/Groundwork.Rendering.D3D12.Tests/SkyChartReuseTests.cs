using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpReusesOnlyTheLastSubmittedSkyChart() => VerifySkyChartReuse(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaReusesOnlyTheLastSubmittedSkyChart() => VerifySkyChartReuse(false);

    private static void VerifySkyChartReuse(bool warp)
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ATLAS_PREFILTER") != "1")
            Assert.Inconclusive("Run the experimental chart fixture with the prefilter enabled.");
        ulong rejected = 0;
        using var owner = new AtlasOwner(warp, hooks: new GpuRetirementTestHooks(
            RejectRecordedPlan: sequence => sequence == rejected));
        ulong sequence = 1;
        Draw();
        CompleteAtlasUpload(owner, ref sequence);
        Draw();
        Assert.AreEqual(1UL, owner.Gpu.SkyPrefilterDispatchesForTests);
        ulong reuse = owner.Gpu.SkyPrefilterReusesForTests;

        Draw();
        Assert.AreEqual(reuse + 1, owner.Gpu.SkyPrefilterReusesForTests);

        var changedSun = Vector3.Normalize(new Vector3(0, -.03f, -1));
        rejected = ++sequence;
        Assert.AreEqual(GpuFrameSubmitResult.Rejected, owner.Draw(rejected, changedSun));
        Assert.AreEqual(1UL, owner.Gpu.SkyPrefilterDispatchesForTests);
        Draw();
        Assert.AreEqual(reuse + 2, owner.Gpu.SkyPrefilterReusesForTests);

        Draw(changedSun);
        Assert.AreEqual(2UL, owner.Gpu.SkyPrefilterDispatchesForTests);
        Draw(changedSun);
        Assert.AreEqual(reuse + 3, owner.Gpu.SkyPrefilterReusesForTests);
        Draw();
        Assert.AreEqual(3UL, owner.Gpu.SkyPrefilterDispatchesForTests);
        Assert.IsNull(owner.Gpu.CaptureDred());
        owner.Dispose();
        AssertCleanDiagnostics(new(owner.Gpu.Adapter, owner.Gpu.DebugLayerEnabled, owner.Gpu.DredEnabled,
            owner.Gpu.FinalDebugSummary, null), true);

        void Draw(Vector3? sun = null)
        {
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, owner.Draw(++sequence, sun));
            owner.Wait();
        }
    }
}
