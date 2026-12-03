using System.Numerics;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpParallelSkyChartPreservesOrderedSamplesAndResidency() => VerifyParallelSkyChart(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaParallelSkyChartPreservesOrderedSamplesAndResidency() => VerifyParallelSkyChart(false);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaParallelSkyChartPreserves1080pSpaceAndLimb() => VerifyParallelSkyChart(false, 1920, 1080, true);

    [TestMethod]
    public void WarpParallelSkyChartPreservesOutwardViews() => VerifyParallelSkyChart(true, 321, 181, true);

    [TestMethod]
    [DataRow(3.12f, 320, 180)]
    [DataRow(1.1f, 640, 32)]
    public void WarpParallelSkyChartPreservesWideProjections(float fieldOfView, int width, int height) =>
        VerifyParallelSkyChart(true, width, height, true, fieldOfView);

    private static void VerifyParallelSkyChart(bool warp, int width = 320, int height = 180,
        bool exteriorSpace = false, float? exteriorFieldOfView = null)
    {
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
        if (exteriorSpace)
        {
            var orbit = surface with { EyeMeters = new(0, 0, 8192), VerticalFieldOfView = exteriorFieldOfView ?? 1.1f };
            states = [
                orbit with { Forward = Vector3.Normalize(new(.55f, 0, -1)), SunDirection = Vector3.UnitX },
                orbit with { Forward = Vector3.UnitZ, SunDirection = Vector3.UnitX },
                orbit with { Forward = Vector3.Normalize(new(.55f, 0, -1)), SunDirection = -Vector3.UnitZ },
                orbit with { Forward = Vector3.UnitZ, SunDirection = Vector3.UnitZ },
                orbit with { Forward = Vector3.Normalize(new(.7f, 0, -1)), SunDirection = Vector3.Normalize(new(1, .02f, 0)) },
                orbit with { Forward = Vector3.Normalize(new(1, 0, 1)), SunDirection = Vector3.UnitX },
            ];
        }
        using var session = new D3D12DeviceSession(useWarp: warp);
        var reference = Capture(parallel: false, lastOwner: false);
        var candidate = Capture(parallel: true, lastOwner: false);
        var reattached = Capture(parallel: true, lastOwner: true);
        Assert.AreEqual(candidate.Pipeline, reattached.Pipeline, "The next owner must borrow the separate exterior parallel PSO.");
        Assert.AreNotEqual((nint)0, candidate.Pipeline);
        Compare(reference.Frames, candidate.Frames);
        Compare(reference.Frames, reattached.Frames);

        (OffscreenFrame[] Frames, nint Pipeline) Capture(bool parallel, bool lastOwner)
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
            if (parallel)
            {
                Assert.AreNotEqual((nint)0, gpu.SkyParallelChartPipelineForTests,
                    "The session near owner must prewarm the exterior PSO before its first far frame.");
                Assert.AreEqual(0UL, gpu.SkyParallelChartDispatchesForTests);
                Assert.IsTrue(session.CaptureRetainedDebugObjects().Preview.Any(item =>
                    item.Kind == D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_PIPELINESTATE &&
                    item.Name.Contains(":Atlas:ParallelChart:0|", StringComparison.Ordinal)),
                    "The session must identify its retained compute PSO as a pipeline, not a root signature.");
            }
            var prewarmed = gpu.SkyParallelChartPipelineForTests;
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
            var exteriorStates = (ulong)states.Count(state => state.EyeMeters.Length() > state.AtmosphereRadiusMeters + 1);
            Assert.AreEqual(parallel ? exteriorStates : 0UL, gpu.SkyParallelChartDispatchesForTests,
                "Only the exterior state must use the parallel kernel; interior views retain their serial kernel.");
            if (!exteriorSpace)
                Assert.IsGreaterThan(0UL, gpu.SkyPrefilterDecodeReusesForTests);
            if (parallel)
                Assert.AreEqual(prewarmed, gpu.SkyParallelChartPipelineForTests,
                    "The first exterior frame must not create another compute pipeline.");
            Assert.IsGreaterThan(0UL, gpu.SkyExteriorChartDrawsForTests);
            Assert.IsNull(gpu.CaptureDred());
            var pipeline = gpu.SkyParallelChartPipelineForTests;
            var captureRoot = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_PARALLEL_CAPTURE_DIR");
            if (!string.IsNullOrWhiteSpace(captureRoot))
            {
                var directory = Path.Combine(captureRoot, $"{warp}-{width}-{height}-{exteriorSpace}-{parallel}-{lastOwner}");
                Directory.CreateDirectory(directory);
                for (var index = 0; index < frames.Count; index++)
                    WriteFusedSkyCapture(Path.Combine(directory, $"frame-{index}.bin.gz"), frames[index], width, height);
            }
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
            return (frames.ToArray(), pipeline);

            OffscreenFrame Read(RenderSky sky) => GpuDevice.RenderOffscreen(gpu, width, height,
                new RenderFrame(++sequence, Vector4.Zero) { Sky = sky });
        }

        void Compare(OffscreenFrame[] expected, OffscreenFrame[] actual)
        {
            Assert.HasCount(expected.Length, actual);
            for (var frame = 0; frame < expected.Length; frame++)
            {
                var maximum = 0;
                var alphaMismatches = 0;
                var depthMismatches = 0;
                var worst = (X: 0, Y: 0, Channel: 0);
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var reference = expected[frame].ColorAt(x, y);
                    var candidate = actual[frame].ColorAt(x, y);
                    if (reference[3] != candidate[3])
                        alphaMismatches++;
                    if (expected[frame].DepthAt(x, y) != actual[frame].DepthAt(x, y))
                        depthMismatches++;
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
                Assert.AreEqual(0, alphaMismatches, $"Sky alpha in state {frame}.");
                Assert.AreEqual(0, depthMismatches, $"Sky depth in state {frame}.");
                Assert.IsLessThanOrEqualTo(1, maximum, $"Parallel chart state {frame} differs at {worst}.");
            }
        }
    }
}
