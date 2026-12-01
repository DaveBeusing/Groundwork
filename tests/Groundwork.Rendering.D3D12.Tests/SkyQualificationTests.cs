using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpReusedPreviewVolumeOwnerDrawsSkyBeforeTerrain()
    {
        var positions = new Vector3[] { new(-2, -2, 8), new(2, -2, 8), new(2, 2, 8), new(-2, 2, 8) };
        var mesh = RenderMesh.Create(positions, [0, 1, 2, 0, 2, 3]);
        var region = new RenderMeshRegion([new RenderMeshInstance(mesh, Vector3.Zero)]);
        var mask = new RenderFrame(1, Vector4.Zero) { Sky = SkyFixture() };
        var content = mask with
        {
            Sequence = 2,
            Scene = new RenderScene(Matrix4x4.Identity, Vector4.One,
                Matrix4x4.CreateLookTo(new(0, 0, 16), -Vector3.UnitZ, Vector3.UnitY), MathF.PI / 3, 0.1f, 100),
        };

        using var session = new D3D12DeviceSession(useWarp: true);
        OffscreenFrame baselineMask;
        OffscreenFrame baselineContent;
        using (var first = new GpuDevice(warp: true, session: session, region: region, twilightPreview: true,
                   deferVolumeTerrainPipeline: true))
        {
            Assert.IsTrue(first.TerrainPipelineReadyForTests);
            baselineMask = GpuDevice.RenderOffscreen(first, 64, 64, mask);
            baselineContent = GpuDevice.RenderOffscreen(first, 64, 64, content);
            Assert.AreEqual(1f, baselineMask.DepthAt(32, 32));
            Assert.IsLessThan(1f, baselineContent.DepthAt(32, 32));
        }

        using (var next = new GpuDevice(warp: true, session: session, region: region, twilightPreview: true,
                   deferVolumeTerrainPipeline: true))
        {
            Assert.IsFalse(next.TerrainPipelineReadyForTests);
            var returnMask = GpuDevice.RenderOffscreen(next, 64, 64, mask);
            Assert.IsFalse(next.TerrainPipelineReadyForTests);
            var returnContent = GpuDevice.RenderOffscreen(next, 64, 64, content);
            Assert.IsTrue(next.TerrainPipelineReadyForTests);
            Assert.IsTrue(baselineMask.ColorAt(32, 32).SequenceEqual(returnMask.ColorAt(32, 32)));
            Assert.IsTrue(baselineContent.ColorAt(32, 32).SequenceEqual(returnContent.ColorAt(32, 32)));
            Assert.AreEqual(baselineMask.DepthAt(32, 32), returnMask.DepthAt(32, 32));
            Assert.AreEqual(baselineContent.DepthAt(32, 32), returnContent.DepthAt(32, 32));
        }

        using var eager = new GpuDevice(warp: true, session: session, region: region, twilightPreview: true);
        Assert.IsTrue(eager.TerrainPipelineReadyForTests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpSkyPipelineReuseRemainsPreviewOnlyAcrossSettledSessionOwners(bool preview)
    {
        using var session = new D3D12DeviceSession(useWarp: true);
        var reuse = new List<bool>();
        var hooks = new GpuRetirementTestHooks(AfterSkyPipelineReady: (start, end, reused) =>
        {
            Assert.IsGreaterThan(0L, start);
            Assert.IsGreaterThanOrEqualTo(start, end);
            reuse.Add(reused);
        });
        for (var owner = 0; owner < 3; owner++)
        {
            using var gpu = new GpuDevice(warp: true, session: session, retirementHooks: hooks, twilightPreview: preview);
            GpuDevice.RenderOffscreen(gpu, 64, 64, new RenderFrame(1, Vector4.Zero) { Sky = SkyFixture() });
            GpuDevice.RenderOffscreen(gpu, 64, 64, new RenderFrame(2, Vector4.Zero) { Sky = SkyFixture() });
            if (owner == 2)
            {
                // Session disposal may close admissions while the attached owner
                // still holds its independent pipeline/root/device references.
                session.Dispose();
                GpuDevice.RenderOffscreen(gpu, 64, 64, new RenderFrame(3, Vector4.Zero) { Sky = SkyFixture() });
            }
        }
        CollectionAssert.AreEqual(new[] { false, preview, preview }, reuse);
        using var independent = new GpuDevice(warp: true, retirementHooks: hooks, twilightPreview: preview);
        GpuDevice.RenderOffscreen(independent, 64, 64, new RenderFrame(1, Vector4.Zero) { Sky = SkyFixture() });
        Assert.IsFalse(reuse[^1]);
    }

    private static readonly JsonSerializerOptions SkyEvidenceJsonOptions = new() { WriteIndented = true };

    [TestMethod]
    public void WarpQualificationCallbacksPublishOnlySubmittedRetiredOwnerFrames()
    {
        var ownerThread = Environment.CurrentManagedThreadId;
        var initialized = 0;
        var exposeCompletion = false;
        var recorded = new List<(ulong Sequence, ulong Fence, int Draws)>();
        var retired = new List<(ulong Sequence, ulong Fence, bool HasSky)>();
        var hooks = new GpuRetirementTestHooks(
            CompletedValue: (_, actual) => exposeCompletion ? actual : 0,
            RejectRecordedPlan: sequence => sequence == 3,
            AfterDeviceInitialize: device =>
            {
                Assert.AreEqual(ownerThread, Environment.CurrentManagedThreadId);
                device.EnableSkyTimingForTests();
                initialized++;
            },
            AfterSkyRecordMeasured: (sequence, fence, cpu, allocation, draws) =>
            {
                Assert.AreEqual(ownerThread, Environment.CurrentManagedThreadId);
                Assert.IsGreaterThanOrEqualTo(0d, cpu);
                Assert.IsGreaterThanOrEqualTo(0L, allocation);
                Assert.IsGreaterThan(0UL, fence);
                recorded.Add((sequence, fence, draws));
            },
            AfterSkyTimingRetired: (sequence, fence, frame, sky, hasSky) =>
            {
                Assert.AreEqual(ownerThread, Environment.CurrentManagedThreadId);
                Assert.IsGreaterThanOrEqualTo(sky, frame);
                retired.Add((sequence, fence, hasSky));
            });
        var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, retirementHooks: hooks);
        GpuTarget? target = null;
        try
        {
            Assert.AreEqual(1, initialized);
            target = gpu.CreateSkyTimingTargetForTests(64, 64);
            Assert.AreEqual(GpuFrameSubmitResult.Submitted,
                gpu.TryRenderSkyTimingForTests(target, new RenderFrame(1, Vector4.Zero) { Sky = SkyFixture() }));
            Assert.IsFalse(gpu.IsIdle);
            Assert.IsEmpty(retired, "A hidden retirement fence must not publish timestamp results.");
            exposeCompletion = true;
            WaitForRetirement();
            Assert.IsTrue(gpu.IsIdle);
            Assert.IsTrue(gpu.IsIdle);
            CollectionAssert.AreEqual(new[] { (1UL, true) }, retired.Select(row => (row.Sequence, row.HasSky)).ToArray());
            Assert.AreEqual(GpuFrameSubmitResult.Submitted,
                gpu.TryRenderSkyTimingForTests(target, new RenderFrame(2, Vector4.Zero)));
            WaitForRetirement();
            // Appearance redraws can legitimately reuse an acknowledged logical
            // sequence. Their native command lists must retain distinct identities.
            Assert.AreEqual(GpuFrameSubmitResult.Submitted,
                gpu.TryRenderSkyTimingForTests(target, new RenderFrame(2, Vector4.Zero) { Sky = SkyFixture() }));
            WaitForRetirement();
            Assert.AreEqual(GpuFrameSubmitResult.Rejected,
                gpu.TryRenderSkyTimingForTests(target, new RenderFrame(3, Vector4.Zero) { Sky = SkyFixture() }));
            Assert.IsTrue(gpu.IsIdle);
            CollectionAssert.AreEqual(new[] { (1UL, 1), (2UL, 0), (2UL, 1) },
                recorded.Select(row => (row.Sequence, row.Draws)).ToArray());
            CollectionAssert.AreEqual(new[] { (1UL, true), (2UL, false), (2UL, true) },
                retired.Select(row => (row.Sequence, row.HasSky)).ToArray());
            CollectionAssert.AreEqual(recorded.Select(row => (row.Sequence, row.Fence)).ToArray(),
                retired.Select(row => (row.Sequence, row.Fence)).ToArray());
            Assert.AreEqual(3, retired.Select(row => row.Fence).Distinct().Count());
        }
        finally
        {
            exposeCompletion = true;
            if (gpu.IsIdle || gpu.IsRemoved)
            {
                target?.Dispose();
                gpu.Dispose();
            }
        }

        void WaitForRetirement()
        {
            var start = Stopwatch.GetTimestamp();
            while (!gpu.IsIdle)
            {
                Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(start));
                Thread.Sleep(1);
            }
        }
    }

    [TestMethod]
    public void WarpSkyPrepassHookReportsExistingTerrainAndShadowsWithSkyOnAndOff()
    {
        var prepasses = new List<(ulong Sequence, ulong Fence, double Terrain, double NearShadow, double FarShadow)>();
        var hooks = new GpuRetirementTestHooks(AfterSkyPrepassTimingRetired: (sequence, fence, terrain, near, far) =>
            prepasses.Add((sequence, fence, terrain, near, far)));
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: CreateWp15Region(), retirementHooks: hooks, skyLookupPrototype: false);
        gpu.EnableSkyTimingForTests();
        // The only retirement subscriber is the prepass hook. Both measured
        // variants still use the same native terrain and shadow queries.
        var first = CreateWp15Frame("midday", 0, 1, shadows: true);
        Check(first, expectedShadows: 2);
        var changed = CreateWp15Frame("midday", 10, 2, shadows: true) with { Sky = SkyFixture() };
        Check(changed, expectedShadows: 2);
        // The identical lighting and view reuse the cascades. An absent
        // stamp must not return the previous frame's shadow duration.
        Check(changed with { Sequence = 3 }, expectedShadows: 0);
        Assert.AreEqual(3, prepasses.Select(row => row.Fence).Distinct().Count());

        void Check(RenderFrame frame, int expectedShadows)
        {
            GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
            Assert.IsTrue(gpu.IsIdle);
            Assert.HasCount((int)frame.Sequence, prepasses);
            var observed = prepasses[^1];
            var native = gpu.ReadShadowTimingForTests(frame.Sequence);
            Assert.AreEqual(frame.Sequence, observed.Sequence);
            Assert.IsGreaterThan(0UL, observed.Fence);
            Assert.AreEqual(expectedShadows, native.ShadowPassCount);
            Assert.IsGreaterThan(0d, observed.Terrain);
            Assert.AreEqual(native.TerrainMicroseconds, observed.Terrain);
            Assert.AreEqual(native.NearShadowMicroseconds, observed.NearShadow);
            Assert.AreEqual(native.FarShadowMicroseconds, observed.FarShadow);
            if (expectedShadows == 0)
            {
                Assert.AreEqual(0d, observed.NearShadow);
                Assert.AreEqual(0d, observed.FarShadow);
            }
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void WarpSkyPassEdgesMatchRetiredTerrainAndSkyFrame(bool useLookup, bool useAtlas)
    {
        var exposeCompletion = true;
        ulong completedBeforeHold = 0;
        var rejectNext = false;
        var edges = new List<(ulong Sequence, ulong Fence, SkyGpuPassEdges Passes)>();
        var overall = new Dictionary<(ulong Sequence, ulong Fence),
            (ulong FrameStart, ulong FrameEnd, ulong SkyStart, ulong SkyEnd, ulong Frequency)>();
        var prepass = new Dictionary<(ulong Sequence, ulong Fence), double>();
        var compute = new Dictionary<(ulong Sequence, ulong Fence), SkyGpuComputeEdges>();
        var hooks = new GpuRetirementTestHooks(
            CompletedValue: (_, actual) => exposeCompletion ? completedBeforeHold = actual : completedBeforeHold,
            RejectRecordedPlan: _ => rejectNext,
            AfterSkyTimingDetailsRetired: (sequence, fence, frameStart, frameEnd, skyStart, skyEnd, frequency) =>
                overall.Add((sequence, fence), (frameStart, frameEnd, skyStart, skyEnd, frequency)),
            AfterSkyPrepassTimingRetired: (sequence, fence, terrain, _, _) => prepass.Add((sequence, fence), terrain),
            AfterSkyGpuPassDetailsRetired: (sequence, fence, terrainStart, terrainEnd, drawStart, drawEnd) =>
                edges.Add((sequence, fence, new(terrainStart, terrainEnd, drawStart, drawEnd))))
        {
            AfterSkyComputeDetailsRetired = (sequence, fence, atlasStart, atlasEnd, vrsStart, vrsEnd) =>
                compute.Add((sequence, fence), new(atlasStart, atlasEnd, vrsStart, vrsEnd)),
        };
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: CreateWp15Region(), retirementHooks: hooks, skyLookupPrototype: useLookup, twilightPreview: true,
            skySolarTable: useAtlas, skyAtlasPrefilter: useAtlas, fuseTerrainSky: false);
        var sky = SkyFixture();
        ulong nextSequence = 1;
        if (useAtlas)
        {
            sky = sky with
            {
                EyeMeters = new(0, 4097, 0), AtmosphereRadiusMeters = 4208,
                RayleighHeightMeters = 40, AerosolHeightMeters = 14,
                SunDirection = Vector3.Normalize(new(0, -.02f, -1)),
            };
            // Warm only the immutable upload before enabling diagnostic queries.
            GpuDevice.RenderOffscreen(gpu, 64, 64, new RenderFrame(nextSequence++, Vector4.Zero) { Sky = sky });
            for (var pending = 0; gpu.AtlasStagingForTests != 0 && pending < gpu.AtlasResourcesForTests.Length; pending++)
                GpuDevice.RenderOffscreen(gpu, 64, 64, new RenderFrame(nextSequence++, Vector4.Zero) { Sky = sky });
            Assert.AreEqual((nint)0, gpu.AtlasStagingForTests);
            sky = sky with { EyeMeters = new(0, 4098, 0) };
        }
        gpu.EnableSkyTimingForTests();
        using var target = gpu.CreateSkyTimingTargetForTests(64, 64);
        var frame = CreateWp15Frame("midday", 0, nextSequence++, shadows: true) with { Sky = sky };

        exposeCompletion = false;
        try
        {
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, gpu.TryRenderSkyTimingForTests(target, frame));
            Assert.IsFalse(gpu.IsIdle);
            Assert.IsEmpty(edges);
            Assert.IsEmpty(compute);
        }
        finally
        {
            exposeCompletion = true;
            Retire();
        }

        Assert.HasCount(1, edges);
        var first = edges[0];
        var key = (first.Sequence, first.Fence);
        Assert.AreEqual(frame.Sequence, first.Sequence);
        Assert.IsGreaterThan(0UL, first.Fence);
        var stamps = overall[key];
        Assert.IsGreaterThan(0UL, stamps.Frequency);
        Assert.IsGreaterThanOrEqualTo(stamps.FrameStart, first.Passes.TerrainStart);
        Assert.IsGreaterThanOrEqualTo(first.Passes.TerrainStart, first.Passes.TerrainEnd);
        Assert.IsGreaterThanOrEqualTo(first.Passes.TerrainEnd, stamps.FrameEnd);
        Assert.IsGreaterThanOrEqualTo(stamps.SkyStart, first.Passes.DrawStart);
        Assert.IsGreaterThanOrEqualTo(first.Passes.DrawStart, first.Passes.DrawEnd);
        Assert.IsGreaterThanOrEqualTo(first.Passes.DrawEnd, stamps.SkyEnd);
        Assert.IsGreaterThan(0UL, first.Passes.DrawStart);
        Assert.AreEqual(prepass[key],
            (first.Passes.TerrainEnd - first.Passes.TerrainStart) * 1_000_000d / stamps.Frequency);
        Assert.HasCount(1, compute);
        var firstCompute = compute[key];
        if (useAtlas)
        {
            Assert.IsGreaterThan(0UL, firstCompute.AtlasStart);
            Assert.IsGreaterThanOrEqualTo(stamps.FrameStart, firstCompute.AtlasStart);
            Assert.IsGreaterThanOrEqualTo(firstCompute.AtlasStart, firstCompute.AtlasEnd);
            Assert.IsGreaterThanOrEqualTo(firstCompute.AtlasEnd, first.Passes.DrawStart);
        }
        else
            Assert.AreEqual(default(SkyGpuComputeEdges), firstCompute);
        Assert.AreEqual(firstCompute.VrsStart == 0, firstCompute.VrsEnd == 0);
        if (firstCompute.VrsStart != 0)
        {
            Assert.IsGreaterThanOrEqualTo(firstCompute.AtlasEnd, firstCompute.VrsStart);
            Assert.IsGreaterThanOrEqualTo(firstCompute.VrsStart, firstCompute.VrsEnd);
            Assert.IsGreaterThanOrEqualTo(firstCompute.VrsEnd, first.Passes.DrawStart);
        }

        rejectNext = true;
        Assert.AreEqual(GpuFrameSubmitResult.Rejected, gpu.TryRenderSkyTimingForTests(target,
            frame with { Sequence = nextSequence, Sky = sky with { EyeMeters = new(0, 4100, 0) } }));
        Assert.IsTrue(gpu.IsIdle);
        Assert.HasCount(1, edges, "A rejected command list cannot retire its pass edges.");
        Assert.HasCount(1, compute, "A rejected command list cannot retire its compute edges.");
        rejectNext = false;
        if (useAtlas)
        {
            Assert.AreEqual(GpuFrameSubmitResult.Submitted,
                gpu.TryRenderSkyTimingForTests(target, frame with { Sequence = nextSequence++ }));
            Retire();
            var reused = edges[^1];
            Assert.AreEqual(default(SkyGpuComputeEdges), compute[(reused.Sequence, reused.Fence)],
                "A cached chart and VRS image must not read old query slots.");
        }
        var expectedCount = useAtlas ? 3 : 2;
        Assert.AreEqual(GpuFrameSubmitResult.Submitted,
            gpu.TryRenderSkyTimingForTests(target, new RenderFrame(nextSequence, Vector4.Zero)));
        Retire();
        Assert.IsTrue(gpu.IsIdle);
        Assert.HasCount(expectedCount, edges, "A retry must retire only its submitted command list.");
        Assert.HasCount(expectedCount, compute);
        var retry = edges[^1];
        Assert.AreEqual(nextSequence, retry.Sequence);
        Assert.IsGreaterThan(first.Fence, retry.Fence);
        Assert.AreEqual(default(SkyGpuPassEdges), retry.Passes, "Absent passes must not reuse previous timestamp slots.");
        Assert.AreEqual(default(SkyGpuComputeEdges), compute[(retry.Sequence, retry.Fence)],
            "Absent compute passes must not reuse previous timestamp slots.");
        Assert.AreEqual(0d, prepass[(retry.Sequence, retry.Fence)]);
        Assert.IsTrue(overall.ContainsKey((retry.Sequence, retry.Fence)));

        void Retire()
        {
            var start = Stopwatch.GetTimestamp();
            while (!gpu.IsIdle)
            {
                Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(start));
                Thread.Sleep(1);
            }
        }
    }

    [TestMethod]
    public void WarpSkyTimestampsRequireRetiredIdentityAndDistinguishDisabledPass()
    {
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true);
        gpu.EnableSkyTimingForTests();
        Assert.IsGreaterThan(0UL, gpu.SkyTimestampFrequencyForTests);
        Assert.Throws<InvalidOperationException>(() => gpu.ReadSkyTimingForTests(1));
        GpuDevice.RenderOffscreen(gpu, 64, 64, new RenderFrame(1, Vector4.Zero) { Sky = SkyFixture() });
        var sky = gpu.ReadSkyTimingForTests(1);
        Assert.IsTrue(sky.HasSky);
        Assert.IsGreaterThan(0d, sky.SkyMicroseconds);
        Assert.IsGreaterThan(0UL, sky.Frequency);
        Assert.IsGreaterThanOrEqualTo(sky.FrameStart, sky.SkyStart);
        Assert.IsGreaterThanOrEqualTo(sky.SkyStart, sky.SkyEnd);
        Assert.IsGreaterThanOrEqualTo(sky.SkyEnd, sky.FrameEnd);
        Assert.AreEqual(sky.FrameMicroseconds, (sky.FrameEnd - sky.FrameStart) * 1_000_000d / sky.Frequency);
        Assert.AreEqual(sky.SkyMicroseconds, (sky.SkyEnd - sky.SkyStart) * 1_000_000d / sky.Frequency);
        Assert.IsGreaterThanOrEqualTo(sky.SkyMicroseconds, sky.FrameMicroseconds);
        Assert.Throws<InvalidOperationException>(() => gpu.ReadSkyTimingForTests(2));
        GpuDevice.RenderOffscreen(gpu, 64, 64, new RenderFrame(2, Vector4.Zero));
        var clear = gpu.ReadSkyTimingForTests(2);
        Assert.IsFalse(clear.HasSky);
        Assert.AreEqual(0d, clear.SkyMicroseconds);
        Assert.AreEqual(0UL, clear.SkyStart);
        Assert.AreEqual(0UL, clear.SkyEnd);
        Assert.Throws<InvalidOperationException>(() => gpu.ReadSkyTimingForTests(1));
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaSkyPassQualificationCollectsRetired1080pTimestamps()
    {
        RequireDirectSkyQualification(Environment.GetEnvironmentVariable("GROUNDWORK_SKY_LOOKUP_PROTOTYPE") == "1");
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_MEASURE") != "1")
            Assert.Inconclusive("Set GROUNDWORK_SKY_MEASURE=1; run exclusively, without other GPU work.");
        Assert.AreEqual("1", Environment.GetEnvironmentVariable("GROUNDWORK_TWILIGHT_PREVIEW"),
            "Direct twilight qualification requires the explicit runtime preview opt-in.");

        var strict = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_STRICT") == "1";
        var movingSun = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_MOVING_SUN_PROBE") == "1";
        Assert.IsFalse(strict && movingSun, "The moving-camera-and-sun probe is diagnostic only.");
        var traceInput = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ATLAS_TRACE_INPUT");
        var useRecordedPoses = !string.IsNullOrEmpty(traceInput);
        Assert.IsFalse(strict && useRecordedPoses, "Poses replayed in this sky-only fixture are diagnostic only.");
        var recordedPoses = useRecordedPoses ? ReadRecordedSkyPhases(traceInput!) : [];

        var pairs = strict ? 5 : 1;
        var count = strict ? 2000 : 128;
        const int warmup = 64;
        const int width = 1920;
        const int height = 1080;
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("GROUNDWORK_SKY_OUTPUT") ??
            Path.Combine("artifacts", "sky-qualification", DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture)));
        Directory.CreateDirectory(output);

        var rows = new List<SkyQualificationSample>(pairs * count * 6);
        var summaries = new List<SkyQualificationSummary>();
        long started = 0, allocated = 0, allocation = 0;
        double cpu = 0;
        var draws = 0;
        var hooks = new GpuRetirementTestHooks(
            BeforeSkyRecord: () =>
            {
                allocated = GC.GetAllocatedBytesForCurrentThread();
                started = Stopwatch.GetTimestamp();
            },
            AfterSkyRecord: () =>
            {
                cpu = Stopwatch.GetElapsedTime(started).TotalMicroseconds;
                allocation = GC.GetAllocatedBytesForCurrentThread() - allocated;
            },
            SkyDrawRecorded: () => draws++,
            AfterSkyGpuPassDetailsRetired: (_, _, _, _, _, _) => { });
        var ledger = new ResourceDiagnostics();
        var gpu = new GpuDevice(warp: false, retirementHooks: hooks, resourceDiagnostics: ledger,
            skyLookupPrototype: false);
        Assert.IsTrue(gpu.TwilightPreviewEnabledForTests);
        Assert.IsFalse(gpu.SkyLookupPrototypeEnabledForTests);
        GpuTarget? target = null;
        D3D12ResourceSnapshot before = default, after = default;
        ulong sequence = 0;
        ulong timestampFrequency = 0;
        var warmupRows = 0;
        var completed = false;
        try
        {
            AssertPlanetAdapter(gpu.Adapter, false);
            gpu.EnableSkyTimingForTests();
            timestampFrequency = gpu.SkyTimestampFrequencyForTests;
            target = gpu.CreateSkyTimingTargetForTests(width, height);
            var surface = SkyFixture() with
            {
                EyeMeters = new(0, 4097, 0), SunDirection = Vector3.Normalize(new(0, -0.02f, -1))
            };
            if (!strict)
                surface = surface with { AtmosphereRadiusMeters = 4208, RayleighHeightMeters = 40, AerosolHeightMeters = 14 };
            var phases = new[]
            {
                (Name: "surface", Sky: surface),
                (Name: "ascent", Sky: surface with { EyeMeters = new(0, strict ? 4330 : 4198, 0) }),
                (Name: "orbit", Sky: surface with { EyeMeters = new(0, 0, 8192), SunDirection = Vector3.UnitX })
            };
            var timingPoses = useRecordedPoses
                ? recordedPoses.Select(phase => (phase.Name, phase.Sky))
                : phases;
            foreach (var phase in timingPoses)
            for (var pair = 0; pair < pairs; pair++)
            {
                for (var i = -warmup; i < count; i++)
                {
                    // Alternate pair order to reduce systematic thermal/order bias.
                    for (var variant = 0; variant < 2; variant++)
                    {
                        var enabled = ((i + pair + variant) & 1) == 0;
                        cpu = 0;
                        allocation = 0;
                        draws = 0;
                        var sky = phase.Sky;
                        if (movingSun)
                        {
                            var yaw = Quaternion.CreateFromAxisAngle(sky.Up, i * .00008f);
                            sky = sky with
                            {
                                Forward = Vector3.Transform(sky.Forward, yaw),
                                EyeMeters = sky.EyeMeters + new Vector3(i * .04f, 0, 0),
                                SunDirection = Vector3.Normalize(sky.SunDirection + new Vector3(0, i * .00002f, 0)),
                            };
                        }
                        var frame = new RenderFrame(++sequence, Vector4.Zero) { Sky = enabled ? sky : null };
                        Assert.AreEqual(GpuFrameSubmitResult.Submitted, gpu.TryRenderSkyTimingForTests(target, frame));
                        var wait = Stopwatch.GetTimestamp();
                        while (!gpu.IsIdle)
                        {
                            Assert.IsFalse(gpu.IsRemoved, "Device removed while waiting for the timestamp fence.");
                            Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(wait), "GPU timestamp did not retire.");
                            Thread.Sleep(1);
                        }
                        var timing = gpu.ReadSkyTimingForTests(sequence);
                        Assert.AreEqual(enabled, timing.HasSky);
                        int expectedDraws = enabled ? gpu.SkySplitDrawRecordedForTests ? 2 : 1 : 0;
                        Assert.AreEqual(expectedDraws, draws, "Count observed at the native sky DrawInstanced sites.");
                        Assert.IsTrue(double.IsFinite(timing.FrameMicroseconds) && double.IsFinite(timing.SkyMicroseconds));
                        if (enabled)
                            Assert.IsTrue(timing.SkyStart <= timing.PassEdges.DrawStart &&
                                timing.PassEdges.DrawStart < timing.PassEdges.DrawEnd &&
                                timing.PassEdges.DrawEnd <= timing.SkyEnd);
                        if (i >= 0)
                            rows.Add(new(phase.Name, pair, i, enabled, timing.FrameMicroseconds,
                                timing.SkyMicroseconds, cpu, allocation, draws,
                                enabled ? (timing.PassEdges.DrawEnd - timing.PassEdges.DrawStart) * 1e6 / timestampFrequency : 0,
                                enabled ? (timing.PassEdges.DrawStart - timing.SkyStart) * 1e6 / timestampFrequency : 0));
                        else
                            warmupRows++;
                    }
                    if (i == -1 && before.FrameSequence == 0)
                        Assert.IsTrue(ledger.TryRead(out before));
                }
            }
            Assert.AreEqual(gpu.SkySolarTableEnabledForTests ? (ulong)(pairs * (warmup + count) * phases.Length - gpu.AtlasResourcesForTests.Length) : 0UL, gpu.SkySolarTableDrawsForTests);
            Assert.IsTrue(ledger.TryRead(out after));
            Assert.IsFalse(before.LedgerOverflowed || after.LedgerOverflowed || before.LedgerHasUnknownSizes || after.LedgerHasUnknownSizes);
            foreach (var owner in Enum.GetValues<D3D12ResourceOwner>())
                Assert.AreEqual(before.GetBalance(owner), after.GetBalance(owner),
                    $"Warmed synthetic sky frames must not create/release tracked {owner} backing allocations.");
            completed = true;
        }
        finally
        {
            // Never release in-flight native resources on a failed timeout.
            if (gpu.IsIdle || gpu.IsRemoved)
            {
                target?.Dispose();
                gpu.Dispose();
            }
            WriteEvidence();
        }

        foreach (var group in rows.Where(row => row.Enabled).GroupBy(row => (row.Phase, row.Pair)))
        {
            var sky = group.Select(row => row.SkyMicroseconds).Order().ToArray();
            var cpuSamples = group.Select(row => row.RecordMicroseconds).Order().ToArray();
            var summary = new SkyQualificationSummary(group.Key.Phase, group.Key.Pair, group.Count(),
                SkyPercentile(sky, 95), SkyPercentile(sky, 99), SkyPercentile(cpuSamples, 99),
                group.Max(row => row.AllocatedBytes));
            summaries.Add(summary);
            Console.WriteLine(JsonSerializer.Serialize(summary));
        }
        foreach (var group in rows.Where(row => row.Enabled).GroupBy(row => row.Phase))
        {
            summaries.Add(new(group.Key, -1, group.Count(),
                SkyPercentile(group.Select(row => row.SkyMicroseconds).Order().ToArray(), 95),
                SkyPercentile(group.Select(row => row.SkyMicroseconds).Order().ToArray(), 99),
                SkyPercentile(group.Select(row => row.RecordMicroseconds).Order().ToArray(), 99),
                group.Max(row => row.AllocatedBytes)));
        }
        WriteEvidence();
        // Local mode records observations, never turns a short workstation run
        // into reference qualification. Strict mode preserves the existing caps.
        if (strict)
        {
            foreach (var summary in summaries)
            {
                Assert.IsLessThanOrEqualTo(800d, summary.SkyP95Microseconds);
                Assert.IsLessThanOrEqualTo(1200d, summary.SkyP99Microseconds);
                Assert.IsLessThanOrEqualTo(100d, summary.RecordP99Microseconds);
                Assert.AreEqual(0L, summary.MaximumAllocatedBytes);
            }
        }

        void WriteEvidence()
        {
            var csv = Path.Combine(output, "samples.csv");
            using (var writer = new StreamWriter(csv))
            {
                writer.WriteLine("phase,pair,sample,skyEnabled,gpuFrameUs,gpuSkyUs,cpuSkyRecordUs,recordAllocatedBytes,nativeSkyDraws,gpuSkyDrawUs,gpuSkyBeforeDrawUs");
                foreach (var row in rows)
                    writer.WriteLine(FormattableString.Invariant($"{row.Phase},{row.Pair},{row.Sample},{row.Enabled},{row.FrameMicroseconds:R},{row.SkyMicroseconds:R},{row.RecordMicroseconds:R},{row.AllocatedBytes},{row.Draws},{row.DrawMicroseconds:R},{row.BeforeDrawMicroseconds:R}"));
            }
            var dll = typeof(D3D12Renderer).Assembly.Location;
            var evidence = new
            {
                TimestampUtc = DateTime.UtcNow, Adapter = gpu.Adapter, strict, pairs, count, warmup, width, height,
                movingSun, recordedPoses = recordedPoses.Select(phase => new { phase.Name, phase.Identity }),
                chartDispatches = gpu.SkyPrefilterDispatchesForTests, chartReuses = gpu.SkyPrefilterReusesForTests,
                timestampFrequency, CpuTimestampFrequency = Stopwatch.Frequency,
                ProcessorIdentifier = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
                OperatingSystem = Environment.OSVersion.ToString(),
                HardwareQualification = "Not established by this test; adapter metadata does not prove reference-class qualification.",
                SourceHead = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_SOURCE_HEAD") ?? "UNRECORDED",
                AssemblyVersion = typeof(D3D12Renderer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                AssemblySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dll))),
                SamplesSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(csv))),
                completed, SampleRows = rows.Count, ExpectedSampleRows = pairs * count * 6,
                SummaryPairMinusOne = "Pooled samples for the named phase; other rows are per pair.",
                WarmupRowsCompleted = warmupRows, ExpectedWarmupRows = pairs * warmup * 6, summaries,
                ObservedSkyCapsSatisfied = summaries.Count > 0 && summaries.All(summary =>
                    summary.SkyP95Microseconds <= 800 && summary.SkyP99Microseconds <= 1200 &&
                    summary.RecordP99Microseconds <= 100 && summary.MaximumAllocatedBytes == 0),
                Scope = (useRecordedPoses ? "Recorded Far Horizon phase poses" : "Synthetic phase poses") +
                    (movingSun ? " + synthetic camera, eye and sun motion" : " held fixed") + " sky-only surface/ascent/orbit; direct graphics-queue timestamps read after retirement; frame interval includes clear+sky+transitions, excludes Present/copy/retirement wait.",
                CpuScope = "Target binding, RenderSky normalization/constants and sky command recording including instrumentation; excludes application preparation and admission.",
                MemoryScope = "Aligned ID3D12Resource ledger only; excludes driver PSO/root-signature memory, timing heap and full integrated handoff overlap. Not the complete 4 MiB gate.",
                MissingQualification = "Reference hardware identity/route; full B/E terrain and all-effects installed route; total-frame relative gates; handoff/Present; combined application CPU; complete GPU memory accounting.",
                UncollectedRows = pairs * count * 6 - rows.Count,
                ResourceLedgerBefore = Balances(before), ResourceLedgerAfter = Balances(after)
            };
            File.WriteAllText(Path.Combine(output, "summary.json"), JsonSerializer.Serialize(evidence, SkyEvidenceJsonOptions));
            Console.WriteLine($"Sky qualification evidence: {output}; retained {rows.Count}/{pairs * count * 6} samples.");
        }
    }

    private static object[] Balances(D3D12ResourceSnapshot snapshot) => Enum.GetValues<D3D12ResourceOwner>()
        .Select(owner => (object)new { Owner = owner.ToString(), Balance = snapshot.GetBalance(owner) }).ToArray();

    private static double SkyPercentile(double[] sorted, int p) => sorted[(int)Math.Ceiling(sorted.Length * p / 100d) - 1];

    private readonly record struct SkyQualificationSample(string Phase, int Pair, int Sample, bool Enabled,
        double FrameMicroseconds, double SkyMicroseconds, double RecordMicroseconds, long AllocatedBytes, int Draws, double DrawMicroseconds, double BeforeDrawMicroseconds);

    private readonly record struct SkyQualificationSummary(string Phase, int Pair, int Count,
        double SkyP95Microseconds, double SkyP99Microseconds, double RecordP99Microseconds, long MaximumAllocatedBytes);
}
