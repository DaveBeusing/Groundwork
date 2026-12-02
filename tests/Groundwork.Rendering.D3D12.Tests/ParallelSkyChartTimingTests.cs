using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaParallelSkyChartCollectsInterleaved1080pKernelTimings()
    {
        var airMode = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_TIMING") == "1";
        if (!airMode && Environment.GetEnvironmentVariable("GROUNDWORK_SKY_PARALLEL_TIMING") != "1")
            Assert.Inconclusive("Opt into the isolated parallel-chart kernel diagnostic explicitly.");
        const int count = 400, warmup = 40;
        var surface = SkyFixture() with
        {
            EyeMeters = new(0, 4097, 0), AtmosphereRadiusMeters = 4208,
            RayleighHeightMeters = 40, AerosolHeightMeters = 14,
            SunDirection = Vector3.Normalize(new(0, -.02f, -1)),
        };
        using var serial = new ParallelChartTimingOwner(parallel: airMode, airOnly: airMode ? false : null);
        serial.Warm(surface);
        using var parallel = new ParallelChartTimingOwner(parallel: true, airOnly: airMode ? true : null);
        parallel.Warm(surface);
        AssertPlanetAdapter(serial.Gpu.Adapter, false);
        AssertPlanetAdapter(parallel.Gpu.Adapter, false);
        Assert.AreEqual(serial.Gpu.Adapter, parallel.Gpu.Adapter);
        var phases = new[]
        {
            (Name: "surface", Sky: surface),
            (Name: "ascent", Sky: surface with { EyeMeters = new(0, 4198, 0) }),
            (Name: "orbit", Sky: surface with { EyeMeters = new(0, 0, 8192), SunDirection = Vector3.UnitX }),
        };
        var samples = new List<object>(2 * count * phases.Length);
        var summaries = new List<object>();
        foreach (var phase in phases)
        {
            var serialFrames = new List<SkyGpuTiming>(count);
            var parallelFrames = new List<SkyGpuTiming>(count);
            for (var index = -warmup; index < count; index++)
            {
                var radial = Vector3.Normalize(phase.Sky.EyeMeters);
                var viewRotation = Quaternion.CreateFromAxisAngle(phase.Sky.Up, .0005f * index);
                var sunRotation = Quaternion.CreateFromAxisAngle(phase.Sky.Up, .00005f * index);
                var sky = phase.Sky with
                {
                    EyeMeters = phase.Sky.EyeMeters + radial * (4f * index / count),
                    Forward = Vector3.Transform(phase.Sky.Forward, viewRotation),
                    SunDirection = Vector3.Transform(phase.Sky.SunDirection, sunRotation),
                };
                if ((index & 1) == 0)
                {
                    Sample(serial, serialFrames, airMode ? "original" : "serial");
                    Sample(parallel, parallelFrames, airMode ? "air-only" : "parallel");
                }
                else
                {
                    Sample(parallel, parallelFrames, airMode ? "air-only" : "parallel");
                    Sample(serial, serialFrames, airMode ? "original" : "serial");
                }

                void Sample(ParallelChartTimingOwner owner, List<SkyGpuTiming> frames, string variant)
                {
                    var timing = owner.Draw(sky);
                    Assert.IsTrue(timing.HasSky);
                    Assert.IsGreaterThan(0UL, timing.ComputeEdges.AtlasStart);
                    Assert.IsGreaterThanOrEqualTo(timing.FrameStart, timing.ComputeEdges.AtlasStart);
                    Assert.IsGreaterThanOrEqualTo(timing.ComputeEdges.AtlasStart, timing.ComputeEdges.AtlasEnd);
                    Assert.IsGreaterThanOrEqualTo(timing.ComputeEdges.AtlasEnd, timing.PassEdges.DrawStart);
                    Assert.IsGreaterThanOrEqualTo(timing.PassEdges.DrawStart, timing.PassEdges.DrawEnd);
                    Assert.IsGreaterThanOrEqualTo(timing.PassEdges.DrawEnd, timing.FrameEnd);
                    Assert.AreEqual(0UL, timing.ComputeEdges.VrsStart);
                    Assert.AreEqual(0UL, timing.ComputeEdges.VrsEnd);
                    if (index >= 0)
                    {
                        frames.Add(timing);
                        samples.Add(new { phase = phase.Name, index, variant, sky, owner.Sequence, owner.RetiredFence,
                            timing, compute = timing.ComputeEdges });
                    }
                }
            }
            Summarize(airMode ? "original" : "serial", serialFrames);
            Summarize(airMode ? "air-only" : "parallel", parallelFrames);

            void Summarize(string variant, List<SkyGpuTiming> frames)
            {
                Assert.HasCount(count, frames);
                var chart = frames.Select(t => (t.ComputeEdges.AtlasEnd - t.ComputeEdges.AtlasStart) * 1_000_000d / t.Frequency).ToArray();
                var draw = frames.Select(t => (t.PassEdges.DrawEnd - t.PassEdges.DrawStart) * 1_000_000d / t.Frequency).ToArray();
                summaries.Add(new { phase = phase.Name, variant, samples = frames.Count,
                    chartP95 = Percentile(chart, .95), chartP99 = Percentile(chart, .99),
                    drawP95 = Percentile(draw, .95), drawP99 = Percentile(draw, .99),
                    frameP95 = Percentile(frames.Select(t => t.FrameMicroseconds).ToArray(), .95),
                    frameP99 = Percentile(frames.Select(t => t.FrameMicroseconds).ToArray(), .99) });
            }
        }
        if (airMode)
        {
            Assert.AreEqual(0UL, serial.Gpu.SkyAirOnlyChartDispatchesForTests);
            Assert.IsGreaterThan(0UL, parallel.Gpu.SkyAirOnlyChartDispatchesForTests);
        }
        Assert.AreEqual(airMode ? (ulong)(count + warmup) : 0UL, serial.Gpu.SkyParallelChartDispatchesForTests);
        Assert.AreEqual((ulong)(count + warmup), parallel.Gpu.SkyParallelChartDispatchesForTests);
        Assert.IsNull(serial.Gpu.CaptureDred());
        Assert.IsNull(parallel.Gpu.CaptureDred());
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("GROUNDWORK_SKY_PARALLEL_OUTPUT") ??
            Path.Combine("artifacts", "parallel-sky-chart", DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture)));
        Directory.CreateDirectory(output);
        var options = new JsonSerializerOptions { IncludeFields = true, WriteIndented = true };
        File.WriteAllText(Path.Combine(output, "kernel-samples.json"), JsonSerializer.Serialize(samples, options));
        var summary = new { serial.Gpu.Adapter, width = 1920, height = 1080, count, warmup,
            protocol = airMode ? "interleaved-surface-layer-air-only-chart-isolation-v1" : "interleaved-exterior-ordered8-kernel-v1",
            exteriorParallelBothArms = airMode, adaptiveRates = false, fused = false,
            airOnlyEligibility = "Altitude at most one Rayleigh scale height",
            limitation = "Isolated G-on kernel comparison. Both owners disable VRS through a test hook; no game, fused path, display, CPU, or acceptance claim.",
            serialDispatches = serial.Gpu.SkyPrefilterDispatchesForTests,
            parallelDispatches = parallel.Gpu.SkyParallelChartDispatchesForTests, summaries };
        var json = JsonSerializer.Serialize(summary, options);
        File.WriteAllText(Path.Combine(output, "kernel-summary.json"), json);
        Console.WriteLine(json);
        Console.WriteLine($"Parallel chart kernel evidence: {output}");
        // D3D12CreateDevice shares one native device across these owners. The
        // first release must not label the still-live comparison owner a leak.
        parallel.Dispose();
        serial.Dispose();
        AssertCleanDiagnostics(new(serial.Gpu.Adapter, serial.Gpu.DebugLayerEnabled, serial.Gpu.DredEnabled,
            serial.Gpu.FinalDebugSummary, null), true);

        static double Percentile(double[] values, double percentile)
        {
            Array.Sort(values);
            return values[(int)Math.Ceiling(values.Length * percentile) - 1];
        }
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaParallelSkySpaceCollects1080pDrawTimings()
    {
        var airMode = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_FUSED_TIMING") == "1";
        if (!airMode && Environment.GetEnvironmentVariable("GROUNDWORK_SKY_PARALLEL_TIMING") != "1")
            Assert.Inconclusive("Opt into the isolated draw diagnostic explicitly.");
        const int count = 400, warmup = 40;
        var orbit = SkyFixture() with
        {
            EyeMeters = new(0, 0, 8192), AtmosphereRadiusMeters = 4208,
            RayleighHeightMeters = 40, AerosolHeightMeters = 14,
            SunDirection = Vector3.UnitX, VerticalFieldOfView = 1.1f,
        };
        var phases = airMode ? new[]
        {
            (Name: "surface", Sky: orbit with { EyeMeters = new(0, 4097, 0), Forward = -Vector3.UnitZ, VerticalFieldOfView = .65f }),
            (Name: "ascent", Sky: orbit with { EyeMeters = new(0, 4198, 0), Forward = -Vector3.UnitZ, VerticalFieldOfView = .65f }),
            (Name: "exterior", Sky: orbit),
        } : new[]
        {
            (Name: "limb-and-space", Sky: orbit with { Forward = Vector3.Normalize(new(.55f, 0, -1)) }),
            (Name: "space", Sky: orbit with { Forward = Vector3.UnitZ }),
        };
        var rows = new List<object>(count * 4 * phases.Length);
        var summaries = new List<object>();
        object? adapter = null;
        foreach (var phase in phases)
        foreach (var shadows in airMode ? new[] { false, true } : new[] { false })
        for (var arm = 0; arm < 4; arm++)
        {
            var useParallel = arm is 1 or 2;
            using var owner = new ParallelChartTimingOwner(airMode || useParallel, adaptiveRates: true,
                airOnly: airMode ? useParallel : null, fused: airMode);
            owner.Warm(phase.Sky, shadows);
            adapter ??= owner.Gpu.Adapter;
            AssertPlanetAdapter(owner.Gpu.Adapter, false);
            var samples = new List<SkyGpuTiming>(count);
            for (var index = -warmup; index < count; index++)
            {
                var rotation = Quaternion.CreateFromAxisAngle(phase.Sky.Up, .0005f * index);
                var sky = phase.Sky with
                {
                    EyeMeters = phase.Sky.EyeMeters + Vector3.Normalize(phase.Sky.EyeMeters) * (4f * index / count),
                    Forward = Vector3.Transform(phase.Sky.Forward, rotation),
                };
                var timing = owner.Draw(sky, shadows);
                Assert.IsGreaterThan(0UL, owner.Gpu.SkyVrsBytesForTests);
                Assert.IsGreaterThan(0UL, timing.ComputeEdges.VrsStart);
                Assert.IsGreaterThanOrEqualTo(timing.ComputeEdges.AtlasEnd, timing.ComputeEdges.VrsStart);
                Assert.IsGreaterThanOrEqualTo(timing.ComputeEdges.VrsStart, timing.ComputeEdges.VrsEnd);
                Assert.IsGreaterThanOrEqualTo(timing.ComputeEdges.VrsEnd, timing.PassEdges.DrawStart);
                if (index >= 0)
                {
                    samples.Add(timing);
                    rows.Add(new { phase = phase.Name, shadows, arm, variant = useParallel ? (airMode ? "air-only" : "parallel") : "original", index, sky,
                        timestampUtc = DateTime.UtcNow, hostTimestamp = Stopwatch.GetTimestamp(),
                        owner.Sequence, owner.RetiredFence, timing, compute = timing.ComputeEdges });
                }
            }
            summaries.Add(new { phase = phase.Name, shadows, arm, variant = useParallel ? (airMode ? "air-only" : "parallel") : "original", samples = samples.Count,
                airOnlyDispatches = owner.Gpu.SkyAirOnlyChartDispatchesForTests, fusedDraws = owner.Gpu.SkyFusedTerrainDrawsForTests,
                chartP95 = Quantile(samples.Select(t => (t.ComputeEdges.AtlasEnd - t.ComputeEdges.AtlasStart) * 1_000_000d / t.Frequency)),
                vrsP95 = Quantile(samples.Select(t => (t.ComputeEdges.VrsEnd - t.ComputeEdges.VrsStart) * 1_000_000d / t.Frequency)),
                drawP95 = Quantile(samples.Select(t => (t.PassEdges.DrawEnd - t.PassEdges.DrawStart) * 1_000_000d / t.Frequency)),
                drawP99 = Quantile(samples.Select(t => (t.PassEdges.DrawEnd - t.PassEdges.DrawStart) * 1_000_000d / t.Frequency), .99),
                frameP95 = Quantile(samples.Select(t => t.FrameMicroseconds)),
                frameP99 = Quantile(samples.Select(t => t.FrameMicroseconds), .99),
                parallelDispatches = owner.Gpu.SkyParallelChartDispatchesForTests });
            owner.Dispose();
            AssertCleanDiagnostics(new(owner.Gpu.Adapter, owner.Gpu.DebugLayerEnabled, owner.Gpu.DredEnabled,
                owner.Gpu.FinalDebugSummary, null), true);
        }
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("GROUNDWORK_SKY_PARALLEL_OUTPUT") ??
            Path.Combine("artifacts", "parallel-sky-space", DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture)));
        Directory.CreateDirectory(output);
        var options = new JsonSerializerOptions { IncludeFields = true, WriteIndented = true };
        File.WriteAllText(Path.Combine(output, "draw-samples.json"), JsonSerializer.Serialize(rows, options));
        var json = JsonSerializer.Serialize(new { adapter, width = 1920, height = 1080, count, warmup,
            protocol = airMode ? "sequential-ABBA-surface-layer-air-only-fused-v1" : "ordered-ABBA-exterior-VRS-v1", adaptiveRates = true, fused = airMode,
            exteriorParallelBothArms = airMode, airOnlyEligibility = "Altitude at most one Rayleigh scale height",
            limitation = "Synthetic offscreen sequential ABBA blocks, not interleaved pairs or game acceptance. Air-only mode uses mapped terrain and actual fused Color/Shadow, equal VRS. Real-game profiling must decide the occlusion/fallback tradeoff.",
            summaries }, options);
        File.WriteAllText(Path.Combine(output, "draw-summary.json"), json);
        Console.WriteLine(json);
        Console.WriteLine($"Parallel chart draw evidence: {output}");

        static double Quantile(IEnumerable<double> source, double percentile = .95)
        {
            var values = source.Order().ToArray();
            return values[(int)Math.Ceiling(values.Length * percentile) - 1];
        }
    }

    private sealed class ParallelChartTimingOwner : IDisposable
    {
        private readonly bool _parallel;
        private readonly bool? _airOnly;
        private readonly bool _fused;
        private readonly VolumeViewIdentity _identity = new(1, 1, PlanetLocalFrame.Create(default));
        private readonly GpuTarget _target;
        private bool _disposed;
        internal GpuDevice Gpu { get; }
        internal ulong Sequence { get; private set; }
        internal ulong RetiredFence { get; private set; }

        internal ParallelChartTimingOwner(bool parallel, bool adaptiveRates = false, bool? airOnly = null, bool fused = false)
        {
            _parallel = parallel;
            _airOnly = airOnly;
            _fused = fused;
            var hooks = new GpuRetirementTestHooks(
                AfterSkyTimingDetailsRetired: (sequence, fence, _, _, _, _, _) =>
                {
                    Assert.AreEqual(Sequence, sequence);
                    RetiredFence = fence;
                },
                AfterSkyGpuPassDetailsRetired: (_, _, _, _, _, _) => { })
            {
                DisableSkyAdaptiveRates = !adaptiveRates,
                AfterSkyComputeDetailsRetired = (_, _, _, _, _, _) => { },
            };
            var previous = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_CHART");
            try
            {
                if (airOnly.HasValue)
                    Environment.SetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_CHART", airOnly.Value ? "1" : null);
                var region = fused ? new RenderMeshRegion([
                    new(ExpandOrbitFusionMesh(MappedQuad(-8, -3, 3, -24, Int01Textures.Rock)), Vector3.Zero),
                    new(ExpandOrbitFusionMesh(MappedQuad(-6, -4, 1, -21.5f, Int01Textures.OrbitProxy)), Vector3.Zero),
                ]) : null;
                Gpu = new GpuDevice(false, region: region, enableDebugLayer: true, enableDred: true,
                retirementHooks: hooks, twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
                skyAtlasPrefilter: true, fuseTerrainSky: fused, skyFallbackAtlas: false, parallelSkyChart: parallel);
            }
            finally
            {
                if (airOnly.HasValue)
                    Environment.SetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_CHART", previous);
            }
            try { _target = Gpu.CreateSkyTimingTargetForTests(1920, 1080); }
            catch { Gpu.Dispose(); throw; }
        }

        internal void Warm(RenderSky sky, bool shadows = false)
        {
            Render();
            for (var pending = 0; Gpu.AtlasStagingForTests != 0 && pending < Gpu.AtlasResourcesForTests.Length; pending++)
                Render();
            Assert.AreEqual((nint)0, Gpu.AtlasStagingForTests);
            Gpu.EnableSkyTimingForTests();

            void Render() => GpuDevice.RenderOffscreen(Gpu, 1920, 1080,
                Frame(sky, shadows));
        }

        internal SkyGpuTiming Draw(RenderSky sky, bool shadows = false)
        {
            var submitted = Gpu.SkyPrefilterDispatchesForTests;
            var fused = Gpu.SkyFusedTerrainDrawsForTests;
            var parallel = Gpu.SkyParallelChartDispatchesForTests;
            var paired = Gpu.SkyAirOnlyChartDispatchesForTests;
            RetiredFence = 0;
            Assert.AreEqual(GpuFrameSubmitResult.Submitted,
                Gpu.TryRenderSkyTimingForTests(_target, Frame(sky, shadows)));
            var start = Stopwatch.GetTimestamp();
            while (!Gpu.IsIdle)
            {
                Assert.IsFalse(Gpu.IsRemoved);
                Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(start));
                Thread.Sleep(1);
            }
            Assert.IsGreaterThan(0UL, RetiredFence);
            Assert.AreEqual(submitted + 1, Gpu.SkyPrefilterDispatchesForTests);
            var parallelExpected = _parallel && sky.EyeMeters.Length() > sky.AtmosphereRadiusMeters + 1;
            Assert.AreEqual(parallel + (parallelExpected ? 1UL : 0UL), Gpu.SkyParallelChartDispatchesForTests);
            if (_airOnly.HasValue)
                Assert.AreEqual(paired + (_airOnly.Value && !parallelExpected &&
                    sky.EyeMeters.Length() <= sky.PlanetRadiusMeters + sky.RayleighHeightMeters ? 1UL : 0UL), Gpu.SkyAirOnlyChartDispatchesForTests);
            if (_fused)
                Assert.AreEqual(fused + 1, Gpu.SkyFusedTerrainDrawsForTests, "Actual fused draw required.");
            return Gpu.ReadSkyTimingForTests(Sequence);
        }

        private RenderFrame Frame(RenderSky sky, bool shadows)
        {
            if (!_fused) return new RenderFrame(++Sequence, Vector4.Zero) { Sky = sky };
            var camera = new VolumeCamera(_identity, default, -Vector3.UnitZ, Vector3.UnitY, sky.VerticalFieldOfView, .1f, 100,
                Vector4.One, Vector4.Zero)
            {
                Sunlight = new(sky.SunDirection, new(.85f), new(.12f)), TerrainShadows = shadows,
            };
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, ++Sequence, out var frame));
            return frame with { Sky = sky };
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _target.Dispose();
            Gpu.Dispose();
            if (Gpu.DebugLayerEnabled)
            {
                Assert.IsNotNull(Gpu.FinalDebugSummary);
                Assert.AreEqual(0UL, Gpu.FinalDebugSummary.Errors);
                Assert.AreEqual(0UL, Gpu.FinalDebugSummary.Corruption);
            }
        }
    }
}
