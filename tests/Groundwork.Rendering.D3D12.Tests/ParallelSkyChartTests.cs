using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpParallelSkyChartPreservesOrderedSamplesAndResidency() => VerifyParallelSkyChart(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaParallelSkyChartPreservesOrderedSamplesAndResidency() => VerifyParallelSkyChart(false);

    private static void VerifyParallelSkyChart(bool warp)
    {
        const int width = 320, height = 180;
        var surface = SkyFixture() with
        {
            EyeMeters = new(0, 4097, 0), AtmosphereRadiusMeters = 4208,
            RayleighHeightMeters = 40, AerosolHeightMeters = 14,
            SunDirection = Vector3.Normalize(new(0, -.02f, -1)),
        };
        var yaw = Quaternion.CreateFromAxisAngle(surface.Up, .17f);
        RenderSky[] states = [
            surface,
            surface with { Forward = Vector3.Transform(surface.Forward, yaw) },
            surface with { EyeMeters = new(0, 4198, 0) },
            surface with { EyeMeters = new(0, 0, 8192), SunDirection = Vector3.UnitX },
            surface with { SunDirection = -Vector3.UnitY },
            surface with { SunDirection = Vector3.Normalize(new(0, -.03f, -1)) },
        ];
        using var session = new D3D12DeviceSession(useWarp: warp);
        var reference = Capture(parallel: false, lastOwner: false);
        var candidate = Capture(parallel: true, lastOwner: false);
        var reattached = Capture(parallel: true, lastOwner: true);
        Assert.AreEqual(candidate.Pipelines, reattached.Pipelines, "The next owner must borrow the separate parallel PSO pair.");
        Assert.AreNotEqual((nint)0, candidate.Pipelines.Interior);
        Assert.AreNotEqual((nint)0, candidate.Pipelines.Exterior);
        Compare(reference.Frames, candidate.Frames);
        Compare(reference.Frames, reattached.Frames);

        (OffscreenFrame[] Frames, (nint Interior, nint Exterior) Pipelines) Capture(bool parallel, bool lastOwner)
        {
            var reject = false;
            using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
                session: session, retirementHooks: new(RejectRecordedPlan: _ => reject),
                twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
                skyAtlasPrefilter: true, fuseTerrainSky: false, skyFallbackAtlas: false,
                parallelSkyChart: parallel);
            AssertPlanetAdapter(gpu.Adapter, warp);
            ulong sequence = 0;
            Read(surface);
            for (var pending = 0; gpu.AtlasStagingForTests != 0 && pending < gpu.AtlasResourcesForTests.Length; pending++)
                Read(surface);
            Assert.AreEqual((nint)0, gpu.AtlasStagingForTests);
            var frames = states.Select(Read).ToList();
            var submitted = gpu.SkyPrefilterDispatchesForTests;
            var parallelSubmitted = gpu.SkyParallelChartDispatchesForTests;
            var reused = gpu.SkyPrefilterReusesForTests;
            reject = true;
            Assert.Throws<InvalidOperationException>(() => Read(states[^1] with { EyeMeters = new(0, 4100, 0) }));
            Assert.AreEqual(submitted, gpu.SkyPrefilterDispatchesForTests);
            Assert.AreEqual(parallelSubmitted, gpu.SkyParallelChartDispatchesForTests);
            reject = false;
            frames.Add(Read(states[^1]));
            Assert.AreEqual(reused + 1, gpu.SkyPrefilterReusesForTests);
            Assert.AreEqual(submitted, gpu.SkyPrefilterDispatchesForTests);
            frames.Add(Read(states[^1] with { EyeMeters = new(0, 4100, 0) }));
            Assert.AreEqual(submitted + 1, gpu.SkyPrefilterDispatchesForTests);
            Assert.AreEqual(parallel ? gpu.SkyPrefilterDispatchesForTests : 0UL, gpu.SkyParallelChartDispatchesForTests,
                "Every submitted candidate chart must use the parallel kernel; serial fallback cannot pass this comparison.");
            Assert.IsGreaterThan(0UL, gpu.SkyPrefilterDecodeReusesForTests);
            Assert.IsGreaterThan(0UL, gpu.SkyExteriorChartDrawsForTests);
            Assert.IsNull(gpu.CaptureDred());
            var pipelines = gpu.SkyParallelChartPipelinesForTests;
            if (lastOwner)
                session.Dispose();
            gpu.Dispose();
            if (lastOwner)
                AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
            else if (gpu.DebugLayerEnabled)
            {
                Assert.IsNotNull(gpu.FinalDebugSummary);
                Assert.AreEqual(0UL, gpu.FinalDebugSummary.Errors);
                Assert.AreEqual(0UL, gpu.FinalDebugSummary.Corruption);
            }
            return (frames.ToArray(), pipelines);

            OffscreenFrame Read(RenderSky sky) => GpuDevice.RenderOffscreen(gpu, width, height,
                new RenderFrame(++sequence, Vector4.Zero) { Sky = sky });
        }

        static void Compare(OffscreenFrame[] expected, OffscreenFrame[] actual)
        {
            Assert.HasCount(expected.Length, actual);
            for (var frame = 0; frame < expected.Length; frame++)
            {
                var maximum = 0;
                var worst = (X: 0, Y: 0, Channel: 0);
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var reference = expected[frame].ColorAt(x, y);
                    var candidate = actual[frame].ColorAt(x, y);
                    Assert.AreEqual(reference[3], candidate[3], $"Alpha in state {frame} at {x},{y}.");
                    Assert.AreEqual(expected[frame].DepthAt(x, y), actual[frame].DepthAt(x, y));
                    for (var channel = 0; channel < 3; channel++)
                    {
                        var difference = Math.Abs(reference[channel] - candidate[channel]);
                        if (difference > maximum)
                        {
                            maximum = difference;
                            worst = (x, y, channel);
                        }
                    }
                }
                Console.WriteLine($"Parallel chart state {frame}: maximum RGB byte difference {maximum} at {worst}.");
                Assert.IsLessThanOrEqualTo(1, maximum, $"Parallel chart state {frame} differs at {worst}.");
            }
        }
    }
}
