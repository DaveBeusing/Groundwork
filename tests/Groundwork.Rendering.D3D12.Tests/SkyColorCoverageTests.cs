using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpOpaqueAndSkyReplaceClearWithIdenticalPixels() => VerifySkyColorCoverage(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaOpaqueAndSkyReplaceClearWithIdenticalPixels() => VerifySkyColorCoverage(false);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(false)]
    [DataRow(true)]
    public void NvidiaTerrainBatchIncludesAtlasBackground(bool withProps)
    {
        var normals = new uint[] { 0, 0, 0 };
        var far = RenderMesh.CreateWithTerrainNormals(
            [new(-1f, -.9f, -3), new(.3f, -.9f, -3), new(-.35f, .9f, -3)], [0, 1, 2],
            [0xff28be50, 0xff505ae8, 0xffbad04a], normals);
        var near = RenderMesh.CreateWithTerrainNormals(
            [new(-.15f, -.65f, -2), new(.85f, -.65f, -2), new(.35f, .6f, -2)], [0, 1, 2],
            [0xff8ac32a, 0xffdda038, 0xffc77ee5], normals);
        var coplanar = RenderMesh.CreateWithTerrainNormals(near.Positions, near.Indices,
            [0xff0011ff, 0xff0022ff, 0xff0033ff], normals);
        var region = new RenderMeshRegion([new(far, Vector3.Zero), new(near, Vector3.Zero), new(coplanar, Vector3.Zero)]);
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 20)
        {
            PropOrigin = withProps ? new PropPoint(0, 0, 0) : null,
        };
        var (reference, referenceExterior) = Render(false);
        var (candidate, candidateExterior) = Render(true);
        Compare(reference, candidate);
        Compare(referenceExterior, candidateExterior);

        (OffscreenFrame Interior, OffscreenFrame Exterior) Render(bool fuse)
        {
            var separateDraws = 0;
            var hooks = new GpuRetirementTestHooks(SkyDrawRecorded: () => separateDraws++);
            using var gpu = new GpuDevice(warp: false, enableDebugLayer: true, enableDred: true, region: region,
                retirementHooks: hooks, twilightPreview: true, skySolarTable: true, fuseTerrainSky: fuse,
                skyAtlasPrefilter: true);
            AssertPlanetAdapter(gpu.Adapter, false);
            D3D12PropCells? props = null;
            if (withProps)
            {
                props = AttachOpaqueAndTransparentProps(gpu);
                gpu.EnableTerrainTimingForTests();
            }
            var sky = SkyFixture() with
            {
                EyeMeters = new(0, 4097, 0), AtmosphereRadiusMeters = 4208,
                RayleighHeightMeters = 40, AerosolHeightMeters = 14,
                SunDirection = Vector3.Normalize(new(0, -.02f, -1)),
            };
            RenderFrame frame = new(1, Vector4.Zero, scene) { Sky = sky };
            for (var pending = 0; pending < gpu.AtlasResourcesForTests.Length; pending++)
                GpuDevice.RenderOffscreen(gpu, 161, 97, frame);

            var interior = Capture();
            frame = frame with { Sky = sky with { EyeMeters = new(0, 4300, 0) } };
            var exterior = Capture();
            if (props is not null)
            {
                // The transparent prop is above the uncovered sky and may
                // affect its color without taking ownership of its depth.
                gpu.PropStream = null;
                var withoutProps = GpuDevice.RenderOffscreen(gpu, 320, 180, frame);
                Assert.IsFalse(withoutProps.ColorAt(256, 90).SequenceEqual(exterior.ColorAt(256, 90)));
                Assert.AreEqual(withoutProps.DepthAt(256, 90), exterior.DepthAt(256, 90));
                Assert.IsLessThan(withoutProps.DepthAt(64, 90), exterior.DepthAt(64, 90));
            }
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null),
                true);
            return (interior, exterior);

            OffscreenFrame Capture()
            {
                var before = separateDraws;
                var fusedBefore = gpu.SkyFusedTerrainDrawsForTests;
                var outputBefore = gpu.SkyFusedOutputPassesForTests;
                var adaptiveBefore = gpu.SkyAdaptiveSingleDrawsForTests;
                var pixels = GpuDevice.RenderOffscreen(gpu, 320, 180, frame);
                if (props is not null)
                {
                    var stats = props.ReadStatistics();
                    Assert.AreEqual(2, stats.Draws);
                    Assert.AreEqual(2, stats.Instances);
                    Assert.IsGreaterThan(0.0, gpu.ReadTerrainTimingForTests(frame.Sequence));
                }
                Assert.AreEqual(fuse ? 0 : 1, separateDraws - before);
                Assert.AreEqual(fuse ? 1UL : 0UL, gpu.SkyFusedTerrainDrawsForTests - fusedBefore);
                Assert.AreEqual(fuse && gpu.SupportsFusedOutputPass() ? 1UL : 0UL,
                    gpu.SkyFusedOutputPassesForTests - outputBefore);
                Assert.AreEqual(fuse ? 0UL : 1UL, gpu.SkyAdaptiveSingleDrawsForTests - adaptiveBefore);
                return pixels;
            }
        }

        static D3D12PropCells AttachOpaqueAndTransparentProps(GpuDevice gpu)
        {
            var prop = RenderMesh.Create([new(-.35f, -.35f, 0), new(.35f, -.35f, 0), new(0, .35f, 0)], [0, 1, 2]);
            var props = new D3D12PropCells(new(1, 1, 2, 2, 4), 2, 42, 1,
                [new(new(1, 1, 1, 12, 6, 8), prop, prop),
                 new(new(2, 1, 1, 12, 6, 8), prop, prop) { Transparent = true }]);
            var cell = default(PropCellKey);
            props.Publish(new(Guid.NewGuid(), 1, 1, 1), [cell]);
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(cell, 2, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -2.5),
                [new(0, 0, new(-1.45f, 0, 0), Quaternion.Identity, 1, 0xff0000ff),
                 new(1, 1, new(1.45f, 0, 0), Quaternion.Identity, 1, 0xffff0000)]));
            gpu.PropStream = props;
            var view = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            return props;
        }

        static void Compare(OffscreenFrame expected, OffscreenFrame actual)
        {
            var foreground = 0;
            var background = 0;
            for (var y = 0; y < 180; y++)
            for (var x = 0; x < 320; x++)
            {
                var depth = expected.DepthAt(x, y);
                Assert.AreEqual(depth < 1 ? depth : MathF.BitDecrement(1), actual.DepthAt(x, y), $"Depth at {x},{y}.");
                Assert.IsTrue(actual.ColorAt(x, y).SequenceEqual(expected.ColorAt(x, y)), $"RGBA at {x},{y}.");
                if (depth < 1)
                    foreground++;
                else
                    background++;
            }
            Assert.IsGreaterThan(0, foreground);
            Assert.IsGreaterThan(0, background);
        }
    }

    [TestMethod]
    public void WarpOpaqueAndSkyRetrySkipsRejectedTransparentPropCut() => VerifySkyPreparationRetry(false);

    [TestMethod]
    public void WarpLookupRetryRefreshesDiagnosticMaskWithinTheFrame() => VerifySkyPreparationRetry(true);

    private static void VerifySkyPreparationRetry(bool lookup)
    {
        var mesh = RenderMesh.Create([new(-.5f, -.5f, 0), new(.5f, -.5f, 0), new(0, .5f, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 1, 40, 6, 8), mesh, mesh) { Transparent = true }]);
        var publication = new PropPublication(Guid.NewGuid(), 1, 1, 1);
        var key = new PropCellKey(0, 0, 0);
        props.Publish(publication, [key]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, 0x800000ff)]));
        var attempts = new List<int>();
        var preparations = new List<bool>();
        var skyPreparations = 0;
        GpuDevice? recordingGpu = null;
        var hooks = new GpuRetirementTestHooks(BeforeValidateRecordedBindings: (sequence, attempt) =>
        {
            if (sequence != 2)
                return;

            attempts.Add(attempt);
            if (attempt == 0)
            {
                props.Publish(publication with { CoverageGeneration = 2 }, []);
                if (lookup) recordingGpu!.SetSkyLookupFallbackMaskForTests(true);
            }
        })
        {
            AfterTerrainConstantsPrepared = preparations.Add,
            AfterSkyConstantsPrepared = () => skyPreparations++,
        };
        var ledger = new ResourceDiagnostics();
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]), retirementHooks: hooks,
            resourceDiagnostics: ledger, twilightPreview: true, skySolarTable: true, skyLookupPrototype: lookup);
        recordingGpu = gpu;
        gpu.PropStream = props;
        Draw(1);
        Assert.HasCount(1, preparations);
        Assert.IsTrue(preparations[0]);
        Assert.AreEqual(1, skyPreparations);
        preparations.Clear();
        skyPreparations = 0;
        Assert.IsTrue(ledger.TryRead(out var before));
        Assert.IsTrue(before.TryGetPass(GpuPassPlan.TransparentProps, out var transparent));
        Assert.AreEqual(1, transparent.Barriers);
        Draw(2);
        Assert.HasCount(2, attempts);
        Assert.AreEqual(0, attempts[0]);
        Assert.AreEqual(1, attempts[1]);
        Assert.HasCount(1, preparations,
            "Both recordings must reuse the primary terrain constants for this frame.");
        Assert.IsTrue(preparations[0]);
        Assert.AreEqual(lookup ? 2 : 1, skyPreparations,
            "Retries share a preparation unless the diagnostic mask changes.");
        Assert.IsTrue(ledger.TryRead(out var after));
        Assert.AreEqual(2UL, after.FrameSequence);
        Assert.IsTrue(after.TryGetPass(GpuPassPlan.Sky, out var sky));
        Assert.AreEqual(lookup ? 4 : 2, sky.Barriers,
            "Lookup also transitions its two compute fields for the sky pass.");
        Assert.IsFalse(after.TryGetPass(GpuPassPlan.Props, out _));
        Assert.IsFalse(after.TryGetPass(GpuPassPlan.TransparentProps, out _));
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        void Draw(ulong sequence)
        {
            var view = new VolumeViewIdentity(1, sequence, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, 0.1f, 100, Vector4.One, Vector4.Zero) { Sky = SkyFixture() };
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, sequence, out var frame));
            GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
        }
    }

    private static void VerifySkyColorCoverage(bool warp)
    {
        using var clear = new GpuDevice(warp: warp, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skySolarTable: true, replaceSkyColorClear: false);
        using var covered = new GpuDevice(warp: warp, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skySolarTable: true);
        AssertPlanetAdapter(covered.Adapter, warp);
        var sky = SkyFixture() with
        {
            EyeMeters = new(0, 4097, 0),
            AtmosphereRadiusMeters = 4208,
            RayleighHeightMeters = 40,
            AerosolHeightMeters = 14,
            SunDirection = Vector3.Normalize(new(0, -.02f, -1)),
        };
        var scene = new RenderScene(Matrix4x4.CreateScale(1.25f, 0.8f, 0.7f) *
            Matrix4x4.CreateTranslation(-0.35f, 0, -2.8f),
            new(0.2f, 0.4f, 0.6f, 1), Matrix4x4.Identity, 1, 0.1f, 15);

        var comparedFallback = false;
        var comparedAtlas = false;
        for (ulong sequence = 1; sequence <= 12; sequence++)
        {
            var (width, height) = sequence % 2 == 0 ? (161, 97) : (163, 99);
            var frame = new RenderFrame(sequence, new Vector4(1, 0, 1, .125f), scene) { Sky = sky };
            var clearDraws = clear.SkySolarTableDrawsForTests;
            var coveredDraws = covered.SkySolarTableDrawsForTests;
            var expected = GpuDevice.RenderOffscreen(clear, width, height, frame);
            var actual = GpuDevice.RenderOffscreen(covered, width, height, frame);
            var clearUsedAtlas = clear.SkySolarTableDrawsForTests != clearDraws;
            var coveredUsedAtlas = covered.SkySolarTableDrawsForTests != coveredDraws;
            // One owner may complete the shared upload in the middle of a pair.
            if (clearUsedAtlas != coveredUsedAtlas)
                continue;
            comparedFallback |= !coveredUsedAtlas;
            comparedAtlas |= coveredUsedAtlas;
            var foreground = 0;
            var background = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.IsTrue(actual.ColorAt(x, y).SequenceEqual(expected.ColorAt(x, y)),
                    $"RGBA mismatch at {x},{y} in frame {sequence}.");
                Assert.AreEqual(expected.DepthAt(x, y), actual.DepthAt(x, y));
                if (expected.DepthAt(x, y) < 1)
                    foreground++;
                else
                    background++;
            }
            Assert.IsGreaterThan(0, foreground);
            Assert.IsGreaterThan(0, background);
        }
        Assert.IsTrue(comparedFallback, "No matched exact fallback frames.");
        Assert.IsTrue(comparedAtlas, "No matched atlas frames.");
        Assert.IsNull(clear.CaptureDred());
        Assert.IsNull(covered.CaptureDred());
        clear.Dispose();
        // The two renderer owners share the native device. Check its live
        // object report after closing the final owner of the comparison.
        covered.Dispose();
        AssertCleanDiagnostics(new(covered.Adapter, covered.DebugLayerEnabled, covered.DredEnabled,
            covered.FinalDebugSummary, null), true);

        // The rate image has a single-device lease. Compare the aligned renders
        // sequentially so both owners can use the same adaptive path.
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ATLAS_PREFILTER") == "1")
        {
            var (expected, referenceAdaptive) = ReadAligned(false);
            var (actual, candidateAdaptive) = ReadAligned(true);
            Assert.AreEqual(referenceAdaptive, candidateAdaptive);
            if (!warp && Environment.GetEnvironmentVariable("GROUNDWORK_TEST_EXPECT_ATLAS_SINGLE_DRAW") == "1")
                Assert.IsTrue(candidateAdaptive, "No adaptive atlas frame with opaque geometry.");
            var foreground = 0;
            for (var y = 0; y < 720; y++)
            for (var x = 0; x < 1280; x++)
            {
                Assert.IsTrue(actual.ColorAt(x, y).SequenceEqual(expected.ColorAt(x, y)), $"RGBA mismatch at {x},{y}.");
                Assert.AreEqual(expected.DepthAt(x, y), actual.DepthAt(x, y));
                if (actual.DepthAt(x, y) < 1)
                    foreground++;
            }
            Assert.IsGreaterThan(0, foreground);
            Assert.IsLessThan(1280 * 720, foreground);
        }

        (OffscreenFrame Pixels, bool Adaptive) ReadAligned(bool replaceClear)
        {
            using var gpu = new GpuDevice(warp: warp, enableDebugLayer: true, enableDred: true,
                twilightPreview: true, skySolarTable: true, replaceSkyColorClear: replaceClear);
            var frame = new RenderFrame(1, new Vector4(1, 0, 1, .125f), scene) { Sky = sky };
            for (int pending = 0; pending < gpu.AtlasResourcesForTests.Length; pending++)
                GpuDevice.RenderOffscreen(gpu, 161, 97, frame);
            var previousDraws = gpu.SkySolarTableDrawsForTests;
            var pixels = GpuDevice.RenderOffscreen(gpu, 1280, 720, frame);
            Assert.AreEqual(previousDraws + 1, gpu.SkySolarTableDrawsForTests);
            Assert.IsNull(gpu.CaptureDred());
            return (pixels, gpu.SkyAdaptiveSingleDrawsForTests == 1);
        }
    }
}
