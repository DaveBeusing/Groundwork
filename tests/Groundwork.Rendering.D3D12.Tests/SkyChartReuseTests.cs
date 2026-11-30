using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpReusesOnlyTheLastSubmittedSkyChart() => VerifySkyChartReuse(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaReusesOnlyTheLastSubmittedSkyChart() => VerifySkyChartReuse(false);

    [TestMethod]
    public void WarpYawReusesOnlyResidentInteriorDecodeRows()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ATLAS_PREFILTER") != "1")
            Assert.Inconclusive("Run the experimental chart fixture with the prefilter enabled.");
        ulong rejected = 0;
        using var owner = new AtlasOwner(true, hooks: new GpuRetirementTestHooks(
            RejectRecordedPlan: sequence => sequence == rejected));
        ulong sequence = 1;
        Assert.AreEqual(GpuFrameSubmitResult.Submitted, owner.Draw(sequence));
        owner.Wait();
        CompleteAtlasUpload(owner, ref sequence);
        var sky = SkyFixture() with
        {
            EyeMeters = new(0, 4097, 0), AtmosphereRadiusMeters = 4208,
            RayleighHeightMeters = 40, AerosolHeightMeters = 14,
            SunDirection = Vector3.Normalize(new(0, -.02f, -1)),
        };
        Read(sky);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .17f);
        var yaw = sky with { Forward = Vector3.Transform(sky.Forward, rotation),
            Up = Vector3.Transform(sky.Up, rotation) };
        ulong dispatches = owner.Gpu.SkyPrefilterDispatchesForTests;
        ulong decodeReuses = owner.Gpu.SkyPrefilterDecodeReusesForTests;
        var actual = Read(yaw);
        Assert.AreEqual(dispatches + 1, owner.Gpu.SkyPrefilterDispatchesForTests);
        Assert.AreEqual(decodeReuses + 1, owner.Gpu.SkyPrefilterDecodeReusesForTests);

        // A rejected eye change must neither replace the resident rows nor its key.
        rejected = sequence + 1;
        Assert.Throws<InvalidOperationException>(() => Read(yaw with { EyeMeters = new(0, 4100, 0) }));
        Assert.AreEqual(decodeReuses + 1, owner.Gpu.SkyPrefilterDecodeReusesForTests);
        Assert.AreEqual(dispatches + 1, owner.Gpu.SkyPrefilterDispatchesForTests);
        Read(sky);
        Assert.AreEqual(decodeReuses + 2, owner.Gpu.SkyPrefilterDecodeReusesForTests);

        // Exterior clears the last interior decode row. Reentry must refresh all
        // rows; its output is an independent full-dispatch reference for yaw.
        Read(sky with { EyeMeters = new(0, 4300, 0) });
        Assert.AreEqual(dispatches + 3, owner.Gpu.SkyPrefilterDispatchesForTests);
        var expected = Read(yaw);
        Assert.AreEqual(dispatches + 4, owner.Gpu.SkyPrefilterDispatchesForTests);
        Assert.AreEqual(decodeReuses + 2, owner.Gpu.SkyPrefilterDecodeReusesForTests);
        for (int y = 0; y < 180; y++)
        for (int x = 0; x < 320; x++)
            Assert.IsTrue(actual.ColorAt(x, y).SequenceEqual(expected.ColorAt(x, y)), $"RGBA at {x},{y}");
        var changedSun = yaw with { SunDirection = Vector3.Normalize(new(0, -.03f, -1)) };
        Read(changedSun);
        Assert.AreEqual(dispatches + 5, owner.Gpu.SkyPrefilterDispatchesForTests);
        Read(changedSun with { EyeMeters = new(0, 4100, 0) });
        Assert.AreEqual(dispatches + 6, owner.Gpu.SkyPrefilterDispatchesForTests);
        Assert.AreEqual(decodeReuses + 2, owner.Gpu.SkyPrefilterDecodeReusesForTests);
        Assert.IsNull(owner.Gpu.CaptureDred());
        owner.Dispose();
        AssertCleanDiagnostics(new(owner.Gpu.Adapter, owner.Gpu.DebugLayerEnabled, owner.Gpu.DredEnabled,
            owner.Gpu.FinalDebugSummary, null), true);

        OffscreenFrame Read(RenderSky input) => GpuDevice.RenderOffscreen(owner.Gpu, 320, 180,
            new RenderFrame(++sequence, Vector4.Zero) { Sky = input });
    }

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
