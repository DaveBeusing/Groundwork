using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SkyPrefilterGraphicsTests
{
    private static readonly RenderSky Sky = new(new(0, 4097, 0), -Vector3.UnitZ, Vector3.UnitY, 1f,
        4096, 4208, 40, 14, new(.0012f, .0026f, .005f), new(.002f),
        new(.0014f, .003f, .006f), new(.0024f), Vector3.Normalize(new(0, -.02f, -1)), 16, .009f, 42);

    [TestMethod]
    public void WarpFullRatePrefilterPairSurvivesOwnerHandoff()
    {
        using var session = new D3D12DeviceSession(new(true, true), useWarp: true);
        (nint Interior, nint Exterior) pair;
        nint root;
        OffscreenFrame expected;
        using (var first = Create(session))
        {
            expected = Ready(first);
            pair = first.SkyPrefilterGraphicsForTests;
            root = first.SkyPrefilterGraphicsRootForTests;
            Assert.AreNotEqual((nint)0, root);
            Assert.AreNotEqual((nint)0, pair.Interior);
            Assert.AreNotEqual((nint)0, pair.Exterior);
            Compare(expected, Read(first, 8), 64);
            Assert.AreEqual(pair, first.SkyPrefilterGraphicsForTests);
        }
        using var next = Create(session);
        Compare(expected, Read(next, 1), 64);
        Assert.AreEqual(pair, next.SkyPrefilterGraphicsForTests);
        Assert.AreEqual(root, next.SkyPrefilterGraphicsRootForTests);
        session.Dispose();
        AssertClean(next);
    }

    [TestMethod]
    [DataRow(unchecked((int)0x8007000E))]
    [DataRow(unchecked((int)0x887A0004))]
    [DataRow(unchecked((int)0x80070057))]
    public void WarpGraphicsRootFailurePreservesComputeAndUsesSolar(int failure)
    {
        using var session = new D3D12DeviceSession(new(true, true), useWarp: true);
        OffscreenFrame solar;
        using (var reference = Create(session, prefilter: false)) solar = Ready(reference);
        var attempts = 0;
        var hooks = new GpuRetirementTestHooks
        {
            DisableSkyAdaptiveRates = true,
            SkyPrefilterGraphicsRootCreationFailure = () => { attempts++; return failure; },
        };
        nint compute;
        using (var failed = Create(session, hooks: hooks))
        {
            Compare(solar, Read(failed, 1), 64);
            Compare(solar, Read(failed, 2), 64);
            Assert.AreEqual(1, attempts, "A failed optional root must not retry every frame.");
            Assert.AreEqual((nint)0, failed.SkyPrefilterGraphicsRootForTests);
            Assert.AreEqual(((nint)0, (nint)0), failed.SkyPrefilterGraphicsForTests);
            compute = failed.SkyPrefilterComputeForTests;
            Assert.AreNotEqual((nint)0, compute);
            Assert.AreEqual(0UL, failed.SkyPrefilterDispatchesForTests);
            Assert.AreEqual(2UL, failed.SkySolarTableDrawsForTests);
        }
        using var recovered = Create(session);
        _ = Read(recovered, 1);
        Assert.AreEqual(compute, recovered.SkyPrefilterComputeForTests);
        Assert.AreNotEqual((nint)0, recovered.SkyPrefilterGraphicsRootForTests);
        Assert.AreEqual(1UL, recovered.SkyPrefilterDispatchesForTests);
        session.Dispose();
        AssertClean(recovered);
    }

    [TestMethod]
    [DataRow(unchecked((int)0x8007000E))]
    [DataRow(unchecked((int)0x887A0004))]
    public void WarpPartialGraphicsFailureKeepsComputeAndUsesSolar(int failure)
    {
        using var session = new D3D12DeviceSession(new(true, true), useWarp: true);
        OffscreenFrame solar;
        using (var reference = Create(session, prefilter: false)) solar = Ready(reference);
        var attempts = 0;
        var hooks = new GpuRetirementTestHooks
        {
            DisableSkyAdaptiveRates = true,
            SkyPrefilterGraphicsCreationFailure = exterior =>
            {
                attempts++;
                return exterior ? failure : null;
            },
        };
        nint compute;
        using (var failed = Create(session, hooks: hooks))
        {
            Compare(solar, Read(failed, 1), 64);
            Compare(solar, Read(failed, 2), 64);
            Assert.AreEqual(2, attempts, "Prepare once, failing after the interior PSO exists.");
            Assert.AreEqual(((nint)0, (nint)0), failed.SkyPrefilterGraphicsForTests);
            compute = failed.SkyPrefilterComputeForTests;
            Assert.AreNotEqual((nint)0, compute);
            Assert.AreEqual(0UL, failed.SkyPrefilterDispatchesForTests);
            Assert.AreEqual(2UL, failed.SkySolarTableDrawsForTests);
        }
        using var recovered = Create(session);
        _ = Read(recovered, 1);
        Assert.AreEqual(compute, recovered.SkyPrefilterComputeForTests);
        Assert.AreNotEqual((nint)0, recovered.SkyPrefilterGraphicsForTests.Exterior);
        Assert.AreEqual(1UL, recovered.SkyPrefilterDispatchesForTests);
        session.Dispose();
        AssertClean(recovered);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaAdaptivePrefilterPreparesFullRateOnlyAfterExtentChange()
    {
        using var gpu = new GpuDevice(warp: false, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
            skyAtlasPrefilter: true, fuseTerrainSky: false);
        _ = Ready(gpu);
        Assert.IsGreaterThan(0UL, gpu.SkyVrsDispatchesForTests, "Exercise actual adaptive rendering.");
        Assert.AreEqual(((nint)0, (nint)0), gpu.SkyPrefilterGraphicsForTests);
        var firstFullRate = Read(gpu, 8, 65);
        var pair = gpu.SkyPrefilterGraphicsForTests;
        Assert.AreNotEqual((nint)0, pair.Interior);
        Assert.AreNotEqual((nint)0, pair.Exterior);
        _ = Read(gpu, 9);
        Compare(firstFullRate, Read(gpu, 10, 65), 65);
        Assert.AreEqual(pair, gpu.SkyPrefilterGraphicsForTests);
        AssertClean(gpu);
    }

    private static GpuDevice Create(D3D12DeviceSession session, bool prefilter = true,
        GpuRetirementTestHooks? hooks = null) => new(warp: true, enableDebugLayer: true, enableDred: true,
            session: session, retirementHooks: hooks ?? new() { DisableSkyAdaptiveRates = true },
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
            skyAtlasPrefilter: prefilter, fuseTerrainSky: false);

    private static OffscreenFrame Ready(GpuDevice gpu)
    {
        for (ulong sequence = 1; sequence <= 6; sequence++) _ = Read(gpu, sequence);
        return Read(gpu, 7);
    }

    private static OffscreenFrame Read(GpuDevice gpu, ulong sequence, int width = 64) =>
        GpuDevice.RenderOffscreen(gpu, width, 64, new RenderFrame(sequence, Vector4.Zero) { Sky = Sky });

    private static void Compare(OffscreenFrame expected, OffscreenFrame actual, int width)
    {
        for (var y = 0; y < 64; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.IsTrue(expected.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y)));
            Assert.AreEqual(expected.DepthAt(x, y), actual.DepthAt(x, y));
        }
    }

    private static void AssertClean(GpuDevice gpu)
    {
        Assert.IsTrue(gpu.DebugLayerEnabled);
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        Assert.IsNotNull(gpu.FinalDebugSummary);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Errors);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Corruption);
        Assert.AreEqual(0, gpu.FinalDebugSummary.LiveChildObjects);
        Assert.AreEqual(0, gpu.FinalDebugSummary.RetainedSessionPreviewObjects);
    }
}
